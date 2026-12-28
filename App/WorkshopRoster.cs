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
        DrawOverview();
    }

    private void DrawPositions(Terrain terrain, Placement? current)
    {
        var map = PositionsMap(terrain, current, 264, selectVehicle: true);
        map.Position = new(256, 152);
        planOverview.AddChild(map);
    }

    private Color SideColor(string? team) => team == scenario.Goals[0].Side ? A.Teal : A.Rust;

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
            if (selectVehicle) marker.Pressed += () => ChooseVehicle(v);
            else
            {
                marker.MouseFilter = MouseFilterEnum.Ignore;
                marker.FocusMode = FocusModeEnum.None;
            }
            var color = SideColor(v.Side);
            bool selected = current == v || current?.Mount?.Carrier == v.Vehicle;
            string location = InReserve(v) ? "Поступление из резерва" : "Старт";
            marker.TooltipText = $"{PositionMap.Caption(v.Side!)} · {PositionMap.Caption(v.Vehicle)}\n" +
                $"{location} · {PositionMap.Location(v.Start.Position)}";
            marker.AccessibilityName = marker.TooltipText;
            A.Paint(marker, color, A.White, InReserve(v) ? 0 : 9);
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

    private void Roster(Placement? current)
    {
        A.Place(planOverview, new ColorRect { Color = A.Pale }, 804, 152, 334, 524);
        CaptionAt("УЧАСТНИКИ", 820, 158, 300, 25, 14, true);
        for (int i = 0; i < 2; i++)
        {
            string team = scenario.Goals[i].Side;
            var button = Link($"{team}  ·  {scenario.Vehicles.Count(v => v.Side == team)}", () =>
            {
                SelectSide(team);
                DrawOverview();
            }, 820 + i * 153, 186, 149, 34, Side == team);
            button.Name = $"RosterSide{i}";
            button.TooltipText = $"Показать технику и участников «{team}» без смены роли игрока";
            A.Paint(button, Side == team ? (i == 0 ? A.Teal : A.Rust) : A.Paper, Side == team ? A.White : A.Ink);
        }
        if (current != null)
        {
            var build = PinnedBuild(current);
            var title = CaptionAt($"{Side} · {current.Vehicle}", 820, 223, 300, 36, 24);
            title.AddThemeFontOverride("font", A.Display);
            title.Name = "SelectedVehicle";
            if (build != null)
            {
                var check = PlacementAssessment.Inspect(scenario, current, build, ReadyBuilds);
                A.Place(planOverview, MachinePortrait.Create(build), 820, 259, 109, 83);
                var goal = CaptionAt(check.GoalHint ?? "Оценка недоступна. Проверьте настройки.", 935, 259, 187, 83, 14, true);
                goal.Name = "MachineGoal";
                goal.AutowrapMode = TextServer.AutowrapMode.WordSmart;
                goal.TooltipText = check.Rejection ?? string.Join("\n", [goal.Text, LocalPreview, .. check.Warnings]);
                var status = CaptionAt(check.Startup ?? "На старте нет оценки функций.", 820, 342, 302, 26, 14);
                status.Name = "MachineStartup";
                status.TooltipText += "\n" + goal.TooltipText;
            }
            else CaptionAt("Версия не найдена. Выберите другую.", 820, 282, 300, 55);
            var start = current.Start.Position;
            string at = current.Mount is { } mount ? $"На носителе «{mount.Carrier}»" :
                $"{(InReserve(current) ? "Резерв · поступление" : "Старт")} ({start.X}, {start.Y}) м";
            string detail = $"{at}  ·  Правок частей — {current.Conditions.Length}";
            if (build != null && current.Conditions.Length == 0) detail = $"{at}  ·  {build.Design.MassKg(build.Design.Root.Id):0.##} кг";
            CaptionAt(detail, 820, 370, 302, 25);
            var picker = BuildPicker("OverviewVersion", current, ink: A.White);
            A.Paint(picker, A.Deep, A.White);
            A.Place(planOverview, picker, 820, 399, 302, 37);
            A.Paint(Link("Размещение", () => ShowPlanDetails(0, 3), 820, 442, 148, 34), A.Paper, A.Ink);
            A.Paint(Link("Состояние", () => ShowPlanDetails(0, 4), 974, 442, 148, 34), A.Paper, A.Ink);
        }
        else Link("Добавить машину  ›", () => ShowPlanDetails(0, 3), 820, 303, 302, 38, true);
        var actors = scenario.Actors.Where(a => a.Side == Side).ToArray();
        Link($"Техника  ·  {scenario.Vehicles.Length}", () => { showActors = false; DrawOverview(); }, 820, 485, 148, 34, !showActors);
        Link($"Роли  ·  {actors.Length}", () => { showActors = true; DrawOverview(); }, 974, 485, 148, 34, showActors);
        var scroll = A.Place(planOverview, new ScrollContainer
        {
            Name = "Roster", HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled, FollowFocus = true
        }, 820, 523, 302, 145);
        var list = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        scroll.AddChild(list);
        void EntryButton(string id, string title, string detail, Action select, bool selected,
            string? version = null, string? hint = null)
        {
            var button = A.ActionButton("", select, selected ? A.Deep : A.Paper, A.Ink);
            button.Name = id;
            button.CustomMinimumSize = new(0, version == null ? 44 : 64);
            if (version != null) detail = $"{version}\n{detail}";
            button.AccessibilityName = button.TooltipText = title + "\n" + detail + (hint == null ? "" : "\n" + hint);
            list.AddChild(button);
            var name = A.Text(title, 15, selected ? A.White : A.Ink, true);
            name.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
            name.ClipText = true;
            A.Place(button, name, 8, 0, 278, 23);
            var info = A.Text(detail, 14, selected ? A.White : A.Muted);
            info.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
            info.ClipText = true;
            info.AddThemeConstantOverride("line_spacing", 1);
            A.Place(button, info, 8, 22, 278, version == null ? 21 : 41);
            if (selected) scroll.CallDeferred(ScrollContainer.MethodName.EnsureControlVisible, button);
        }
        int n = 0;
        if (showActors)
        {
            foreach (var a in actors)
                EntryButton($"Actor{n++}", $"{a.Actor} · {Organization.RoleName(a.Role)}  ›",
                    $"{(a.Human ? "Человек" : "Автоматика")}  ·  {(a.Vehicle == "" ? "Без машины" : a.Vehicle)}",
                    () => ShowPlanDetails(1, actor: a), a.Actor == person);
        }
        else foreach (var v in scenario.Vehicles.OrderBy(v => v.Side != Side))
        {
            var (control, hint) = InitialDuties(v);
            var build = PinnedBuild(v);
            if (scenario.Budget != null)
            {
                string price = build == null ? "Нет сборки" : PreviewCost(() => $"{Prices.Quote(build, v).Total} кр.");
                control = $"{price} · {control}";
            }
            string title = $"{(current == v ? "✓ " : "")}{v.Side} · {v.Vehicle}";
            string version = $"в. {v.Version} · {v.BuildId}";
            if (build == null) version = "Не найдена · " + version;
            else if (build.Design.Owner(FunctionKind.Drive) == null) version += " · Без привода";
            if (ModelName(build) is { } model) version += $"  /  {model}";
            EntryButton($"Machine{n++}", title, control, () => ChooseVehicle(v), current == v, version, hint);
        }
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
