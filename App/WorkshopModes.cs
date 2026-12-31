using Godot;
using A = Nrtk.AtlasUi;

namespace Nrtk;

public partial class Workshop
{
    private readonly ColorRect modes = new() { Name = "BattleModes", Color = A.Paper, Size = new(1160, 760) };
    private Action? modeBack;

    private static Label ModeText(Control parent, string text, int x, int y, int w, int h,
        int size = 16, bool strong = false, Color? tint = null)
    {
        var label = A.Text(text, size, tint ?? A.Ink, strong);
        label.ClipText = true;
        label.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        if (size >= 22) label.AddThemeFontOverride("font", A.Display);
        return A.Place(parent, label, x, y, w, h);
    }

    private void ModePage(string title, string detail, Action? backTo = null, string backLabel = "Все типы боя")
    {
        modeBack = backTo;
        Empty(modes);
        modes.AddChild(A.Header(AtlasPage.Modes, page =>
        {
            if (page == AtlasPage.Modes) ShowModes();
            else Go(page);
        }, sessionReturn));
        A.Place(modes, A.Heading(title), 24, 71, 905, 44);
        ModeText(modes, detail, 24, 114, 945, 27, 15, tint: A.Muted);
        if (backTo != null)
            A.Place(modes, A.ActionButton("←   " + backLabel, backTo, AtlasAction.Secondary), 980, 88, 156, 40).Name = "ModesBack";
    }

    private static string ModeTime(Scenario plan) => DurationCaption(plan.DurationUs);

    private static void FocusChoice(Control choice, bool hideFocus)
    {
        choice.GrabFocus(hideFocus);
        // Back from the catalog or editor reveals this page without rebuilding it.
        choice.Connect(CanvasItem.SignalName.VisibilityChanged, Callable.From(() =>
        {
            if (IsInstanceValid(choice) && choice.IsVisibleInTree() && choice.GetViewport().GuiGetFocusOwner() == null)
                choice.GrabFocus();
        }), (uint)ConnectFlags.Deferred);
    }

    private void ShowModes(BattleKind focus = BattleKind.Position) => ShowModeChoices(false, focus);

    private void ShowExercises(BattleKind focus = BattleKind.Position) => ShowModeChoices(true, focus);

    private void ShowModeChoices(bool exercises, BattleKind focus)
    {
        bool hideFocus = GetViewport().GuiGetFocusOwner()?.HasFocus(true) == false;
        ModePage(exercises ? "Короткие упражнения" : "Выберите бой",
            exercises ? "Небольшие составы и несколько минут, чтобы разобраться с одной задачей."
                : "Выберите задачу и сторону. Состав и исходные указания проверьте в подготовке.",
            exercises ? () => ShowModes() : null, "Командные бои");
        var pass = Battle.ReadPreset("pass");
        var catalog = MatchCatalog;
        string? player = firstSide;
        int n = 0;
        foreach (var (kind, exerciseName) in PlanKinds)
        {
            if (kind == null) continue;
            bool endurance = kind == BattleKind.Endurance;
            EnduranceSelection? choice = !exercises && endurance
                ? enduranceSelection ??= new(PreparedEndurance.DefaultDefenders(catalog)) : null;
            var plan = exercises
                ? ContestPresets.Create(pass, supplied, kind.Value, pass.Goals[endurance ? 1 : 0].Side)
                : kind switch
                {
                    BattleKind.Position => CompetitiveMatches.Position(pass, catalog, player),
                    BattleKind.Flag => CompetitiveMatches.Flag(pass, catalog, player),
                    BattleKind.Elimination => CompetitiveMatches.Elimination(pass, catalog, player),
                    BattleKind.Endurance => choice!.Prepare(pass, catalog),
                    _ => throw new InvalidOperationException("Неизвестный тип готового боя.")
                };
            string name = exercises ? exerciseName : kind switch
            {
                BattleKind.Position => CompetitiveMatches.PositionTitle,
                BattleKind.Flag => CompetitiveMatches.FlagTitle,
                BattleKind.Elimination => CompetitiveMatches.EliminationTitle,
                _ => exerciseName
            };
            void Open()
            {
                if (exercises || endurance) ShowMission(name, plan, choice);
                else ShowTeamMission(name, plan);
            }
            var card = A.Place(modes, A.ActionButton("", Open, AtlasAction.Secondary),
                24 + n % 2 * 564, 152 + n / 2 * 254, 548, 238);
            card.Name = $"{(exercises ? "Exercise" : "Mode")}{kind}";
            card.AccessibilityName = name;
            A.Place(card, Battle.ModeStamp(plan, catalog), 3, 3, 190, 232);
            var number = A.Place(card, new ColorRect { Color = A.Ink, MouseFilter = MouseFilterEnum.Ignore }, 10, 12, 36, 27);
            ModeText(number, $"{++n:00}", 0, 0, 36, 27, 14, true, A.White).HorizontalAlignment = HorizontalAlignment.Center;
            string horizon = !exercises && endurance
                ? $"{DurationCaption(EnduranceMinutes[0] * 60_000_000L)}–{DurationCaption(EnduranceMinutes[^1] * 60_000_000L)}"
                : "до " + ModeTime(plan);
            string meta = $"{new Terrain(plan.Map).Name.ToUpperInvariant()} · {horizon.ToUpperInvariant()}";
            ModeText(card, meta, 208, 12, 323, 25, 13, true, A.Muted);
            string cardTitle = exercises ? name : kind switch
            {
                BattleKind.Position => "Контроль переправы",
                BattleKind.Flag => "Флаг и возвращение",
                _ => exerciseName
            };
            ModeText(card, cardTitle, 208, 42, 323, 63, 24).VerticalAlignment = VerticalAlignment.Top;
            string aim = kind switch
            {
                BattleKind.Position => exercises ? "Займите круг без соперника или прервите захват."
                    : $"Удержите переправу {DurationCaption(plan.Contest!.CaptureSeconds * 1_000_000L)} подряд или сорвите захват.",
                BattleKind.Elimination => "Уничтожьте все защищаемые платформы или сохраните хотя бы одну.",
                BattleKind.Endurance => $"{TeamPresentation.Name(plan.Budget!.Side)}: оборона в пределах {plan.Budget.Limit:N0} кр. Не отдайте позицию и сохраните платформу.",
                _ => exercises ? "Увезите флаг на свою базу или помешайте доставке."
                    : "Увезите флаг на свою базу или сорвите возвращение через переправы."
            };
            ModeText(card, aim, 208, 108, 321, 65, 16).VerticalAlignment = VerticalAlignment.Top;
            var own = MatchRoster.Read(plan, plan.Budget?.Side ?? plan.Goals[0].Side);
            ModeText(card, !exercises && endurance
                ? $"{own.Deployed} на старте + {own.Reserve} в резерве · атака {choice!.Attackers} всего"
                : MatchForce(plan), 208, 172, 321, 27, 12, tint: A.Muted);
            ModeText(card, exercises ? "Разобрать задачу   →" : endurance ? "Задача и бюджет   →" : "Сторона и подготовка   →",
                208, 200, 321, 29, 15, true, A.Teal);
            if (kind == focus && !card.Disabled) FocusChoice(card, hideFocus);
        }

        A.Place(modes, new ColorRect { Color = A.Rule }, 24, 688, 1112, 1);
        ModeText(modes, exercises ? "Командные бои" : "Короткие упражнения", 24, 703, 220, 42, 16, true);
        ModeText(modes, exercises ? "Большие участки, разные роли и конечный резерв."
            : "Захват, выживание, флаг и бюджет на небольших составах.", 260, 703, 570, 42, 14, tint: A.Muted);
        A.Place(modes, A.ActionButton(exercises ? "Выбрать бой   →" : "К упражнениям   →", exercises
            ? () => ShowModes() : () => ShowExercises(), AtlasAction.Secondary), 855, 704, 281, 42);
    }

    private void ShowMission(string name, Scenario plan, EnduranceSelection? endurance = null)
    {
        bool hideFocus = GetViewport().GuiGetFocusOwner()?.HasFocus(true) == false;
        var rules = plan.Contest!;
        bool attacking = plan.PlayerSide == plan.EndWhen;
        var ground = new Terrain(plan.Map);
        string side = attacking ? "атака" : "оборона";
        ModePage(name, $"{TeamPresentation.For(plan.PlayerSide).Name}  ·  {side}     /     {ground.Name}  ·  {ground.Width} × {ground.Height} м     /     Лимит {ModeTime(plan)}",
            endurance == null ? () => ShowExercises(rules.Kind) : () => ShowModes(rules.Kind));
        const int size = 522, x = 586, w = 550;
        A.Place(modes, Battle.MissionMap(plan, MatchCatalog, size), 24, 152, size, size);
        A.Place(modes, new ColorRect { Color = A.Rule }, 24, 688, 1112, 1);
        if (rules.Kind == BattleKind.Endurance)
        {
            if (endurance != null)
            {
                ShowPreparedEndurance(name, plan, endurance, hideFocus);
                return;
            }
            ShowEndurance(name, plan, hideFocus);
            return;
        }

        foreach (var goal in plan.Goals)
        {
            bool attack = goal.Side == plan.EndWhen, active = goal.Side == plan.PlayerSide;
            string role = attack ? "Атака" : "Оборона";
            var tab = A.ActionButton($"{(active ? "✓   " : "")}{role}  ·  {TeamPresentation.Name(goal.Side)}",
                () => ShowMission(name, plan with { PlayerSide = goal.Side }),
                active ? AtlasAction.Selected : AtlasAction.Choice);
            A.Place(modes, tab, attack ? x : x + 280, 152, 270, 46).Name = attack ? "Attack" : "Defense";
            if (active) FocusChoice(tab, hideFocus);
        }

        var actor = plan.Actors.First(a => a.Side == plan.PlayerSide);
        var (title, goalText, action, rule) = rules.Kind switch
        {
            BattleKind.Position => (
                attacking ? "Захватите позицию" : "Удержите позицию",
                $"Для победы Красные должны провести в круге {rules.CaptureSeconds} с подряд без машин Синих. Учитываются машины на земле с рабочим приводом.",
                attacking ? "«Атлас» направится в круг. Следите за отсчётом. Если «Вега» войдёт в круг или «Атлас» выйдет, захват начнётся заново."
                    : "«Вега» направится в круг. Успейте войти, пока идёт отсчёт захвата. Одного входа достаточно, чтобы обнулить время.",
                "Чтобы сменить маршрут, нажмите «Дать указание» и введите, например, «К точке 82 80»."),
            BattleKind.Elimination => (
                attacking ? "Уничтожьте «Вегу»" : "Сохраните «Вегу»",
                "Красные побеждают, если уничтожат платформу «Веги». Отказ привода, поломка камеры и потеря связи сами по себе исход не решают.",
                attacking ? "Дождитесь наблюдения цели. Оператор сам решит, когда применить орудие. Проверяйте его решения в журнале."
                    : "Следите за донесениями. При угрозе нажмите «Дать указание» и задайте новую точку маршрута, например «К точке 135 80».",
                "В этом бою нет зоны захвата. Положение машины в момент окончания боя не влияет на победу."),
            _ => (
                attacking ? "Доставьте флаг на свою базу" : "Защитите флаг",
                "Красные должны взять флаг на базе Синих и вернуться с ним на свою базу. Нужна машина на земле с рабочим приводом.",
                attacking ? "Оператор выберет курс к флагу, а домой — только по свежим данным «Атласа» о флаге на борту. Если задали свой маршрут, снимите указание для возврата."
                    : "Оператор выберет курс к флагу. Держите «Вегу» с рабочим приводом в круге базы, чтобы «Атлас» не забрал флаг.",
                "Красные могут снова подобрать выпавший флаг. Если машина Синих с рабочим приводом войдёт в его зону, флаг вернётся на базу Синих.")
        };
        ModeText(modes, title, x, 221, w, 45, 28);
        ModeText(modes, goalText, x, 276, w, 92, 17).VerticalAlignment = VerticalAlignment.Top;
        ModeText(modes, $"Оператор «{actor.Actor}»   /   машина «{actor.Vehicle}»", x, 382, w, 33, 18, true);
        ModeText(modes, action, x, 422, w, 99, 17).VerticalAlignment = VerticalAlignment.Top;
        A.Place(modes, new ColorRect { Color = A.Warm }, x, 540, w, 124);
        A.Place(modes, new ColorRect { Color = A.Gold }, x, 540, 3, 124);
        ModeText(modes, "По истечении времени побеждает оборона.", x + 18, 550, w - 36, 30, 16, true);
        ModeText(modes, rule, x + 18, 581, w - 36, 76);
        ModeText(modes, "На карте нажмите «Начать бой». Операторы могут действовать без ваших указаний.",
            24, 698, 640, 50, 15, tint: A.Muted);
        ModeActions(name, plan, 699, 701, 437);
    }

    private void ShowEndurance(string name, Scenario plan, bool hideFocus)
    {
        const int x = 586, w = 550;
        var budget = plan.Budget!;
        string attack = plan.EndWhen!;
        long cost = Prices.Quote(plan, supplied, attack).Total;
        ModeText(modes, $"ВАША ЗАДАЧА   /   {TeamPresentation.Name(budget.Side)}", x, 152, w, 26, 14, true, TeamSymbols.Color(budget.Side, plan.Goals.Select(g => g.Side)));
        ModeText(modes, "Удержите позицию до конца боя", x, 178, w, 43, 28);

        void Step(int number, int y, string heading, string detail)
        {
            var badge = ModeText(modes, number.ToString(), x, y + 20, 36, 36, 15, true);
            badge.HorizontalAlignment = HorizontalAlignment.Center;
            badge.Draw += () => badge.DrawCircle(new(18, 18), 17, A.Edge, false, 1, true);
            ModeText(modes, heading, x + 54, y, w - 54, 25, 16, true);
            ModeText(modes, detail, x + 54, y + 25, w - 54, 73).VerticalAlignment = VerticalAlignment.Top;
        }
        Step(1, 226, "Въедьте в круг, чтобы прервать захват.",
            $"Сторона «{TeamPresentation.Name(attack)}» захватит позицию, если продержится в круге {plan.Contest!.CaptureSeconds} с подряд без защитников. В круге учитываются машины на земле с рабочим приводом. Орудие не нужно.");
        Step(2, 327, "Сохраните хотя бы одну платформу.",
            "Если все платформы Синих уничтожены, Красные побеждают сразу. Без привода платформа может уцелеть, но не прерывает захват.");

        A.Place(modes, new ColorRect { Color = A.Rule }, x, 434, w, 1);
        A.Place(modes, new ColorRect { Color = A.Rule }, x + 283, 453, 1, 104);
        ModeText(modes, $"ВЫ   ·   {TeamPresentation.Name(budget.Side).ToUpperInvariant()}", x + 4, 449, 266, 26, 14, true, TeamSymbols.Color(budget.Side, plan.Goals.Select(g => g.Side)));
        ModeText(modes, $"до {budget.Limit} кредитов", x + 4, 475, 266, 37, 25);
        ModeText(modes, "От 1 до 3 машин с оснащением и зарядами", x + 4, 512, 266, 50);
        ModeText(modes, $"{TeamPresentation.Name(attack).ToUpperInvariant()}   ·   ТРИ ВОЛНЫ", x + 300, 449, 250, 26, 14, true, TeamSymbols.Color(attack, plan.Goals.Select(g => g.Side)));
        ModeText(modes, $"{plan.Vehicles.Count(v => v.Side == attack)} машин", x + 300, 475, 250, 37, 25);
        ModeText(modes, $"{cost:N0} кредитов\nПополнений нет", x + 300, 512, 250, 50);

        A.Place(modes, new ColorRect { Color = A.Warm }, x, 595, w, 68);
        A.Place(modes, new ColorRect { Color = A.Gold }, x, 595, 3, 68);
        ModeText(modes, $"Продержитесь {ModeTime(plan)}, чтобы победить.", x + 18, 604, w - 36, 25, 16, true);
        ModeText(modes, "Стоимость потерь сравните после боя. Она не влияет на победу.", x + 18, 629, w - 36, 25, 15);
        ModeText(modes, "После старта операторы сами поведут машины к позиции.", 24, 701, 840, 47, 15, tint: A.Muted);
        var choose = A.Place(modes, A.ActionButton("Собрать отряд   →", () => ShowBudget(name, plan), AtlasAction.Primary),
            908, 701, 228, 47);
        choose.Name = "ChooseDefense";
        FocusChoice(choose, hideFocus);
    }

    private void ModeActions(string name, Scenario? plan, int x, int y, int w, Action<Episode>? launched = null,
        EnduranceSelection? endurance = null, bool canLaunch = true,
        Func<(Scenario? Plan, EnduranceSelection? Selection, bool Affordable)>? prepareEndurance = null)
    {
        var edit = A.Place(modes, A.ActionButton("В подготовку", () =>
        {
            var current = prepareEndurance == null ? (Plan: plan, Selection: endurance, Affordable: canLaunch) : prepareEndurance();
            if (current.Plan == null) return;
            Go(AtlasPage.Setup);
            if (!setup.Visible || !FieldsReady()) return;
            LoadPlan(new(name, current.Plan));
        }, AtlasAction.Secondary), x, y, 165, 47);
        edit.Name = "EditMission";
        edit.TooltipText = "Изменить этот сценарий. Прежний план можно вернуть кнопкой «Отменить правку».";
        var play = A.Place(modes, A.ActionButton("Открыть на паузе   →", () => ConfirmStart(() =>
        {
            // A canceled or rebuilt roster no longer owns the launch callback.
            if (!IsInstanceValid(edit) || !edit.IsVisibleInTree()) return;
            var current = prepareEndurance == null ? (Plan: plan, Selection: endurance, Affordable: canLaunch) : prepareEndurance();
            if (current.Plan == null || !current.Affordable) return;
            var catalog = MatchCatalog;
            Episode next;
            try
            {
                next = Episode.Load(Scenario.Write(catalog.ForScenario(current.Plan)), Scenario.Write(current.Plan), cutReturnUs);
            }
            catch (Exception error)
            {
                A.ShowError(this, "Не удалось открыть бой", LocalFile.Explain(error));
                return;
            }
            trusted.Clear();
            quickDefense = current.Plan.Contest?.Kind == BattleKind.Endurance ? next.Scenario : null;
            quickDefenseCatalog = quickDefense == null ? null : catalog.ForScenario(current.Plan);
            quickEndurance = current.Selection;
            Started!.Invoke(next, []);
            launched?.Invoke(next);
        }), AtlasAction.Primary), x + 176, y, w - 176, 47);
        play.Name = "LaunchMission";
        edit.Disabled = plan == null;
        play.Disabled = plan == null || !canLaunch;
    }
}
