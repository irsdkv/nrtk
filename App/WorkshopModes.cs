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
        }, hasSession));
        ModeText(modes, title, 24, 75, 905, 50, 36);
        ModeText(modes, detail, 25, 124, 920, 32, tint: A.Muted);
        if (backTo != null)
            A.Place(modes, A.ActionButton("←   " + backLabel, backTo, A.Pale, A.Ink), 962, 94, 174, 44).Name = "ModesBack";
    }

    private static string ModeTime(Scenario plan) => TimeSpan.FromMicroseconds(plan.DurationUs).ToString(@"mm\:ss");

    private void ShowModes()
    {
        ModePage("Выберите тип боя", "Разберите задачу, выберите сторону и откройте бой на паузе.");
        var pass = Battle.ReadPreset("pass");
        int n = 0;
        foreach (var (kind, name) in PlanKinds)
        {
            if (kind == null) continue;
            bool endurance = kind == BattleKind.Endurance;
            var plan = ContestPresets.Create(pass, supplied, kind.Value, pass.Goals[endurance ? 1 : 0].Side);
            var card = A.Place(modes, A.ActionButton("", () => ShowMission(name, plan), A.White, A.Ink),
                24 + n % 2 * 564, 169 + n / 2 * 251, 548, 235);
            card.Name = $"Mode{kind}";
            card.AccessibilityName = name;
            A.Place(card, Battle.ModeStamp(plan, supplied), 2, 2, 195, 231);
            var number = A.Place(card, new ColorRect { Color = A.Ink, MouseFilter = MouseFilterEnum.Ignore }, 12, 12, 36, 27);
            ModeText(number, $"{++n:00}", 0, 0, 36, 27, 14, true, A.White).HorizontalAlignment = HorizontalAlignment.Center;
            ModeText(card, $"{ModeTime(plan)}   ·   {(endurance ? "Оборона" : "Атака / оборона")}", 216, 15, 317, 26, 15, true, A.Muted);
            ModeText(card, name, 216, 43, 317, 65, 24).VerticalAlignment = VerticalAlignment.Top;
            string aim = kind switch
            {
                BattleKind.Position => "Займите позицию без соперника или прервите захват своей машиной.",
                BattleKind.Elimination => "Уничтожьте выбранную машину обороны или сохраните её до конца боя.",
                BattleKind.Endurance => "Соберите отряд в пределах бюджета. Выдержите три волны атаки.",
                _ => "Увезите флаг обороны на свою базу или помешайте доставке."
            };
            ModeText(card, aim, 216, 110, 310, 75).VerticalAlignment = VerticalAlignment.Top;
            ModeText(card, "Разобрать задачу   →", 216, 188, 315, 35, 16, true, A.Teal);
        }

        A.Place(modes, new ColorRect { Color = A.Pale }, 24, 673, 1112, 73);
        ModeText(modes, "Классический сценарий", 46, 681, 700, 26, 17, true);
        ModeText(modes, "Для первого знакомства — готовые машины и своя цель у каждой стороны.", 46, 708, 800, 27, 15);
        A.Place(modes, A.ActionButton("К первому бою   →", () => Go(AtlasPage.Home), A.White, A.Ink), 927, 688, 188, 43);
    }

    private void ShowMission(string name, Scenario plan)
    {
        var rules = plan.Contest!;
        bool attacking = plan.PlayerSide == plan.EndWhen;
        var ground = new Terrain(plan.Map);
        ModePage(name, $"{ground.Name}  ·  до {ModeTime(plan)}  ·  при истечении времени побеждает оборона", ShowModes);
        A.Place(modes, Battle.MissionMap(plan), 24, 169, 576, 576);
        const int x = 624, w = 512;
        bool endurance = rules.Kind == BattleKind.Endurance;
        if (endurance)
            ModeText(modes, $"ОБОРОНА   /   {plan.PlayerSide}    ·    ТРИ ВОЛНЫ АТАКИ", x, 169, w, 46, 16, true, A.Teal);
        else foreach (var goal in plan.Goals)
        {
            bool attack = goal.Side == plan.EndWhen, active = goal.Side == plan.PlayerSide;
            string role = attack ? "Атака" : "Оборона";
            var tab = A.ActionButton($"{(active ? "✓   " : "")}{role}  ·  {goal.Side}",
                () => ShowMission(name, plan with { PlayerSide = goal.Side }),
                active ? A.Deep : A.Pale, active ? A.White : A.Ink);
            A.Place(modes, tab, attack ? x : x + 258, 169, 254, 46).Name = attack ? "Attack" : "Defense";
        }

        var actor = plan.Actors.First(a => a.Side == plan.PlayerSide);
        var (title, goalText, action, rule) = rules.Kind switch
        {
            BattleKind.Position => (
                attacking ? "Захватите позицию" : "Удержите позицию",
                $"Для победы Север должен провести в круге {rules.CaptureSeconds} с подряд без машин Юга. Учитываются машины на земле с рабочим приводом.",
                attacking ? "«Атлас» направится в круг. Следите за отсчётом. Если «Вега» войдёт в круг или «Атлас» выйдет, захват начнётся заново."
                    : "«Вега» направится в круг. Успейте войти, пока идёт отсчёт захвата. Одного входа достаточно, чтобы обнулить время.",
                "Чтобы сменить маршрут, нажмите «Дать указание» и введите, например, «К точке 82 80»."),
            BattleKind.Elimination => (
                attacking ? "Уничтожьте «Вегу»" : "Сохраните «Вегу»",
                "Север побеждает, если уничтожит платформу «Веги». Отказ привода, поломка камеры и потеря связи сами по себе исход не решают.",
                attacking ? "Дождитесь наблюдения цели. Оператор сам решит, когда применить орудие. Проверяйте его решения в журнале."
                    : "Следите за донесениями. При угрозе нажмите «Дать указание» и задайте новую точку маршрута, например «К точке 135 80».",
                "В этом бою нет зоны захвата. Положение машины в момент окончания боя не влияет на победу."),
            BattleKind.Endurance => (
                "Удержите позицию до конца боя",
                $"Сохраните хотя бы одну платформу. Она может уцелеть и без привода. Не дайте Северу удержать круг {rules.CaptureSeconds} с подряд без защитников.",
                $"В круге учитываются машины на земле с рабочим приводом. Ваша машина прерывает захват даже без орудия. На 1–3 машины с оснащением и зарядами — {plan.Budget!.Limit} кр.",
                $"У Севера {plan.Vehicles.Count(v => v.Side == plan.EndWhen)} машин на {Prices.Quote(plan, supplied, plan.EndWhen!).Total} кр. Пополнений нет. Стоимость уничтоженной и потерянной техники считается отдельно."),
            _ => (
                attacking ? "Доставьте флаг на свою базу" : "Защитите флаг",
                "Север должен взять флаг на базе Юга и вернуться с ним на свою базу. Нужна машина на земле с рабочим приводом.",
                attacking ? "«Атлас» поедет за флагом и после подбора повернёт домой. Если вы задали свой маршрут, снимите указание для автоматического возврата."
                    : "«Вега» направится к флагу. Оставайтесь в круге базы с рабочим приводом, чтобы не дать «Атласу» забрать флаг.",
                "Выпавший флаг можно подобрать снова. Если к нему первой подойдёт машина обороны, флаг вернётся на базу Юга.")
        };
        A.Place(modes, new ColorRect { Color = new("efe2c2") }, x, 232, w, 147);
        A.Place(modes, new ColorRect { Color = A.Gold }, x, 232, 4, 147);
        ModeText(modes, title, x + 20, 241, w - 40, 41, 25);
        ModeText(modes, goalText, x + 20, 283, w - 40, 88, 17);
        ModeText(modes, endurance ? "Как собрать оборону" : $"Оператор «{actor.Actor}»   /   машина «{actor.Vehicle}»", x, 396, w, 33, 18, true);
        ModeText(modes, action, x, 434, w, 92, 17).VerticalAlignment = VerticalAlignment.Top;
        A.Place(modes, new ColorRect { Color = A.Pale }, x, 536, w, 100);
        ModeText(modes, rule, x + 18, 543, w - 36, 86);
        ModeText(modes, endurance ? "На карте нажмите «Начать бой». Операторы сами поведут машины в круг."
            : "Нажмите «Начать бой» на карте. Программы могут действовать без ваших указаний.",
            x, 643, w, 49, 15, tint: A.Muted);
        if (endurance)
            A.Place(modes, A.ActionButton("Собрать отряд   →", () => ShowBudget(name, plan)), x, 698, w, 47).Name = "ChooseDefense";
        else ModeActions(name, plan, x, 698, w);
    }

    private void ModeActions(string name, Scenario? plan, int x, int y, int w, Action<Episode>? launched = null)
    {
        var edit = A.Place(modes, A.ActionButton("В подготовку", () =>
        {
            if (plan == null) return;
            Go(AtlasPage.Setup);
            LoadPlan(new(name, plan));
        }, A.Pale, A.Ink), x, y, 165, 47);
        edit.Name = "EditMission";
        edit.TooltipText = "Изменить этот сценарий. Прежний план можно вернуть кнопкой «Отменить правку».";
        var play = A.Place(modes, A.ActionButton("Открыть на паузе   →", () => ConfirmStart(() =>
        {
            if (plan == null) return;
            // A canceled or rebuilt roster no longer owns the launch callback.
            if (launched != null && (!IsInstanceValid(edit) || !edit.IsVisibleInTree())) return;
            Episode next;
            try
            {
                next = Episode.Load(Scenario.Write(supplied.ForScenario(plan)), Scenario.Write(plan), cutReturnUs);
            }
            catch (Exception error)
            {
                var dialog = new AcceptDialog { Title = "Не удалось открыть бой", DialogText = LocalFile.Explain(error) };
                AddChild(dialog);
                dialog.Confirmed += dialog.QueueFree;
                dialog.Canceled += dialog.QueueFree;
                dialog.PopupCentered();
                return;
            }
            trusted.Clear();
            quickDefense = plan.Contest?.Kind == BattleKind.Endurance ? next.Scenario : null;
            Started!.Invoke(next, []);
            launched?.Invoke(next);
        })), x + 176, y, w - 176, 47);
        play.Name = "LaunchMission";
        play.Disabled = edit.Disabled = plan == null;
    }
}
