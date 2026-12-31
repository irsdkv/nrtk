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
        var current = scenario.Vehicles.FirstOrDefault(v => v.Side == Side && v.Vehicle == placementId)
            ?? scenario.Vehicles.FirstOrDefault(v => v.Side == Side);
        placementId = current?.Vehicle;

        bool? affordable = null;
        string? budgetProblem = null;
        PriceQuote? budgetQuote = null;
        string? budgetAmount = null;
        if (scenario.Budget is { } budget)
        {
            budgetAmount = PreviewCost(() =>
            {
                var quote = budgetQuote = PlanQuote(scenario, budget.Side);
                affordable = quote.Affordable;
                if (!quote.Affordable)
                    budgetProblem = $"«{TeamPresentation.Name(budget.Side)}» · {PlanTotal(quote)}. Уменьшите состав или запас.";
                return PlanTotal(quote);
            });
        }
        PreparationStep(current, missing, disconnected, budgetProblem);
        PreparationMap(current);
        PreparationGoal();
        PreparationRole();
        Roster(current, focusMachine);

        A.Place(planOverview, new ColorRect { Color = A.Rule }, 24, 688, 1112, 1);
        if (scenario.Budget is { } priced) PlanCostButton(priced, budgetQuote, budgetAmount!);
        var launch = Link("Открыть бой на паузе   →", StartPlan, 887, 702, 249, 46);
        launch.Name = "LaunchPlan";
        launch.AddThemeFontSizeOverride("font_size", 16);
        A.Paint(launch, AtlasAction.Primary);
        launch.Disabled = missing != null || disconnected != null || affordable == false;
        launch.TooltipText = missing != null ? "Сначала выберите доступную сборку для «" + missing.Vehicle + "»."
            : disconnected != null ? "Сначала подключите программу участника «" + disconnected.Actor + "»."
            : budgetProblem != null ? budgetProblem
            : "Проверить сценарий и программы. Бой откроется на паузе.";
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
