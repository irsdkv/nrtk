namespace Nrtk;

internal sealed record MatchRoster(int Deployed, int Reserve, string[] Scoring)
{
    internal static bool Stored(Scenario plan, Placement vehicle) =>
        plan.Stock.Any(item => item.Kind == StockKind.Equipment && item.Id == vehicle.Vehicle);

    internal static MatchRoster Read(Scenario plan, string side)
    {
        var vehicles = plan.Vehicles.Where(v => v.Side == side).ToArray();
        int reserve = vehicles.Count(v => Stored(plan, v));
        var goal = plan.Goals.Single(g => g.Side == side);
        return new(vehicles.Length - reserve, reserve,
            goal.Vehicles ?? [.. vehicles.Select(v => v.Vehicle)]);
    }
}
