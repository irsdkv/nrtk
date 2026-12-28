using System.Text.Json.Serialization;

namespace Nrtk;

public enum BattleKind { Position, Elimination, Endurance }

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
        if (EliminateDefenders)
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

    internal Goal GoalArea(Goal goal) => Contest == null || Contest.Kind == BattleKind.Elimination ? goal : DefendedGoal;
    internal Goal DefendedGoal => Goals[0].Side == EndWhen ? Goals[1] : Goals[0];
}

// The referee announces progress without publishing the participants or their positions.
public sealed record ContestProgress(long HeldUs);
public sealed record ContestBrief(BattleKind Kind, bool Attacking, int CaptureSeconds, ContestProgress Progress);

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
            if (PositionTaken) return true;
            if (Scenario.Contest?.EliminateDefenders != true) return false;
            foreach (string id in sideGoals[Scenario.DefendedGoal.Side].Vehicles)
            {
                var u = Unit(id);
                if (!u.Payload.Destroyed(u.Design.Root.Id)) return false;
            }
            return true;
        }
    }

    public ContestProgress? Contest => Scenario.Contest == null ? null : new(HeldUs);

    private GoalBrief BriefAt(GoalBrief goal)
    {
        if (Scenario.Contest is not { } rules) return goal;
        return goal with { Contest = new(rules.Kind, goal.EndsOnSuccess, rules.CaptureSeconds, Contest!) };
    }

    private GoalBrief? ObjectiveAt(string actor) => objectives[actor] is { } goal ? BriefAt(goal) : null;

    private bool Grounded(BattleUnit u) => u.Present && !u.Launch.Occupied && !u.Contact.Falling &&
        u.Flight is not ({ Airborne: true } or { Rolling: true }) && Contacts.OnGround(u, Terrain) &&
        Terrain.HasSupport(u.Pose.Position) && Terrain.SurfaceAt(u.Pose.Position) != SurfaceKind.Water;

    private bool Occupied(GoalBrief goal)
    {
        foreach (string id in goal.Vehicles)
        {
            var u = Unit(id);
            if (u.Pose.Position.DistanceTo(goal.Center) <= goal.RadiusM && Grounded(u) &&
                u.Unavailable(goal.Function, u.Allocate()) == null) return true;
        }
        return false;
    }

    private bool Capturing() =>
        Occupied(sideGoals[Scenario.EndWhen!]) && !Occupied(sideGoals[Scenario.DefendedGoal.Side]);

    private void UpdateContest()
    {
        if (!Scenario.Contest!.TimedCapture) return;
        bool capturing = Capturing();
        if (capturing == heldSinceUs.HasValue) return;
        heldSinceUs = capturing ? NowUs : null;
        journal.Add(NowUs, "position", Scenario.EndWhen!, capturing ? "Начался захват позиции" : "Захват позиции прерван");
    }

    private Outcome ContestResult(string side)
    {
        bool won = AttackSucceeded;
        string reason = Scenario.Contest!.Kind switch
        {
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
        bool capturing = Scenario.Contest?.TimedCapture == true && Capturing();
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
        foreach (var goal in sideGoals.Values)
        foreach (string id in goal.Vehicles)
        {
            var u = Unit(id);
            if (!Grounded(u)) continue;
            elapsed = Math.Min(elapsed, ZoneChange(u.Path, goal.Center, goal.RadiusM));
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
