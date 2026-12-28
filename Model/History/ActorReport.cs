namespace Nrtk;

public sealed record ActorReport(string Actor, Outcome Outcome, GoalBrief? Objective,
    GoalEvidence[] Evidence, GoalEvidence[] Changes);

public sealed record GoalEvidence(string Vehicle, long? SampleUs, long? ReceivedUs, bool? InArea,
    bool? Available, int? Charges, string? Problem, string Detail)
{
    // A retained pose can be older than this sample. Only locate the machine
    // when the current uncertainty disc falls entirely on one side of the rim.
    private static bool? Position(GoalBrief goal, Telemetry sample)
    {
        if (!sample.NavigationAvailable) return null;
        double distance = sample.Pose.Position.DistanceTo(goal.Center);
        if (distance + sample.ErrorM <= goal.RadiusM) return true;
        return distance - sample.ErrorM > goal.RadiusM ? false : null;
    }

    private static bool? AvailableAt(FunctionKind function, Telemetry sample) => function switch
    {
        FunctionKind.Drive => sample.Drive,
        FunctionKind.Camera => sample.Camera,
        FunctionKind.Payload => sample.Payload,
        _ => null
    };

    // A problem of one device cannot explain a whole function if another
    // provider reported something different.
    private static string? ProblemAt(FunctionKind function, Telemetry sample)
    {
        if (function == FunctionKind.Payload && !sample.HasPayload) return "Нагрузка не установлена";
        if (AvailableAt(function, sample) != false) return null;
        string? problem = null;
        foreach (var device in sample.Devices)
        {
            if (device.Function != function) continue;
            if (device.Problem == null || problem != null && problem != device.Problem) return null;
            problem = device.Problem;
        }
        return problem;
    }

    internal static GoalEvidence? Change(GoalBrief? goal, Telemetry? before, Telemetry sample, long receivedUs)
    {
        if (goal == null || !goal.Vehicles.Contains(sample.Vehicle)) return null;
        var f = goal.Function;
        if (before != null && Position(goal, before) == Position(goal, sample) &&
            AvailableAt(f, before) == AvailableAt(f, sample) && ProblemAt(f, before) == ProblemAt(f, sample) &&
            (f != FunctionKind.Payload || before.Charges == sample.Charges)) return null;
        return Read(goal, sample.Vehicle, sample, receivedUs);
    }

    internal static GoalEvidence Read(GoalBrief goal, string vehicle, Telemetry? sample, long? receivedUs)
    {
        if (sample == null) return new(vehicle, null, null, null, null, null, null, "Телеметрия не получена");
        bool? inside = Position(goal, sample);
        bool? available = AvailableAt(goal.Function, sample);
        string? problem = ProblemAt(goal.Function, sample);
        int? charges = goal.Function == FunctionKind.Payload && sample.HasPayload ? sample.Charges : null;
        string position = inside switch { true => "В зоне", false => "Вне зоны", _ => "Положение относительно зоны неизвестно" };
        string state = problem ?? (available switch
        {
            true => "Функция доступна", false => "Функция недоступна", _ => "Нет данных о готовности функции"
        });
        return new(vehicle, sample.SampleUs, receivedUs, inside, available, charges, problem,
            $"{position} · {state}" + (charges == null ? "" : $" · зарядов {charges}"));
    }
}

public sealed partial class Episode
{
    public ActorReport ActorResult(string actor)
    {
        if (!Finished || !actors.TryGetValue(actor, out var profile) || Opponent(profile))
            throw new InvalidOperationException("Итоги актора недоступны.");
        // Sampling precedes decision admission even at the terminal instant.
        // Never promote a dated report to the actual final cause.
        var verdict = PublicVerdict(profile.Side);
        if (ObjectiveAt(actor) is not { } goal) return new(actor, verdict, null, [], []);
        if (goal.Contest?.Kind is BattleKind.Elimination or BattleKind.Flag) return new(actor, verdict, goal, [], []);
        var known = KnowledgeOf(actor);
        var rows = goal.Vehicles.Select(vehicle =>
        {
            var (sample, receivedUs) = known.Latest(vehicle);
            return GoalEvidence.Read(goal, vehicle, sample, receivedUs);
        });
        return new(actor, verdict, goal, [.. rows], [.. journal.Index.Changes.GetValueOrDefault(actor) ?? []]);
    }
}
