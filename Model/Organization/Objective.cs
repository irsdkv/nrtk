using System.Collections.Immutable;

namespace Nrtk;

// MapId identifies a version of the prepared geography. The time of day is
// derived from the frozen decision time, without disclosing weather changes.
public sealed record MapBrief(string MapId, int StartSecond, long DurationUs)
{
    public int SecondOfDay(long nowUs) => (int)((StartSecond + nowUs / 1_000_000) % 86_400);
}

public sealed record GoalBrief(string Side, Point Center, double RadiusM, FunctionKind Function,
    ImmutableArray<string> Vehicles, bool EndsOnSuccess)
{
    public bool Equals(GoalBrief? other) => ReferenceEquals(this, other) ||
        other != null && Side == other.Side && Center == other.Center && RadiusM == other.RadiusM &&
        Function == other.Function && EndsOnSuccess == other.EndsOnSuccess && Vehicles.SequenceEqual(other.Vehicles);

    public override int GetHashCode() => HashCode.Combine(Side, Center, RadiusM, Function, EndsOnSuccess);

    internal static GoalBrief Declare(Scenario scenario, Goal goal) =>
        new(goal.Side, goal.Center, goal.RadiusM, goal.Function,
            goal.Vehicles != null ? [.. goal.Vehicles] :
                [scenario.Vehicles.Single(v => scenario.SideOf(v.Vehicle) == goal.Side).Vehicle],
            scenario.EndWhen == goal.Side);

    internal GoalBrief? For(ActorProfile actor) => actor.Role switch
    {
        ActorRole.Commander => this,
        ActorRole.Operator or ActorRole.Onboard when Vehicles.Contains(actor.Vehicle) =>
            this with { Vehicles = [actor.Vehicle] },
        _ => null
    };
}

public sealed partial record ActorView
{
    public MapBrief? Map { get; init; }
    public GoalBrief? Objective { get; init; }
}
