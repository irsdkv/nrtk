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
        foreach (var v in scenario.Vehicles.Where(v => v.Mount == null).OrderBy(v => v == current))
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
            marker.Draw += () =>
            {
                var center = marker.Size / 2;
                float radius = marker.Size.X / 2;
                if (reserve)
                {
                    marker.DrawRect(new Rect2(Vector2.Zero, marker.Size), A.White);
                    marker.DrawRect(new Rect2(Vector2.Zero, marker.Size), color, false);
                    radius -= 2;
                }
                else TeamSymbols.Draw(marker, center, radius, identity, A.White);
                TeamSymbols.Draw(marker, center, radius - 1, identity, color);
            };
            // A text glyph changes the button's minimum height and shifts its hit centre.
            if (selected) marker.Draw += () =>
                marker.DrawPolyline([new(5, 10), new(9, 14), new(15, 6)], A.White, 2, true);
            marker.AddThemeFontSizeOverride("font_size", 1);
            map.AddChild(marker);
            marker.Size = Vector2.One * (selected ? 20 : 12);
            marker.Position = p - marker.Size / 2;
        }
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
        A.Place(planOverview, new ColorRect { Color = A.Pale }, 764, 394, 372, 232);
        if (current != null) SelectedMachine(current);
        else
        {
            CaptionAt("В этом составе пока нет техники", 780, 410, 340, 48, 17, true);
            Link("Добавить машину  ›", () => ShowPlanDetails(0, 3), 780, 475, 340, 40);
        }
        var settings = Link("Все настройки  ›", () => ShowPlanDetails(0), 764, 637, 181, 37);
        settings.Name = "PlanSettings";
        A.Paint(settings, AtlasAction.Secondary);
        var placement = Link("Размещение  ›", () => ShowPlanDetails(0, 3), 955, 637, 181, 37);
        placement.Name = "PlanPlacement";
        A.Paint(placement, AtlasAction.Link);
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
            A.Place(planOverview, MachinePortrait.Create(build), 780, 434, 106, 84);
            string buildName = PreparationBuildName(build);
            var version = CaptionAt($"{buildName} · версия {build.Version}", 897, 433, 223, 43, 16, true);
            version.AutowrapMode = TextServer.AutowrapMode.WordSmart;
            version.MaxLinesVisible = 2;
            version.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
            version.TooltipText = AssignmentCaption(build);
            var duties = InitialDuties(current);
            string controller = PreparationController(current);
            var control = CaptionAt(controller, 897, 477, 223, 38, 13);
            control.AutowrapMode = TextServer.AutowrapMode.WordSmart;
            control.MaxLinesVisible = 2;
            control.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
            control.TooltipText = duties.Summary + "\n" + duties.Hint;
            var assessment = PlacementAssessment.Inspect(scenario, current, build, ReadyBuilds);
            var (caption, color) = PreparationEligibility(current, build, assessment);
            var goal = CaptionAt(caption, 780, 523, 340, 40, 14, true);
            goal.Name = "MachineGoal";
            goal.AutowrapMode = TextServer.AutowrapMode.WordSmart;
            goal.MaxLinesVisible = 2;
            goal.AddThemeColorOverride("font_color", color);
            goal.TooltipText = assessment.Rejection ?? string.Join("\n", [assessment.GoalHint ?? caption, LocalPreview, .. assessment.Warnings]);
        }
        else
        {
            var missing = CaptionAt($"Не найдена сборка «{current.BuildId}» в. {current.Version}. Выберите доступную версию.",
                780, 435, 340, 122, 15, true);
            missing.AutowrapMode = TextServer.AutowrapMode.WordSmart;
            missing.AddThemeColorOverride("font_color", A.Rust);
        }
        string? operatorId = scenario.Functions.FirstOrDefault(f => f.Vehicle == current.Vehicle && f.Actor != null)?.Actor;
        var participant = scenario.Actors.FirstOrDefault(a => a.Actor == operatorId)
            ?? scenario.Actors.FirstOrDefault(a => a.Vehicle == current.Vehicle);
        var role = Link("Роли и управление  ›", () => ShowPlanDetails(1, actor: participant), 780, 563, 205, 24);
        role.Name = "SelectedRoles";
        role.AddThemeFontSizeOverride("font_size", 13);
        A.Paint(role, AtlasAction.Link);
        var state = Link("Состояние  ›", () => ShowPlanDetails(0, 4), 990, 563, 130, 24);
        state.Name = "SelectedCondition";
        state.AddThemeFontSizeOverride("font_size", 13);
        A.Paint(state, AtlasAction.Link);
        A.Place(planOverview, BuildPicker("OverviewVersion", current, overview: true), 780, 591, 340, 34);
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
