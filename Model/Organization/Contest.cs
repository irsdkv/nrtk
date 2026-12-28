using System.Text.Json.Serialization;

namespace Nrtk;

public enum BattleKind { Position }

public sealed record ContestRules(BattleKind Kind, int CaptureSeconds = 0)
{
    internal void Validate(Scenario scenario)
    {
        if (!Enum.IsDefined(Kind) || scenario.EndWhen == null)
            throw new InvalidDataException("Укажите вид боя и наступающую сторону.");
        if (CaptureSeconds <= 0 || CaptureSeconds * 1_000_000L > scenario.DurationUs)
            throw new InvalidDataException("Задайте положительное время захвата в пределах длительности боя.");
    }
}

public sealed partial record Scenario
{
    // EndWhen names the attacker. The defender wins if the attack fails by the deadline.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ContestRules? Contest { get; init; }

    internal Goal GoalArea(Goal goal) => Contest == null ? goal : DefendedGoal;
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
    private bool AttackSucceeded => HeldUs >= CaptureUs;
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
        bool capturing = Capturing();
        if (capturing == heldSinceUs.HasValue) return;
        heldSinceUs = capturing ? NowUs : null;
        journal.Add(NowUs, "position", Scenario.EndWhen!, capturing ? "Начался захват позиции" : "Захват позиции прерван");
    }

    private Outcome ContestResult(string side)
    {
        bool won = AttackSucceeded;
        return new(side, won == (side == Scenario.EndWhen), won
            ? $"Позиция захвачена за {Scenario.Contest!.CaptureSeconds} с непрерывного контроля"
            : "Позиция удержана до конца боя");
    }

    private void RestoreContest(long? since)
    {
        heldSinceUs = since;
        if (Scenario.Contest == null ? since.HasValue :
            since.HasValue != Capturing() || since < 0 || since > NowUs || HeldUs > CaptureUs ||
            AttackSucceeded && !Finished)
            throw new InvalidDataException("Проверьте время непрерывного захвата позиции.");
    }

    // Active ground paths are straight or circular. A unit may enter and leave
    // between two ordinary steps. Cut the common clock on the first changed µs.
    private long LimitContest(long elapsed)
    {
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
