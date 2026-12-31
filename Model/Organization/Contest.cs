using System.Text.Json.Serialization;

namespace Nrtk;

public enum BattleKind { Position, Elimination, Endurance, Flag }
public enum CaptureStage { Started, Reset, Completed }
public sealed record CaptureNotice(long TimeUs, CaptureStage Stage);

public sealed record ContestRules(BattleKind Kind, int CaptureSeconds = 0)
{
    internal bool TimedCapture => Kind is BattleKind.Position or BattleKind.Endurance;
    internal bool EliminateDefenders => Kind is BattleKind.Elimination or BattleKind.Endurance;

    internal void Validate(Scenario scenario)
    {
        if (!Enum.IsDefined(Kind) || scenario.EndWhen == null)
            throw new InvalidDataException("Укажите вид боя и наступающую сторону.");
        if (TimedCapture && (CaptureSeconds <= 0 || CaptureSeconds * 1_000_000L > scenario.DurationUs))
            throw new InvalidDataException("Задайте положительное время захвата в пределах длительности боя.");
        if (!TimedCapture && CaptureSeconds != 0)
            throw new InvalidDataException("В этом виде боя нет отсчёта времени захвата.");
        if (Kind == BattleKind.Endurance && scenario.Budget?.Side != scenario.DefendedGoal.Side)
            throw new InvalidDataException("Для боя на истощение задайте бюджет обороняющейся стороны.");
        if (Kind == BattleKind.Flag && scenario.Goals[0].Center.DistanceTo(scenario.Goals[1].Center) <=
            scenario.Goals[0].RadiusM + scenario.Goals[1].RadiusM)
            throw new InvalidDataException("Задайте непересекающиеся зоны флага и доставки.");
        if (EliminateDefenders && !scenario.CommandModel)
        {
            // Only warehouse equipment may leave the field. Neither reserve
            // storage nor recall may count as survival or destruction.
            var targets = GoalBrief.Declare(scenario, scenario.DefendedGoal).Vehicles;
            if (scenario.Stock.Any(s => s?.Kind == StockKind.Equipment && targets.Contains(s.Id)))
                throw new InvalidDataException("Все защищаемые машины должны начинать бой на карте, вне склада.");
        }
    }
}

public sealed partial record Scenario
{
    // EndWhen names the attacker. The defender wins if the attack fails by the deadline.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ContestRules? Contest { get; init; }

    // A plan retains both circles when switching modes. Only active ones
    // constrain the selected map or appear in the scenario overview.
    public bool UsesGoalArea(Goal goal) => UsesGoalArea(Contest?.Kind, goal.Side == EndWhen);

    public static bool UsesGoalArea(BattleKind? kind, bool attacking) => kind switch
    {
        BattleKind.Elimination => false,
        BattleKind.Position or BattleKind.Endurance => !attacking,
        _ => true
    };

    // Both sides approach the same site. Flag delivery uses the other circle as home.
    internal Goal? GoalArea(Goal goal) => Contest?.Kind switch
    {
        null => goal,
        BattleKind.Elimination => null,
        _ => DefendedGoal
    };

    internal Goal DefendedGoal => Goals[0].Side == EndWhen ? Goals[1] : Goals[0];
}

// The referee announces progress without publishing the participants or their positions.
public sealed record ContestProgress(long HeldUs, FlagState? Flag = null, Point? DroppedAt = null);
public sealed record ContestBrief(BattleKind Kind, bool Attacking, int CaptureSeconds, ContestProgress Progress,
    Point? Home = null, double HomeRadiusM = 0, bool Carrying = false,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? ParticipationRule = null);

public sealed partial class Episode
{
    private long? heldSinceUs;
    private long HeldUs => heldSinceUs is long since ? NowUs - since : 0;
    private long CaptureUs => Scenario.Contest!.CaptureSeconds * Second;
    private bool PositionTaken => heldSinceUs != null && HeldUs >= CaptureUs;
    private bool AttackSucceeded
    {
        get
        {
            if (PositionTaken || FlagStatus == FlagState.Delivered) return true;
            if (Scenario.Contest?.EliminateDefenders != true) return false;
            foreach (string id in ProtectedVehicles)
            {
                var u = Unit(id);
                if (!u.Payload.Destroyed(u.Design.Root.Id)) return false;
            }
            return true;
        }
    }

    public ContestProgress? Contest => Scenario.Contest == null ? null : new(HeldUs, FlagStatus, flag?.DroppedAt);

    // Public clock changes only. Neither the research journal order nor the
    // machines that started or stopped the clock are visible in this timeline.
    public CaptureNotice[] CaptureHistory(string? actor)
    {
        if (Scenario.Contest?.TimedCapture != true) return [];
        if (actor == null && PlayerSide != null) return [];
        if (actor != null && (objectives.GetValueOrDefault(actor) == null || Opponent(Actor(actor)))) return [];
        var past = journal.Index.InterruptedCaptures ?? [];
        if (heldSinceUs is not long since) return [.. past];
        var start = new CaptureNotice(since, CaptureStage.Started);
        return Finished && PositionTaken
            ? [.. past.TakeLast(JournalIndex.RecentLimit - 2), start, new(NowUs, CaptureStage.Completed)]
            : [.. past.TakeLast(JournalIndex.RecentLimit - 1), start];
    }

    private GoalBrief BriefAt(GoalBrief goal, ActorProfile? actor = null)
    {
        if (Scenario.Contest is not { } rules) return goal;
        bool carrying = FlagStatus == FlagState.Carried && actor is { Role: ActorRole.Operator or ActorRole.Onboard } &&
            KnowledgeOf(actor.Actor).Latest(actor.Vehicle).Sample is { CarryingFlag: true } sample &&
            NowUs - sample.SampleUs < actor.MaxAgeUs;
        var home = flag == null ? null : Home;
        return goal with { Contest = new(rules.Kind, goal.EndsOnSuccess, rules.CaptureSeconds,
            Contest!, home?.Center, home?.RadiusM ?? 0, carrying,
            Scenario.CommandModel ? CommandScenarios.Rule(rules.Kind) : null) };
    }

    private GoalBrief? ObjectiveAt(string actor) => objectives[actor] is { } goal ? BriefAt(goal, Actor(actor)) : null;

    private bool Grounded(BattleUnit u) => u.Present && !u.Launch.Occupied && !u.Contact.Falling &&
        u.Flight is not ({ Airborne: true } or { Rolling: true }) && Contacts.OnGround(u, Terrain) &&
        Terrain.HasSupport(u.Pose.Position) && Terrain.SurfaceAt(u.Pose.Position) != SurfaceKind.Water;

    private bool Eligible(BattleUnit u, GoalBrief goal) =>
        Grounded(u) && u.Unavailable(goal.Function, u.Allocate()) == null;

    // Assess already checks the declared circle and function. Timed capture also requires ground contact.
    public CandidateResult[] ResearchPosition()
    {
        if (PlayerSide != null || !Finished || Scenario.Contest?.TimedCapture != true) return [];
        return [.. Scenario.Goals.SelectMany(Candidates).Select(c => c.InArea && !Grounded(Unit(c.Vehicle))
            ? c with { Problem = "Не выполнено условие опоры на суше" } : c)];
    }

    // Command mode uses stable placement order, independent of display names.
    // The control mode retains its authored candidate order.
    private string? Touching(GoalBrief goal, Point point)
    {
        foreach (string id in ContestVehicles(goal))
        {
            var u = Unit(id);
            if (u.Pose.Position.DistanceTo(point) <= goal.RadiusM && Eligible(u, goal)) return id;
        }
        return null;
    }

    private bool Occupied(GoalBrief goal) => Touching(goal, goal.Center) != null;
    private bool AttackPresent => Occupied(sideGoals[Scenario.EndWhen!]);
    private bool DefensePresent => Occupied(sideGoals[Scenario.DefendedGoal.Side]);

    private void UpdateContest()
    {
        if (flag != null) UpdateFlag();
        if (!Scenario.Contest!.TimedCapture) return;
        bool attack = AttackPresent;
        if (!attack && heldSinceUs == null) return;
        bool defense = DefensePresent;
        bool capturing = attack && !defense;
        if (capturing == heldSinceUs.HasValue) return;
        string detail = "Начался захват позиции";
        if (heldSinceUs is long since)
        {
            journal.Index.RecordReset(since, NowUs);
            // Only the research journal records which capture conditions failed.
            detail = "Захват позиции прерван. В круге " + ((attack, defense) switch
            {
                (false, true) => "нет подходящих машин атаки и есть подходящая машина обороны",
                (false, false) => "нет подходящих машин атаки",
                _ => "есть подходящая машина обороны"
            });
        }
        heldSinceUs = capturing ? NowUs : null;
        journal.Add(NowUs, "position", Scenario.EndWhen!, detail);
    }

    private Outcome ContestResult(string side)
    {
        bool won = AttackSucceeded;
        string reason = Scenario.Contest!.Kind switch
        {
            BattleKind.Flag => won ? "Флаг доставлен на базу наступающей стороны" : "До конца боя флаг не доставлен",
            _ when PositionTaken => $"Позиция захвачена за {Scenario.Contest.CaptureSeconds} с непрерывного контроля",
            _ when won => "Все защищаемые платформы уничтожены",
            BattleKind.Elimination => "К концу боя уцелела хотя бы одна защищаемая платформа",
            BattleKind.Endurance => "Позиция удержана до конца боя, уцелела хотя бы одна защищаемая платформа",
            _ => "Позиция удержана до конца боя"
        };
        return new(side, won == (side == Scenario.EndWhen), reason);
    }

    private void RestoreContest(long? since)
    {
        heldSinceUs = since;
        bool capturing = Scenario.Contest?.TimedCapture == true && AttackPresent && !DefensePresent;
        if (since.HasValue != capturing || since < 0 || since > NowUs || capturing && HeldUs > CaptureUs)
            throw new InvalidDataException("Проверьте время непрерывного захвата позиции.");
        if (!Finished && AttackSucceeded)
            throw new InvalidDataException("Бой с выполненной целью наступления уже должен быть завершён.");
    }

    // Active ground paths are straight or circular. A unit may enter and leave
    // between two ordinary steps. Cut the common clock on the first changed µs.
    private long LimitContest(long elapsed)
    {
        if (Scenario.Contest!.Kind == BattleKind.Elimination) return elapsed;
        if (flag?.Carrier is { } carrier)
            return Math.Min(elapsed, ZoneChange(Unit(carrier).Path, Home.Center, Home.RadiusM));
        foreach (var goal in sideGoals.Values)
        foreach (string id in ContestVehicles(goal))
        {
            var u = Unit(id);
            if (!Grounded(u)) continue;
            elapsed = Math.Min(elapsed, ZoneChange(u.Path, flag?.DroppedAt ?? goal.Center, goal.RadiusM));
        }
        return elapsed;
    }

    internal static long ZoneChange(Trajectory path, Point center, double radius)
    {
        long us = path.IntervalUs;
        var start = new Point(path.Start.X, path.Start.Y);
        var delta = new Point(path.End.X - start.X, path.End.Y - start.Y);
        if (delta == default && path.GroundArc == null) return us;
        var track = path.GroundArc is { } arc
            ? new Path2(start, default, arc.Pivot, path.End.Yaw - path.Start.Yaw)
            : new Path2(start, delta, default, 0);
        bool inside = start.DistanceTo(center) <= radius;
        bool Changed(long t) => (track.At((double)t / us).DistanceTo(center) <= radius) != inside;
        if (Changed(1)) return 1; // Leaving from exactly the rim.
        List<double> crossings = [];
        track.Crossings(crossings, center, radius);
        long first = us;
        foreach (double fraction in crossings)
        {
            long t = (long)Math.Round(fraction * us);
            if (t > 0 && Changed(t)) first = Math.Min(first, t);
            else if (t < first && Changed(t + 1)) first = t + 1;
        }
        return first;
    }
}
