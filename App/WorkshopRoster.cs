using Godot;
using A = Nrtk.AtlasUi;

namespace Nrtk;

public partial class Workshop
{
    private bool showActors;
    private bool InReserve(Placement v) => scenario.Stock.Any(i => i.Kind == StockKind.Equipment && i.Id == v.Vehicle);

    private void ChooseVehicle(Placement vehicle)
    {
        SelectSide(vehicle.Side!, vehicle.Vehicle);
        showActors = false;
        DrawOverview(focusMachine: true);
    }

    private IEnumerable<string> TeamSides => scenario.Goals.Select(g => g.Side);
    private Color SideColor(string? team) => TeamSymbols.Color(team, TeamSides);

    private static Vector2 MapPixel(Terrain terrain, Vector2 size, Point p) =>
        new((float)(p.X * size.X / terrain.Width), (float)(p.Y * size.Y / terrain.Height));

    private sealed partial class PositionMap : TextureRect
    {
        public Terrain Terrain = null!;
        public bool SelectVehicle;
        public Point? Proposal;
        public string ProposalLabel = "";

        public Point ClickPoint(Vector2 at) => new(
            Math.Round(at.X * Terrain.Width / Size.X, 1), Math.Round(at.Y * Terrain.Height / Size.Y, 1));

        public static string Location(Point p) => $"X {p.X} м   Y {p.Y} м";
        public static string Caption(string text)
        {
            text = text.ReplaceLineEndings(" ");
            return text.Length <= 24 ? text : text[..16] + "…" + text[^7..];
        }

        public override string _GetTooltip(Vector2 atPosition)
        {
            var hits = GetChildren().OfType<Button>().Reverse()
                .Where(b => b.GetRect().HasPoint(atPosition)).Select(b => b.TooltipText).ToList();
            hits.InsertRange(Math.Min(2, hits.Count), FeatureHints(atPosition));
            var lines = hits.Take(6).ToList();
            if (hits.Count > lines.Count) lines.Add($"Ещё отметок · {hits.Count - lines.Count}");
            if (Proposal is { } point && MapPixel(Terrain, Size, point).DistanceTo(atPosition) <= 19)
                lines.Add($"{ProposalLabel} · {Location(point)}");
            if (!SelectVehicle) lines.Add($"Щелчок задаст · {Location(ClickPoint(atPosition))}");
            return lines.Count == 0 ? TooltipText : string.Join("\n", lines);
        }
    }

    private sealed partial class PositionMarker : Button
    {
        public override string _GetTooltip(Vector2 atPosition) =>
            GetParent<PositionMap>()._GetTooltip(Position + atPosition);

        public override bool _HasPoint(Vector2 point)
        {
            if (!new Rect2(Vector2.Zero,Size).HasPoint(point)) return false;
            var at = Position + point;
            var nearest = GetParent().GetChildren().OfType<PositionMarker>()
                .Where(marker => marker.Visible && marker.MouseFilter != MouseFilterEnum.Ignore && marker.GetRect().HasPoint(at))
                .OrderBy(marker => marker.GetRect().GetCenter().DistanceSquaredTo(at))
                .ThenByDescending(marker => marker.GetIndex()).FirstOrDefault();
            return ReferenceEquals(this,nearest);
        }
    }

    private PositionMap PositionsMap(Terrain terrain, Placement? current, int extent, bool selectVehicle)
    {
        double scale = extent / Math.Max(terrain.Width, terrain.Height);
        Vector2 size = new((float)Math.Round(terrain.Width * scale), (float)Math.Round(terrain.Height * scale));
        var map = new PositionMap
        {
            Terrain = terrain, SelectVehicle = selectVehicle,
            Name = selectVehicle ? "StartMap" : "PlacementMap",
            Texture = Relief.Preview(terrain), ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
            Size = size, CustomMinimumSize = size, SizeFlagsVertical = SizeFlags.ShrinkBegin,
            ClipContents = true, TooltipText = selectVehicle
                ? "Выберите машину на карте. Квадрат — точка поступления из резерва."
                : "Щёлкните, чтобы задать X и Y. Изменения вступят в силу после «Применить»."
        };
        map.Draw += () =>
        {
            foreach (var goal in scenario.Goals)
            {
                if (!scenario.UsesGoalArea(goal)) continue;
                var center = MapPixel(terrain, size, goal.Center);
                float radius = (float)(goal.RadiusM * scale);
                if (radius <= 0) continue;
                var color = SideColor(goal.Side);
                map.DrawCircle(center, radius, new Color(color, .12f));
                // Alternate strokes keep both colors visible for coincident objectives.
                for (int i = goal == scenario.Goals[0] ? 0 : 1; i < 32; i += 2)
                    map.DrawArc(center, radius, i * Mathf.Tau / 32, (i + 1) * Mathf.Tau / 32, 4, color, 3, true);
            }
        };
        // Mounted aircraft use their carrier, not their fallback ground coordinates.
        var shown=scenario.Vehicles.Where(v=>v.Mount==null&&terrain.Contains(v.Start.Position)).ToArray();
        var positions=selectVehicle?DeploymentGlyphPositions(terrain,size,shown,current?.Mount?.Carrier??current?.Vehicle):null;
        foreach (var v in shown.OrderBy(v => v == current || current?.Mount?.Carrier==v.Vehicle))
        {
            var p = MapPixel(terrain, size, v.Start.Position);
            if (!terrain.Contains(v.Start.Position)) continue;
            var marker = new PositionMarker { Name = $"Start{Array.IndexOf(scenario.Vehicles, v)}" };
            // Every marker has the same keyboard action in the side's roster.
            marker.FocusMode = FocusModeEnum.None;
            if (selectVehicle) marker.Pressed += () => ChooseVehicle(v);
            else marker.MouseFilter = MouseFilterEnum.Ignore;
            var color = SideColor(v.Side);
            bool selected = current == v || current?.Mount?.Carrier == v.Vehicle;
            string location = InReserve(v) ? "Поступление из резерва" : "Старт";
            marker.TooltipText = $"{PositionMap.Caption(TeamPresentation.For(v.Side).Name)} · {PositionMap.Caption(v.Vehicle)}\n" +
                $"{location} · {PositionMap.Location(v.Start.Position)}";
            marker.AccessibilityName = marker.TooltipText;
            A.Paint(marker, Colors.Transparent, A.White, 0);
            bool reserve = InReserve(v);
            var identity = TeamPresentation.For(v.Side, TeamSides).Marker;
            var glyph = PinnedBuild(v) is { } build ? MapGlyph.From(MapDrawing.From(build))
                : new MapGlyph(null, MapGlyph.Domain.Unknown, MapGlyph.Tool.Unknown);
            marker.TooltipText += "\n" + glyph.Caption;
            marker.AccessibilityName = marker.TooltipText;
            marker.Draw += () =>
            {
                var center = marker.Size / 2;
                if(selected)marker.DrawRect(new Rect2(center-Vector2.One*13,Vector2.One*26),A.White);
                if (reserve)
                {
                    var box = new Rect2(center-Vector2.One*13,Vector2.One*26);
                    marker.DrawRect(box,A.White);
                    marker.DrawRect(box,color,false,1.5f);
                }
                glyph.Draw(marker,center,selected?24:22,color,identity);
                if (selected) MapGlyph.Selection(marker,center,28,A.Ink);
            };
            // Drawn pictograms do not change the button's minimum size. The same
            // true world point remains the centre of drawing, hit area and tooltip.
            marker.AddThemeFontSizeOverride("font_size", 1);
            map.AddChild(marker);
            marker.Size = Vector2.One * (selected ? 40 : 28);
            var display=positions?[v.Vehicle]??p;
            marker.Position = display - marker.Size / 2;
            if(display.DistanceTo(p)>2)
            {
                map.Draw+=()=>
                {
                    map.DrawLine(p,display,A.White,3,true);
                    map.DrawLine(p,display,A.Ink,1,true);
                    map.DrawCircle(p,2.5f,A.White,true,-1,true);
                    map.DrawCircle(p,1.4f,color,true,-1,true);
                };
            }
        }
        if(selectVehicle)map.TooltipText+="\nТочка — исходная позиция; короткая линия ведёт к значку.";
        return map;
    }

    private string RosterVersion(Build build)
    {
        // Published copies can retain their origin, and bundled examples can move on a name collision.
        string id = build.Origin is { } origin && build.Id == origin.BuildId &&
            supplied.Builds.Any(b => ReferenceEquals(b, build)) &&
            !supplied.Builds.Concat(versions.Builds).Any(b => b.Id.Equals(origin.Name, StringComparison.OrdinalIgnoreCase))
                ? origin.Name : build.Id;
        return $"в. {build.Version} · {id}";
    }

    private void Roster(Placement? current, bool focusMachine)
    {
        CaptionAt("Чей состав", 780, 307, 115, 32, 14, true);
        var teams = A.Place(planOverview, Choice(scenario.Goals.Select(g => TeamPresentation.For(g.Side, TeamSides).Caption)),
            900, 307, 222, 32);
        teams.Name = "RosterSide";
        teams.Select(side);
        teams.AccessibilityName = "Чей состав смотрим. Это не меняет роль игрока.";
        teams.ItemSelected += i =>
        {
            SelectSide(scenario.Goals[i].Side);
            DrawOverview();
        };
        var vehicles = scenario.Vehicles.Where(v => v.Side == Side).ToArray();
        int reserve = vehicles.Count(InReserve);
        var counts = CaptionAt($"На старте {vehicles.Length - reserve} · в резерве {reserve}", 780, 339, 340, 19, 12);
        counts.Name = "RosterDeployment";
        (FieldDomain? Kind, string Name)[] groups =
        [
            (null, "Всего"), (FieldDomain.Ground, "Наземные"), (FieldDomain.Air, "Воздух"), (FieldDomain.Device, "Устройства")
        ];
        for (int i = 0; i < groups.Length; i++)
        {
            var group = groups[i];
            int count = vehicles.Count(v => group.Kind == null || PreparationKind(v) == group.Kind);
            var button = Link($"{group.Name}\n{count}", () => ShowPreparationRoster(group.Kind),
                780 + i * 87, 359, 83, 34);
            button.Name = "RosterGroup" + i;
            button.AddThemeFontSizeOverride("font_size", 12);
            button.Disabled = count == 0;
            button.TooltipText = group.Kind == FieldDomain.Device
                ? "Наблюдение, связь и другие стационарные устройства" : $"Показать {group.Name.ToLowerInvariant()} · {count}";
        }
        A.Place(planOverview, new ColorRect { Color = A.Pale }, 764, 394, 372, 280);
        if (current != null) SelectedMachine(current);
        else
        {
            CaptionAt("В этом составе пока нет техники", 780, 410, 340, 48, 17, true);
            Link("Добавить машину  ›", () => ShowPlanDetails(0, 3), 780, 475, 340, 40);
        }
        var settings = Link("Все настройки  ›", () => ShowPlanDetails(0), 306, 632, 236, 32);
        settings.Name = "PlanSettings";
        A.Paint(settings, AtlasAction.Secondary);
        if (focusMachine) planOverview.GetNodeOrNull<Button>("OverviewVersion")?.CallDeferred(Control.MethodName.GrabFocus);
    }

    private void SelectedMachine(Placement current)
    {
        var build = PinnedBuild(current);
        var name = CaptionAt(current.Vehicle + (InReserve(current) ? " · резерв" : ""), 780, 398, 202, 31, 25);
        name.Name = "SelectedVehicle";
        name.AddThemeFontOverride("font", A.Display);
        name.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
        var mission = CaptionAt(PreparationGoalRole(current), 984, 400, 136, 29, 12, true);
        mission.Name = "SelectedGoalRole";
        mission.HorizontalAlignment = HorizontalAlignment.Right;
        mission.AddThemeColorOverride("font_color", SideColor(current.Side));
        mission.TooltipText = "Назначение по текущему списку цели. Готовность оборудования оценивается отдельно.";
        if (build != null)
        {
            A.Place(planOverview, MachinePortrait.Create(build), 780, 434, 64, 56);
            var duties = InitialDuties(current);
            var controllers = scenario.Functions.Where(f => f.Vehicle == current.Vehicle && f.Actor != null)
                .Select(f => f.Actor).Distinct().ToArray();
            string controller = controllers.Length > 1 ? $"Управляют · {string.Join(", ", controllers)}" : PreparationController(current);
            var control = CaptionAt(controller, 854, 472, 266, 20, 13);
            control.Name = "SelectedController";
            control.AutowrapMode = TextServer.AutowrapMode.WordSmart;
            control.MaxLinesVisible = 2;
            control.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
            control.TooltipText = duties.Summary + "\n" + duties.Hint;
            var assessment = PlacementAssessment.Inspect(scenario, current, build, ReadyBuilds);
            var use = CaptionAt(EquipmentGuide.PreparationUse(build, assessment.EquipmentAtStart), 780, 494, 340, 110, 13);
            use.Name = "SelectedEquipmentUse";
            use.AutowrapMode = TextServer.AutowrapMode.WordSmart;
            use.VerticalAlignment = VerticalAlignment.Top;
            var (caption, color) = PreparationEligibility(current, build, assessment);
            if (assessment.Rejection != null) caption = assessment.Rejection;
            else if (assessment.Warnings.FirstOrDefault() is { } warning) { caption = warning; color = A.Rust; }
            else if (scenario.Goals.FirstOrDefault(g => g.Side == current.Side)?.Vehicles?.Contains(current.Vehicle) == false) caption = "";
            else if (assessment.GoalFunction == FunctionKind.Drive && assessment.GoalAvailableAtStart == true)
                caption = "На старте может двигаться.";
            var goal = CaptionAt(caption, 780, 604, 340, 36, 12, true);
            goal.Name = "MachineGoal";
            goal.AutowrapMode = TextServer.AutowrapMode.WordSmart;
            goal.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
            goal.AddThemeColorOverride("font_color", color);
            goal.TooltipText = assessment.Rejection ?? string.Join("\n", [assessment.GoalHint ?? caption, LocalPreview, .. assessment.Warnings]);
        }
        else
        {
            var missing = CaptionAt($"Не найдена сборка «{current.BuildId}» в. {current.Version}. Выберите доступную версию.",
                780, 492, 340, 140, 15, true);
            missing.AutowrapMode = TextServer.AutowrapMode.WordSmart;
            missing.AddThemeColorOverride("font_color", A.Rust);
        }
        string? operatorId = scenario.Functions.FirstOrDefault(f => f.Vehicle == current.Vehicle && f.Actor != null)?.Actor;
        var participant = scenario.Actors.FirstOrDefault(a => a.Actor == operatorId)
            ?? scenario.Actors.FirstOrDefault(a => a.Vehicle == current.Vehicle);
        var role = Link("Управление  ›", () => ShowPlanDetails(1, actor: participant), 780, 640, 126, 34);
        role.Name = "SelectedRoles";
        role.AddThemeFontSizeOverride("font_size", 13);
        A.Paint(role, AtlasAction.Link);
        var state = Link("Состояние  ›", () => ShowPlanDetails(0, 4), 912, 640, 103, 34);
        state.Name = "SelectedCondition";
        state.AddThemeFontSizeOverride("font_size", 13);
        A.Paint(state, AtlasAction.Link);
        var placement = Link("Размещение  ›", () => ShowPlanDetails(0, 3), 1021, 640, 99, 34);
        placement.Name = "PlanPlacement";
        placement.AddThemeFontSizeOverride("font_size", 13);
        A.Paint(placement, AtlasAction.Link);
        var version = A.Place(planOverview, BuildPicker("OverviewVersion", current, overview: true), 854, 430, 266, 40);
        version.Text = (build == null ? "Выбрать сборку" : $"{PreparationBuildName(build)} · версия {build.Version}") + "\nСменить сборку  ›";
        version.AddThemeFontSizeOverride("font_size", 14);
        version.ClipText = true;
        version.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
    }

    private (string Summary, string? Hint) InitialDuties(Placement v)
    {
        var assigned = scenario.Functions.Where(f => f.Vehicle == v.Vehicle && f.Actor != null)
            .OrderBy(f => FunctionProfile.Kinds.IndexOf(f.Function)).GroupBy(f => f.Actor).ToArray();
        string control;
        string? hint = null;
        if (assigned.Length > 0)
        {
            string Duty(FunctionProfile f) => f.Function switch
            {
                FunctionKind.Drive => PinnedBuild(v)?.Flight == null ? "движение" : "движение и полёт",
                FunctionKind.Payload => "применение оборудования",
                FunctionKind.Camera => "наблюдение",
                FunctionKind.Controller => "управление выносными узлами",
                FunctionKind.Mechanics => "управление механизмами",
                _ => FunctionProfile.Label(f.Function).ToLowerInvariant()
            };

            control = string.Join(" / ", assigned.Select(g => $"{g.Key} · {string.Join(", ", g.Select(Duty))}"));
            hint = "Назначения на начало боя. Доступность функций зависит от оснащения и состояния машины.";
        }
        else
        {
            var primary = scenario.Actors.Where(a => a.Vehicle == v.Vehicle).Select(a => a.Actor).ToArray();
            control = primary.Length switch
            {
                0 => "Управление не назначено",
                1 => $"Участник · {primary[0]}",
                _ => $"Участники · {string.Join(", ", primary)}"
            };
            if (primary.Length > 0)
                hint = "Машина указана как основная. Управление её функциями в начале боя никому не назначено.";
        }
        return (control, hint);
    }
}
