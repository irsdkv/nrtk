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
        const int width = 264;
        var map = A.Place(planOverview, new TextureRect
        {
            Name = "StartMap", Texture = Relief.Preview(terrain), ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
            ClipContents = true, TooltipText = "Выберите машину на карте. Квадрат — точка поступления из резерва."
        }, 256, 152, width, width);
        float scale = width / (float)terrain.Width;
        Vector2 Pixel(Point p) => new((float)p.X * scale, (float)p.Y * scale);
        Color ColorOf(string? team) => team == scenario.Goals[0].Side ? A.Teal : A.Rust;
        map.Draw += () =>
        {
            foreach (var goal in scenario.Goals)
            {
                if (!scenario.UsesGoalArea(goal)) continue;
                var center = Pixel(goal.Center);
                float radius = (float)goal.RadiusM * scale;
                if (radius <= 0) continue;
                var color = ColorOf(goal.Side);
                map.DrawCircle(center, radius, new Color(color, .12f));
                // Alternate strokes keep both colors visible for coincident objectives.
                for (int i = goal == scenario.Goals[0] ? 0 : 1; i < 32; i += 2)
                    map.DrawArc(center, radius, i * Mathf.Tau / 32, (i + 1) * Mathf.Tau / 32, 4, color, 3, true);
            }
        };
        // Mounted aircraft use their carrier, not their fallback ground coordinates.
        foreach (var v in scenario.Vehicles.Where(v => v.Mount == null).OrderBy(v => v == current))
        {
            var p = Pixel(v.Start.Position);
            if (!terrain.Contains(v.Start.Position)) continue;
            var marker = A.ActionButton("", () => ChooseVehicle(v));
            marker.Name = $"Start{Array.IndexOf(scenario.Vehicles, v)}";
            var color = ColorOf(v.Side);
            bool selected = current == v || current?.Mount?.Carrier == v.Vehicle;
            string location = InReserve(v) ? "Поступление" : "Старт";
            marker.TooltipText = $"{v.Side} · {v.Vehicle}\n{location} ({v.Start.Position.X}, {v.Start.Position.Y}) м";
            A.Paint(marker, color, A.White, InReserve(v) ? 0 : 9);
            if (selected) marker.Text = "✓";
            int r = selected ? 10 : 6;
            marker.ClipText = true;
            marker.AddThemeFontSizeOverride("font_size", selected ? 13 : 1);
            A.Place(map, marker, (int)p.X - r, (int)p.Y - r, 2 * r, 2 * r);
        }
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
            var build = ReadyBuilds.FirstOrDefault(b => b.Id == current.BuildId && b.Version == current.Version);
            var title = CaptionAt($"{Side} · {current.Vehicle}", 820, 223, 300, 36, 24);
            title.AddThemeFontOverride("font", A.Display);
            title.Name = "SelectedVehicle";
            if (build != null) A.Place(planOverview, MachinePortrait.Create(build), 820, 259, 300, 112);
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
        void EntryButton(string id, string title, string detail, Action select, bool selected = false)
        {
            var button = A.ActionButton("", select, selected ? A.Deep : A.Paper, A.Ink);
            button.Name = id;
            button.CustomMinimumSize = new(0, 44);
            button.TooltipText = title + "\n" + detail;
            list.AddChild(button);
            var name = A.Text(title, 15, selected ? A.White : A.Ink, true);
            name.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
            name.ClipText = true;
            A.Place(button, name, 8, 0, 267, 23);
            var info = A.Text(detail, 14, selected ? A.White : A.Muted);
            info.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
            info.ClipText = true;
            A.Place(button, info, 8, 22, 267, 21);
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
            var assigned = scenario.Functions.Where(f => f.Vehicle == v.Vehicle && f.Actor != null)
                .Select(f => f.Actor).Distinct().ToArray();
            string control = assigned.Length == 0 ? "Без назначения" : $"Управление · {string.Join(", ", assigned)}";
            if (scenario.Budget != null)
            {
                var build = ReadyBuilds.FirstOrDefault(b => b.Id == v.BuildId && b.Version == v.Version);
                string price = build == null ? "Нет сборки" : PreviewCost(() => $"{Prices.Quote(build, v).Total} кр.");
                control = $"{price} · {control}";
            }
            EntryButton($"Machine{n++}", $"{(current == v ? "✓  " : "")}{v.Side} · {v.Vehicle} · {v.BuildId} в. {v.Version}",
                control, () => ChooseVehicle(v), current == v);
        }
    }
}
