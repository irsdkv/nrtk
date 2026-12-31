using Godot;
using A = Nrtk.AtlasUi;

namespace Nrtk;

public partial class Workshop
{
    private void ShowPlanOverview()
    {
        planEditor.Hide();
        RefreshPlan();
        string focusName = (tab, worldTab) switch
        {
            (0, 1) => "PlanTime", (0, 5) => "PlanRules", (0, 7) => "PlanStaff", (0, 8) => "PlanSupply",
            _ => "PlanSettings"
        };
        (planOverview.GetNodeOrNull<Button>(focusName) ?? planOverview.GetNode<Button>("PlanSettings")).GrabFocus();
    }

    private void ShowPlanDetails(int section, int world = 0, ActorProfile? actor = null)
    {
        tab = section;
        if (tab == 0) worldTab = world;
        if (actor != null)
        {
            side = Array.FindIndex(scenario.Goals, g => g.Side == actor.Side);
            person = actor.Actor;
            taskId = null;
            if (actor.Vehicle != "") placementId = actor.Vehicle;
        }
        bool hideFocus = GetViewport().GuiGetFocusOwner()?.HasFocus(true) == false;
        planEditor.Show();
        RefreshPlan();
        form.FindNextValidFocus()?.GrabFocus(hideFocus);
    }

    private Label CaptionAt(string text, int x, int y, int w, int h, int size = 15, bool strong = false)
    {
        var label = A.Text(text, size, A.Ink, strong);
        label.ClipText = true;
        label.MouseFilter = MouseFilterEnum.Pass;
        label.TooltipText = text;
        return A.Place(planOverview, label, x, y, w, h);
    }

    private Button Link(string text, Action action, int x, int y, int w, int h, bool active = false)
    {
        var b = Act(text, action);
        b.ClipText = true;
        b.TooltipText = text;
        b.AddThemeFontOverride("font", A.Bold);
        b.AddThemeFontSizeOverride("font_size", 15);
        A.Paint(b, active ? AtlasAction.Selected : AtlasAction.Choice);
        return A.Place(planOverview, b, x, y, w, h);
    }

    private void DrawOverview(bool focusMachine = false)
    {
        var focus = GetViewport().GuiGetFocusOwner();
        string? restore = !focusMachine && focus is Button && focus.GetParent() == planOverview ? focus.Name.ToString() : null;
        Empty(planOverview);
        planOverview.AddChild(A.Header(AtlasPage.Setup, Go, sessionReturn));
        A.Paint(Link("←  Назад", Back, 1004, 88, 134, 36), AtlasAction.Secondary);
        var builds = ReadyBuilds;
        var missing = scenario.Vehicles.FirstOrDefault(v => !builds.Any(b => b.Id == v.BuildId && b.Version == v.Version));
        var disconnected = scenario.Actors.FirstOrDefault(a => a.Program.External && !trusted.ContainsKey(a.Actor));
        var currentVehicle = scenario.Vehicles.FirstOrDefault(v => v.Side == Side && v.Vehicle == placementId)
            ?? scenario.Vehicles.FirstOrDefault(v => v.Side == Side);
        string? reason = null;
        if (missing != null)
            reason = $"«{missing.Vehicle}» · нет сборки «{missing.BuildId}» в. {missing.Version}. Выберите версию в каталоге.";
        else if (disconnected != null)
            reason = $"«{disconnected.Actor}» · файл программы не подключён. Откройте «Роли» → участник → «Программа».";
        else if (currentVehicle != null && PinnedBuild(currentVehicle) is { } build)
            reason = PayloadNotice(currentVehicle, build);
        bool hasSession = sessionReturn != null;
        if (reason != null)
        {
            var warning = CaptionAt(hasSession ? "Новый бой  ·  " + reason : reason, 24, 128, 1112, 20, 14, true);
            if (missing == null && disconnected == null) warning.TooltipText += "\n" + PayloadHelp;
            warning.Name = "PlanWarning";
            warning.AddThemeColorOverride("font_color", A.Rust);
        }
        else CaptionAt(hasSession ? "Подготовка  ·  Изменения относятся к новому бою."
            : "Подготовка  ·  Выберите сценарий, роль и состав сторон.", 24, 128, 810, 20)
            .AddThemeColorOverride("font_color", A.Muted);

        A.Place(planOverview, new ColorRect { Color = A.Rule }, 238, 152, 1, 521);
        CaptionAt("ГОТОВЫЕ СЦЕНАРИИ", 24, 149, 208, 26, 14, true).AddThemeColorOverride("font_color", A.Muted);
        for (int i = 0; i < Presets.Length; i++)
        {
            int index = i;
            var preset = Presets[i];
            bool current = currentSource.Preset == index;
            var b = Link("", () => LoadPreset(index, scenario.Map, scenario.PlayerSide),
                14, 178 + i * 47, 222, 45, current);
            b.Name = $"Preset{index}";
            if (!current) A.Paint(b, AtlasAction.Link);
            b.AccessibilityName = $"{(current ? "✓ " : "")}{preset.Name} · {preset.Purpose}";
            b.TooltipText = $"Открыть «{preset.Name}» с выбранной картой и ролью. Правки можно вернуть отменой.";
            b.Draw += () => DrawPresetIcon(b, preset.Id);
            A.Place(b, A.Text(preset.Name, 15, A.Ink, true), 36, 2, 186, 21);
            A.Place(b, A.Text(preset.Purpose, 13, A.Muted), 36, 23, 186, 19);
        }
        A.Place(planOverview, new ColorRect { Color = A.Rule }, 24, 465, 204, 1);
        CaptionAt("МОИ СЦЕНАРИИ", 24, 471, 204, 24, 14, true).AddThemeColorOverride("font_color", A.Muted);
        var saved = A.Place(planOverview, Choice(savedPlans.Select(p => p.Name)), 24, 499, 204, 36);
        saved.Name = "SavedPlans";
        saved.Disabled = savedPlans.Length == 0;
        if (saved.Disabled) saved.Text = "Список пуст";
        else
        {
            saved.Select(Math.Max(0, Array.FindIndex(savedPlans, p => p.Name == currentSource.SavedName)));
            saved.MouseEntered += () => saved.TooltipText = saved.Text;
            Link("Открыть сохранённый", () => LoadPlan(savedPlans[saved.Selected]), 24, 540, 204, 37).Name = "OpenSaved";
        }
        var draft = Link("Вернуть черновик", RestorePlan, 24, saved.Disabled ? 558 : 582, 204, 38);
        draft.Name = "RestorePlan";
        draft.TooltipText = "Открыть последнее автосохранение, если оно есть. «Отменить правку» вернёт текущий сценарий.";
        A.Paint(draft, AtlasAction.Link);
        var settings = Link("Все настройки  ›", () => ShowPlanDetails(0), 24, 633, 204, 41);
        settings.Name = "PlanSettings";
        A.Paint(settings, AtlasAction.Secondary);

        placementId = currentVehicle?.Vehicle;
        Mission(currentVehicle);
        Roster(currentVehicle, focusMachine);

        A.Place(planOverview, new ColorRect { Color = A.Rule }, 24, 688, 1112, 1);
        var launch = Link("Открыть на паузе   →", StartPlan, 887, 702, 249, 46);
        launch.Name = "LaunchPlan";
        launch.AddThemeFontSizeOverride("font_size", 16);
        A.Paint(launch, AtlasAction.Primary);
        if (restore != null && planOverview.GetNodeOrNull<Button>(restore) is { Disabled: false } target)
            target.CallDeferred(Control.MethodName.GrabFocus);
    }

    private static void DrawPresetIcon(Button button, string id)
    {
        void Stroke(params Vector2[] path) => button.DrawPolyline(path, A.Deep, 1.6f, true);
        switch (id)
        {
            case "pass":
                Stroke(new(12, 24), new(28, 24), new(31, 27), new(28, 30), new(12, 30), new(9, 27), new(12, 24));
                Stroke(new(13, 23), new(16, 18), new(25, 18), new(27, 23));
                Stroke(new(25, 19), new(32, 16));
                break;
            case "mixed":
                Stroke(new(10, 25), new(18, 19), new(19, 12), new(21, 12), new(22, 19), new(30, 25),
                    new(30, 27), new(22, 24), new(21, 30), new(24, 32), new(16, 32), new(19, 30),
                    new(18, 24), new(10, 27), new(10, 25));
                break;
            case "communications":
                button.DrawCircle(new(20, 20), 2, A.Deep, antialiased: true);
                Stroke(new(16, 32), new(20, 21), new(24, 32));
                foreach (var radius in new[] { 6, 10 })
                    foreach (var angle in new[] { 0, Mathf.Pi })
                        button.DrawArc(new(20, 20), radius, angle - .8f, angle + .8f, 12, A.Deep, 1.6f, true);
                break;
            case "command":
                button.DrawRect(new Rect2(16, 13, 8, 6), A.Deep, false, 1.6f);
                Stroke(new(20, 19), new(20, 23));
                Stroke(new(13, 27), new(13, 23), new(27, 23), new(27, 27));
                foreach (int x in new[] { 10, 24 }) button.DrawRect(new Rect2(x, 27, 6, 5), A.Deep, false, 1.6f);
                break;
            case "campaign":
                button.DrawCircle(new(20, 22), 10, A.Deep, false, 1.6f, true);
                Stroke(new(20, 15), new(20, 22), new(25, 25));
                break;
            case "service":
                Stroke(new(10, 17), new(20, 12), new(30, 17), new(30, 28), new(20, 33), new(10, 28), new(10, 17),
                    new(20, 22), new(30, 17));
                Stroke(new(20, 22), new(20, 33));
                Stroke(new(15, 15), new(25, 20), new(25, 25));
                break;
        }
    }

    private void Mission(Placement? current)
    {
        var terrain = new Terrain(scenario.Map);
        DrawPositions(terrain, current);
        CaptionAt($"Карта  ·  {terrain.Width} × {terrain.Height} м", 538, 149, 246, 24, 15, true)
            .AddThemeColorOverride("font_color", A.Muted);
        var map = A.Place(planOverview, Choice(Maps.Select(id => new Terrain(id).Name)), 538, 175, 246, 36);
        map.Name = "OverviewMap";
        map.Select(Array.IndexOf(Maps, scenario.Map));
        map.ItemSelected += i => UpdatePlan(scenario with { Map = Maps[i] });

        var clock = TimeSpan.FromSeconds(scenario.Environment.StartSecond).ToString(@"hh\:mm\:ss");
        string limit = scenario.DurationUs % 3_600_000_000 == 0
            ? $"{scenario.DurationUs / 3_600_000_000} ч" : $"{Seconds(scenario.DurationUs)} с";
        CaptionAt($"Старт {clock}   ·   до {limit}", 538, 214, 246, 23, 15, true).Name = "PlanClock";
        CaptionAt(scenario.Mode == DecisionMode.Comparison ? "Сравнение программ" : "Интерактивная игра",
            538, 237, 246, 22).AddThemeColorOverride("font_color", A.Muted);
        Link("Время и среда  ›", () => ShowPlanDetails(0, 1), 538, 261, 246, 34).Name = "PlanTime";
        Link("Запасы и снабжение  ›", () => ShowPlanDetails(0, 8), 538, 299, 246, 34).Name = "PlanSupply";
        Link("Тип боя и цель · " + TeamPresentation.Name(Side), () => ShowPlanDetails(0, 5), 538, 337, 246, 34).Name = "PlanRules";
        if (scenario.Budget is { } budget) PlanCostButton(budget);
        else Link("Люди и смены  ›", () => ShowPlanDetails(0, 7), 538, 375, 246, 38).Name = "PlanStaff";

        var goals = A.Place(planOverview, new RichTextLabel { Name = "PlanGoals", SelectionEnabled = true },
            256, 424, 528, 127);
        goals.AddThemeFontOverride("normal_font", A.Body);
        goals.AddThemeFontSizeOverride("normal_font_size", 15);
        goals.AddThemeColorOverride("default_color", A.Ink);
        if (scenario.Contest is { } contest) DescribeContest(goals, contest);
        else DescribeClassic(goals);
        A.Place(planOverview, new ColorRect { Color = A.Rule }, 256, 556, 528, 1);
        CaptionAt("Ваша роль в бою", 256, 562, 168, 28, 18, true);
        if (!FeedButton())
            CaptionAt("До старта видны обе стороны", 431, 562, 353, 28, 14, true)
                .HorizontalAlignment = HorizontalAlignment.Right;
        for (int i = 0; i < 3; i++)
        {
            string? role = i == 2 ? null : scenario.Goals[i].Side;
            var choose = Link((scenario.PlayerSide == role ? "✓  " : "") + (role == null ? "Исследователь" : TeamPresentation.For(role, TeamSides).Caption), () =>
            {
                if (role == scenario.PlayerSide) return;
                if (role != null) SelectSide(role);
                UpdatePlan(scenario with { PlayerSide = role });
            }, 256 + i * 177, 594, 174, 36, scenario.PlayerSide == role);
            choose.Name = $"PlanRole{i}";
        }
        var help = CaptionAt(scenario.PlayerSide == null
            ? "Вы видите обе стороны и можете проверить решения участников."
            : "В бою вы даёте указания участникам своей стороны. Каждый действует по своим сведениям и полномочиям.",
            256, 633, 528, 50);
        help.AddThemeColorOverride("font_color", A.Muted);
        help.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        if (scenario.PlayerSide is { } player)
        {
            if (!DriveHandoverHint(help, player)) SupplyHint(help, player);
        }
        else if (scenario.Personnel().Length > 0)
        {
            var overview = scenario.WorkOrders.Length > 0 ? "Люди и работы обеих сторон" : "Занятость и утомление людей";
            var switchRole = scenario.Actors.Any(a => a.Program.AcceptsText)
                ? "Для указаний выберите участника в меню «Представление»."
                : "В меню «Представление» выберите, чьи сведения смотреть.";
            help.Text = $"{overview} — в «Резерве» (R).\n{switchRole}";
            help.TooltipText += "\n" + help.Text +
                "\nУказания доступны, если программа принимает текст. Для общего обзора снова выберите «Исследователь».";
        }
    }

    private bool FeedButton()
    {
        var fleet = Fleet;
        var recipients = scenario.Actors.Where(a => a.Side == Side && !a.Local && fleet.Contains(a.Vehicle))
            .OrderByDescending(a => a.Vehicle == placementId).ThenByDescending(a => a.Actor == person);
        foreach (var actor in recipients)
        {
            var extra = actor.Feeds.FirstOrDefault(f => f.Source != actor.Vehicle && fleet.Contains(f.Source));
            if (extra == null) continue;
            var other = fleet.FirstOrDefault(id => id != actor.Vehicle && !actor.Feeds.Any(f => f.Source == id)) ?? actor.Vehicle;
            var button = Link($"{actor.Actor} · Состояние и наблюдения  ›", () =>
            {
                if (person != actor.Actor) taskId = null;
                person = actor.Actor;
                communicationTab = 2;
                ShowPlanDetails(4);
            }, 431, 558, 353, 34);
            button.Name = "PlanFeeds";
            button.AccessibilityName = button.TooltipText = $"Данные машин · получатель «{actor.Actor}». " +
                $"Сравните строки «{extra.Source}» и «{other}».\n" +
                "Телеметрия сообщает состояние машины, поток передаёт наблюдения датчиков. Доставка зависит от связи и прав.";
            if (A.Bold.GetStringSize(button.Text, fontSize: 15).X > button.Size.X - 16)
                button.Text = "Данные машин · состояние и наблюдения  ›";
            return true;
        }
        return false;
    }

    private bool DriveHandoverHint(Label help, string player)
    {
        bool FreeAtStart(ActorProfile a) => !a.Human ||
            a.InitialTasks.Length == 0 && !scenario.Functions.Any(f => f.Actor == a.Actor) &&
            !scenario.People.Any(p => p.Id == a.Actor && (!p.Operator || p.Rest.Any(r => r.StartUs == 0)));

        foreach (var grant in scenario.Permissions.Where(p => p.Allowed &&
            p.Key is { Kind: PermissionKind.ManageFunction, Function: FunctionKind.Drive }))
        {
            var id = grant.Key.Endpoint;
            var manager = scenario.Actors.FirstOrDefault(a => a.Side == player && a.Actor == grant.Key.Actor);
            if (manager == null || manager.Program != ProgramSpec.Reference || InStaffReserve(manager.Actor)) continue;
            var vehicle = scenario.Vehicles.FirstOrDefault(v => v.Side == player && v.Vehicle == id);
            if (vehicle == null || InReserve(vehicle) || PinnedBuild(vehicle)?.Design.Owner(FunctionKind.Drive) == null) continue;
            var holder = scenario.Functions.FirstOrDefault(f => f.Vehicle == id && f.Function == FunctionKind.Drive)?.Actor;
            if (holder == null || !ReferenceHints.CanNameTransferVehicle(id)) continue;
            var candidate = scenario.Actors.FirstOrDefault(a => a.Side == player && a.Actor != holder &&
                !InStaffReserve(a.Actor) && FreeAtStart(a) && ReferenceHints.CanName(a.Actor) &&
                scenario.Permissions.Any(p => p.Allowed &&
                    p.Key == new PermissionKey(a.Actor, PermissionKind.Candidate, id, FunctionKind.Drive)));
            if (candidate == null) continue;

            var action = manager.Directive == null ? "Дать указание" : "Изменить указание";
            var route = $"«Чьи сведения» → «{manager.Actor}» → «{action}».";
            var example = $"«Передай движение {id} / {candidate.Actor}». Если ждёт, начните с «Действуй;».";
            help.TooltipText = $"{route}\nЗапрос смены · {example}\n" +
                "«Действуй» снимает ожидание по инструкции и может возобновить другие действия. Устав не меняется.\n" +
                (manager.Directive == null ? "" : "«Заменить указание» заменит весь текст предыдущего указания.\n") +
                $"На старте движением управляет «{holder}». " +
                $"При участии человека подготовка займёт {Seconds(scenario.HandoverUs)} с после приёма запроса.\n{help.Text}";
            if (A.Body.GetStringSize(route, fontSize: 15).X > help.Size.X)
                route = "Смена управляющего движением · имя в подсказке.";
            if (A.Body.GetStringSize(example, fontSize: 15).X > help.Size.X)
                example = "Наведите курсор, чтобы увидеть указание целиком.";
            help.Text = $"{route}\n{example}";
            return true;
        }
        return false;
    }

    private void SupplyHint(Label help, string player)
    {
        var warehouse = scenario.Boards.FirstOrDefault(b => b.Side == player)?.Address;
        if (warehouse == null) return;
        bool CanIssue(string actor, StockItem item) => item.Warehouse == warehouse &&
            scenario.Permissions.Any(p => p.Allowed && p.Key == new PermissionKey(actor,
                PermissionKind.IssueStock, warehouse, Scope: item.Scope));
        var supplier = scenario.Actors.FirstOrDefault(a => a.Side == player && a.Role == ActorRole.Supply &&
            !InStaffReserve(a.Actor) && scenario.Stock.Any(i => CanIssue(a.Actor, i)));
        if (supplier == null) return;

        var route = $"В бою выберите «Чьи сведения» → «{supplier.Actor}» → «Резерв».";
        int scheduled = scenario.Deliveries.Count(d => d.Author == supplier.Actor &&
            d.Order.Warehouse == warehouse && !d.Order.Cancel);
        var work = scenario.WorkOrders.FirstOrDefault(w => w.Kind == WorkKind.Replace &&
            scenario.Vehicles.Any(v => v.Side == player && v.Vehicle == w.Vehicle) &&
            scenario.Stock.Any(i => i.Id == w.Item && CanIssue(supplier.Actor, i)));
        const string general = "В «Резерве» оформляют заявки на снабжение. Цель боя выше.";
        var detail = scheduled > 0 ? $"Заявок в расписании — {scheduled}. Сверьте номер и свободный остаток."
            : work == null ? general : $"Замена по заявке · «{work.Item}» → «{work.Vehicle}». Цель боя выше.";
        help.TooltipText = $"{route}\n{detail}\n{help.Text}";
        if (scheduled > 0 && scenario.WorkOrders.Length > 0 && scenario.Personnel().Length > 0)
        {
            var count = $"Заявок в плане — {scheduled}.";
            route = $"«Чьи сведения» → «{supplier.Actor}» → «Резерв». {count}";
            if (A.Body.GetStringSize(route, fontSize: 15).X > help.Size.X)
                route = $"«Чьи сведения» → снабженец → «Резерв». {count}";
            detail = "Люди и работы обеих сторон — начните в роли «Исследователь».";
            help.TooltipText += "\n" + detail;
        }
        else if (A.Body.GetStringSize(route, fontSize: 15).X > help.Size.X)
            route = "В бою «Чьи сведения» → снабженец → «Резерв».";
        if (A.Body.GetStringSize(detail, fontSize: 15).X > help.Size.X) detail = general;
        help.Text = $"{route}\n{detail}";
    }

    private void DescribeClassic(RichTextLabel goals)
    {
        static string Requirement(Goal g) => g.Function switch
        {
            FunctionKind.Payload => "рабочая нагрузка с питанием, каналом управления и зарядом",
            FunctionKind.Camera => "включённый датчик, питание, управление и линия данных",
            FunctionKind.Drive => "включённый исправный привод",
            FunctionKind.Controller => "работающий контроллер",
            _ => "работающая радиосвязь"
        };

        var first = scenario.Goals[0];
        var second = scenario.Goals[1];
        bool shared = first.Center == second.Center && first.RadiusM == second.RadiusM && first.Function == second.Function;
        if (scenario.EndWhen != null) goals.AddText($"Досрочное завершение при успехе «{TeamPresentation.Name(scenario.EndWhen)}».\n");
        if (shared)
        {
            goals.AddText($"К концу боя в круге нужна хотя бы одна машина из списка стороны.\nТребуется {Requirement(first)}.\n");
            goals.AddText($"Центр круга · X {first.Center.X} м, Y {first.Center.Y} м. Радиус {first.RadiusM} м.\n");
        }
        else goals.AddText("К концу боя в круге нужна хотя бы одна из указанных машин с работающей функцией.\n");
        foreach (var g in scenario.Goals)
        {
            string[] ids = g.Vehicles ?? scenario.Vehicles.Where(v => v.Side == g.Side).Select(v => v.Vehicle).ToArray();
            goals.PushFont(A.Bold);
            goals.PushColor(SideColor(g.Side));
            goals.AddText($"{TeamPresentation.For(g.Side, TeamSides).Caption}  ·  {string.Join(" или ", ids)}");
            goals.Pop();
            goals.Pop();
            if (!shared) goals.AddText($"  —  {Requirement(g)}. Центр ({g.Center.X}, {g.Center.Y}) м, радиус {g.RadiusM} м.");
            goals.AddText("\n");
        }
    }

    private void SelectSide(string team, string? id = null)
    {
        side = Array.FindIndex(scenario.Goals, g => g.Side == team);
        person = taskId = conditionPart = null;
        placementId = id;
    }
}
