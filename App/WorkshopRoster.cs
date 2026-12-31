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

    private void DrawPositions(Terrain terrain, Placement? current)
    {
        var map = PositionsMap(terrain, current, 264, selectVehicle: true);
        map.Position = new(256, 152);
        planOverview.AddChild(map);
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
        A.Place(planOverview, new ColorRect { Color = A.Pale }, 804, 152, 334, 524);
        var vehicles = scenario.Vehicles.Where(v => v.Side == Side).ToArray();
        var actors = scenario.Actors.Where(a => a.Side == Side).ToArray();
        CaptionAt("Чей состав смотрим", 816, 157, 198, 34, 17, true);
        var toggle = Link(showActors ? $"Техника · {vehicles.Length}  ›" : $"Роли · {actors.Length}  ›",
            () => { showActors = !showActors; DrawOverview(); }, 1014, 157, 112, 34);
        toggle.Name = "RosterSwitch";
        A.Paint(toggle, AtlasAction.Link);
        for (int i = 0; i < 2; i++)
        {
            string team = scenario.Goals[i].Side;
            int count = showActors ? scenario.Actors.Count(a => a.Side == team) : scenario.Vehicles.Count(v => v.Side == team);
            var button = Link($"{(Side == team ? "✓  " : "")}{TeamPresentation.For(team, TeamSides).Caption}  ·  {count}", () =>
            {
                SelectSide(team);
                DrawOverview();
            }, 816 + i * 157, 194, 153, 36, Side == team);
            button.Name = $"RosterSide{i}";
            button.TooltipText = $"Показать состав «{TeamPresentation.Name(team)}» без смены роли игрока";
        }
        var scroll = A.Place(planOverview, new ScrollContainer
        {
            Name = "Roster", HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled, FollowFocus = true
        }, 816, 236, 310, 137);
        var list = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        scroll.AddChild(list);

        Button RowButton(string id, string description, Action select, bool selected)
        {
            var button = A.ActionButton("", select, selected ? AtlasAction.Selected : AtlasAction.Choice);
            button.Name = id;
            button.AccessibilityName = button.TooltipText = description;
            button.CustomMinimumSize = new(0, showActors ? 44 : 65);
            list.AddChild(button);
            if (selected)
            {
                // FollowFocus already scrolls to the focused row.
                if (focusMachine) button.CallDeferred(Control.MethodName.GrabFocus);
                else scroll.CallDeferred(ScrollContainer.MethodName.EnsureControlVisible, button);
            }
            return button;
        }

        void RowLabel(Button button, string text, int x, int y, int right = 6, bool heading = false)
        {
            var label = A.Text(text, heading ? 15 : 14, heading ? A.Ink : A.Muted, heading);
            label.ClipText = true;
            label.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
            button.AddChild(label);
            label.AnchorRight = 1;
            if (x < 0)
            {
                label.AnchorLeft = 1;
                label.HorizontalAlignment = HorizontalAlignment.Right;
            }
            label.OffsetLeft = x;
            label.OffsetRight = -right;
            label.OffsetTop = y;
            label.OffsetBottom = y + 21;
        }

        int n = 0;
        if (showActors)
        {
            foreach (var a in actors)
            {
                string name = $"{a.Actor} · {Organization.RoleName(a.Role)}  ›";
                string detail = $"{(a.Human ? "Человек" : "Автоматика")}  ·  {(a.Vehicle == "" ? "Без машины" : a.Vehicle)}";
                var button = RowButton($"Actor{n++}", $"{name}\n{detail}", () => ShowPlanDetails(1, actor: a), a.Actor == person);
                RowLabel(button, name, 8, 1, heading: true);
                RowLabel(button, detail, 8, 22);
            }
            if (actors.Length == 0) list.AddChild(A.Text("Участников нет", 15, A.Muted));
        }
        else foreach (var v in vehicles)
        {
            var (control, hint) = InitialDuties(v);
            var build = PinnedBuild(v);
            string price = build == null ? "" : PreviewCost(() => $"{Prices.Quote(build, v).Total} кр.");
            string full = $"в. {v.Version} · {v.BuildId}";
            if (build == null) full = "Не найдена · " + full;
            string version = build == null ? full : RosterVersion(build);
            string detail = build != null && build.Design.Owner(FunctionKind.Drive) == null ? " · Без привода" : "";
            if (ModelName(build) is { } model) detail += $"  /  {model}";
            string title = $"{(current == v ? "✓ " : "")}{v.Vehicle}";
            string description = $"{TeamPresentation.Name(Side)} · {title}  {price}\n{full}{detail}\n{control}" + (hint == null ? "" : "\n" + hint);
            var button = RowButton($"Machine{n++}", description, () => ChooseVehicle(v), current == v);
            if (build != null) A.Place(button, MachinePortrait.Create(build), 6, 6, 49, 53);
            RowLabel(button, title, 58, 1, 82, true);
            RowLabel(button, version + detail, 58, 22);
            RowLabel(button, control, 58, 42);
            RowLabel(button, price, -82, 1, heading: true);
        }
        A.Place(planOverview, new ColorRect { Color = A.Rule }, 816, 379, 310, 1);
        if (current != null) SelectedMachine(current);
        else Link("Добавить машину  ›", () => ShowPlanDetails(0, 3), 816, 419, 310, 38);
    }

    private void SelectedMachine(Placement current)
    {
        var build = PinnedBuild(current);
        var start = current.Start.Position;
        string at = current.Mount is { } mount ? $"На носителе «{mount.Carrier}»" :
            $"{(InReserve(current) ? "Резерв" : "Старт")} X {start.X} · Y {start.Y} м";
        int width = Math.Min(166, (int)A.Body.GetStringSize(at, fontSize: 14).X + 2);
        var title = CaptionAt($"{TeamPresentation.Name(Side)} · {current.Vehicle}", 816, 382, 306 - width, 34, 20);
        title.AddThemeFontOverride("font", A.Display);
        title.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
        title.Name = "SelectedVehicle";
        var location = CaptionAt(at, 1126 - width, 382, width, 34, 14);
        location.HorizontalAlignment = HorizontalAlignment.Right;
        location.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
        location.AddThemeColorOverride("font_color", A.Muted);
        if (InReserve(current)) location.TooltipText = "Поступление из резерва · " + at;

        if (build != null)
        {
            var check = PlacementAssessment.Inspect(scenario, current, build, ReadyBuilds);
            A.Place(planOverview, MachinePortrait.Create(build), 816, 417, 108, 83);
            var version = CaptionAt(RosterVersion(build), 930, 417, 196, 23, 15, true);
            version.TooltipText = Caption(build);
            version.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
            if (ModelName(build) is { } model)
            {
                var origin = CaptionAt(model, 930, 440, 196, 38, 14);
                origin.AutowrapMode = TextServer.AutowrapMode.WordSmart;
                origin.MaxLinesVisible = 2;
                origin.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
            }
            string detail = current.Conditions.Length > 0 ? $"Правок частей — {current.Conditions.Length}" :
                $"{build.Design.MassKg(build.Design.Root.Id):0.##} кг";
            CaptionAt(detail, 930, 478, 196, 22, 14).AddThemeColorOverride("font_color", A.Muted);
            var goal = CaptionAt(check.GoalHint ?? "Оценка недоступна. Проверьте настройки.", 816, 501, 310, 56, 14, true);
            goal.Name = "MachineGoal";
            goal.AutowrapMode = TextServer.AutowrapMode.WordSmart;
            goal.TooltipText = check.Rejection ?? string.Join("\n", [goal.Text, LocalPreview, .. check.Warnings]);
            var status = CaptionAt(check.Startup ?? "На старте нет оценки функций.", 816, 557, 310, 24, 14);
            status.Name = "MachineStartup";
            status.TooltipText += "\n" + goal.TooltipText;
        }
        else
        {
            var missing = CaptionAt($"Не найдена сборка · {current.BuildId} в. {current.Version}. Выберите другую.",
                816, 425, 310, 116, 15, true);
            missing.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        }
        A.Place(planOverview, BuildPicker("OverviewVersion", current, overview: true), 816, 586, 310, 40);
        A.Paint(Link("Размещение", () => ShowPlanDetails(0, 3), 816, 631, 153, 36), AtlasAction.Link);
        A.Paint(Link("Состояние", () => ShowPlanDetails(0, 4), 973, 631, 153, 36), AtlasAction.Link);
    }

    private (string Summary, string? Hint) InitialDuties(Placement v)
    {
        var assigned = scenario.Functions.Where(f => f.Vehicle == v.Vehicle && f.Actor != null)
            .OrderBy(f => FunctionProfile.Kinds.IndexOf(f.Function)).GroupBy(f => f.Actor).ToArray();
        string control;
        string? hint = null;
        if (assigned.Length > 0)
        {
            static string Duty(FunctionProfile f) =>
                f.Function == FunctionKind.Drive ? "Ход" : FunctionProfile.Label(f.Function);

            control = string.Join(" · ", assigned.Select(g => $"{string.Join(", ", g.Select(Duty))} — {g.Key}"));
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
