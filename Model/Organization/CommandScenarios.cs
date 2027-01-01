using System.Text.Json.Serialization;

namespace Nrtk;

public sealed partial record Scenario
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool CommandModel { get; init; }
}

// Prepared matches retain their control programs. Only an explicit conversion
// removes those plans before the commanders organize their own side.
public static class CommandScenarios
{
    public const string LocalRule = "В круге участвует любая подвижная наземная платформа своей стороны с опорой на суше и исправной требуемой функцией. Воздушный привод не заменяет наземный. Название, отряд, оператор и поручение не влияют на допуск.";
    public const string LossRule = "Учитываются все введённые на поле подвижные наземные платформы, включая мобильное обеспечение и фактически прибывшее пополнение. Стационарные посты и воздушные аппараты не учитываются. Платформа потеряна только при разрушении корпуса; смена задачи или управляющего не выводит её из учёта. Учитываемую уцелевшую платформу обороны нельзя вывести с поля на склад.";

    public static string Rule(BattleKind kind) => kind switch
    {
        BattleKind.Elimination => LossRule,
        BattleKind.Endurance => LocalRule + " " + LossRule,
        _ => LocalRule
    };

    public static string WinCondition(GoalBrief goal, long durationUs)
    {
        var contest = goal.Contest ?? throw new ArgumentException("Нужны объявленные правила боя.", nameof(goal));
        string PointText(Point point) => FormattableString.Invariant($"({point.X:0.###}, {point.Y:0.###}) м");
        string circle = FormattableString.Invariant($"круг с центром {PointText(goal.Center)} и радиусом {goal.RadiusM:0.###} м");
        string deadline = FormattableString.Invariant($"{durationUs / 1_000_000m:0.###} с от старта");
        string capture = FormattableString.Invariant($"в круге с центром {PointText(goal.Center)} и радиусом {goal.RadiusM:0.###} м непрерывно {contest.CaptureSeconds} с есть подходящая платформа атаки и нет подходящей платформы обороны");
        string condition = contest.Kind switch
        {
            BattleKind.Position when contest.Attacking => $"Ваша сторона — атака. Победа при захвате: {capture}. Задачу нужно выполнить к завершению боя ({deadline}).",
            BattleKind.Position => $"Ваша сторона — оборона. Победа по истечении {deadline}, если атака не выполнила захват: {capture}.",
            BattleKind.Elimination when contest.Attacking => $"Ваша сторона — атака. Для победы уничтожьте все учитываемые платформы обороны к завершению боя ({deadline}).",
            BattleKind.Elimination => $"Ваша сторона — оборона. Для победы сохраните хотя бы одну учитываемую платформу до истечения {deadline}.",
            BattleKind.Endurance when contest.Attacking => $"Ваша сторона — атака. Для победы выполните хотя бы одно условие: захват ({capture}) или уничтожение всех учитываемых платформ обороны. Лимит боя — {deadline}.",
            BattleKind.Endurance => $"Ваша сторона — оборона. Победа по истечении {deadline}, если сохранена хотя бы одна учитываемая платформа и атака не выполнила захват: {capture}.",
            BattleKind.Flag when contest.Attacking => $"Ваша сторона — атака. Для победы подберите флаг и доставьте его на базу атаки к завершению боя ({deadline}).",
            BattleKind.Flag => $"Ваша сторона — оборона. Победа по истечении {deadline}, если атака не доставила флаг на свою базу.",
            _ => throw new ArgumentOutOfRangeException(nameof(goal))
        };
        if (contest.Kind != BattleKind.Flag) return condition;
        string home = contest.Home is { } point
            ? FormattableString.Invariant($"центр {PointText(point)}, радиус {contest.HomeRadiusM:0.###} м")
            : "публичная зона доставки, указанная в вводных";
        return condition + $" Исходная точка флага — {circle}; база атаки — {home}. " +
            FormattableString.Invariant($"Подбор происходит у лежащего флага подходящей платформой атаки, если в круге подбора радиусом {goal.RadiusM:0.###} м нет подходящей платформы обороны. ") +
            "При потере пригодности носителя флаг падает в его точке, если там есть допустимая наземная опора; иначе возвращается на исходную точку. " +
            "Подходящая платформа атаки может подобрать упавший флаг. Касание подходящей платформой обороны возвращает его на исходную точку; возврат проверяется раньше подбора. " +
            "Доставка засчитывается при входе носителя в круг базы атаки.";
    }

    internal static bool MobileGround(Build build) => build.Flight == null &&
        build.Design.Providers(FunctionKind.Drive).Any(p => build.Design.Installed(p.Id));

    public static Scenario Prepare(Scenario plan, Catalog catalog)
    {
        if (plan.Contest is not { } contest)
            throw new InvalidDataException("Для управления командирами нужен бой с объявленными правилами цели.");
        var builds = plan.Vehicles.ToDictionary(v => v.Vehicle, v => catalog.Get(v.BuildId, v.Version));
        string rules = Rule(contest.Kind);
        var managed = plan.PermissionAdmins.Select(a => a.Key)
            .Where(k => k.Kind is PermissionKind.Telemetry or PermissionKind.Live)
            .Select(k => (k.Actor, k.Scope)).ToHashSet();
        return plan with
        {
            CommandModel = true,
            Actors = [.. plan.Actors.Select(a => a with
            {
                TypedOrdersOnly = true,
                Feeds = [.. a.Feeds.Where(f => !f.LeadOverviewOnly || f.Live || managed.Contains((a.Actor, f.Source)))],
                Role = a.Role is ActorRole.Commander or ActorRole.Leader
                    ? a.Local ? ActorRole.Onboard : ActorRole.Operator : a.Role,
                Destination = a.Vehicle.Length == 0 ? default : plan.Vehicles.Single(v => v.Vehicle == a.Vehicle).Start.Position,
                Superior = null,
                Division = a.Vehicle.Length == 0 ? "" : "Доступные операторы",
                Charter = "", InitialTasks = [], Directive = null, Briefing = null,
                InitialInfo = "Без явного поручения оператор не начинает движение, полёт, применение нагрузки и сценарный маршрут. Условия локального зачёта действуют и без приказа. " + rules
            })],
            Goals = [.. plan.Goals.Select(g => g with
            {
                Vehicles = [.. plan.Vehicles.Where(v => plan.SideOf(v.Vehicle) == g.Side &&
                    MobileGround(builds[v.Vehicle]) &&
                    builds[v.Vehicle].Design.Providers(g.Function).Any(p => builds[v.Vehicle].Design.Installed(p.Id)))
                    .Select(v => v.Vehicle)]
            })],
            // Stock remains finite and retains its real preparation and route.
            // A commander must request it instead of inheriting scheduled issues.
            Deliveries = []
        };
    }
}

public sealed partial class Episode
{
    private readonly HashSet<string> commandIntroductions = new(StringComparer.Ordinal);

    private sealed partial record SavedBattle
    {
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string[]? CommandIntroductions { get; init; }
    }

    private void InitializeCommandContest()
    {
        if (!Scenario.CommandModel) return;
        foreach (var u in roster.Where(u => u.Present)) RecordCommandIntroduction(u.Vehicle);
    }

    private void RecordCommandIntroduction(string vehicle)
    {
        if (Scenario.CommandModel && CommandScenarios.MobileGround(Unit(vehicle).Build))
            commandIntroductions.Add(vehicle);
    }

    private void RestoreCommandContest(string[]? introduced)
    {
        if (!Scenario.CommandModel)
        {
            if (introduced != null) throw new InvalidDataException("Учёт ввода относится только к управлению командирами.");
            return;
        }
        var required = roster.Where(u => u.Present || !Scenario.Stock.Any(s =>
            s.Kind == StockKind.Equipment && s.Id == u.Vehicle))
            .Where(u => CommandScenarios.MobileGround(u.Build)).Select(u => u.Vehicle).ToHashSet();
        if (introduced == null || introduced.Distinct().Count() != introduced.Length ||
            introduced.Any(id => !machines.TryGetValue(id, out var u) || !CommandScenarios.MobileGround(u.Build)) ||
            !required.IsSubsetOf(introduced))
            throw new InvalidDataException("Проверьте состав наземных платформ, введённых в бой.");
        commandIntroductions.Clear();
        commandIntroductions.UnionWith(introduced);
    }

    private IEnumerable<string> ContestVehicles(GoalBrief goal) => Scenario.CommandModel
        ? roster.Where(u => u.Side == goal.Side && CommandScenarios.MobileGround(u.Build) &&
            u.Build.Design.Providers(goal.Function).Any(p => u.Build.Design.Installed(p.Id)))
            .Select(u => u.Vehicle)
        : goal.Vehicles;

    private IEnumerable<string> ProtectedVehicles => Scenario.CommandModel
        ? commandIntroductions.Where(id => Unit(id).Side == Scenario.DefendedGoal.Side)
        : sideGoals[Scenario.DefendedGoal.Side].Vehicles;

    private bool ProtectedFromWithdrawal(BattleUnit u) => Scenario.CommandModel &&
        Scenario.Contest?.EliminateDefenders == true && u.Side == Scenario.DefendedGoal.Side &&
        commandIntroductions.Contains(u.Vehicle) && !u.Payload.Destroyed(u.Design.Root.Id);
}
