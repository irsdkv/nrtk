namespace Nrtk;

public sealed record SupplyRoute(string Warehouse, string Recipient, bool External, int Slots,
    long PreparationUs, long TransportUs, long OpenUs = 0, long? CloseUs = null);
public sealed record ScheduledDelivery(long AtUs, string Author, StockOrder Order);
public enum TripStage { Preparing, Transit, Returning }
public sealed record Trip(StockRef Key, TripStage Stage, long DueUs);

public sealed partial record Scenario
{
    public SupplyRoute[] SupplyRoutes { get; init; } = [];
    public ScheduledDelivery[] Deliveries { get; init; } = [];

    // The editor and the warehouse use the same pinned equipment profiles.
    // Damage and free capacity are checked later, at physical handover.
    public IEnumerable<string> Recipients(StockItem item, Catalog catalog)
    {
        foreach (var route in SupplyRoutes)
        {
            string to = route.Recipient;
            if (route.Warehouse != item.Warehouse || item.Kind != StockKind.Equipment &&
                WorkOrders.Any(w => w.Item == item.Id && w.Vehicle != to)) continue;
            if (item.Kind is StockKind.Person or StockKind.Fuel or StockKind.Light)
            {
                if (Vehicles.FirstOrDefault(v => v.Vehicle == to) is not { } v) continue;
                if (catalog.Builds.FirstOrDefault(b => b.Id == v.BuildId && b.Version == v.Version) is not { } build)
                    continue;
                if (item.Kind == StockKind.Light && (build.Effect.Impact.Zone is not { Light: > 0 } ||
                    build.Assembly.Charges == 0 || build.Design.Owner(FunctionKind.Payload) == null)) continue;
                if (item.Kind == StockKind.Fuel && !build.Design.Parts.Any(p => p.Profile.Kind == PartKind.Generator &&
                    (p.Profile.Power ?? PowerProfile.Standard(PartKind.Generator, build.Assembly)).FuelMl >= 1)) continue;
            }
            yield return to;
        }
    }
}

public sealed partial class Episode
{
    private readonly Supply supply;
    public Trip[] Trips => supply.Capture().Trips;
}

internal sealed partial class Supply
{
    public static string? Check(Scenario scenario, StockOrder order, Catalog catalog)
    {
        var item = scenario.Stock.FirstOrDefault(i => i.Id == order.Item && i.Warehouse == order.Warehouse);
        if (item == null || !scenario.Recipients(item, catalog).Contains(order.Recipient))
            return "Нет маршрута для этого ресурса и получателя";
        return null;
    }

    public static void Validate(Scenario scenario, Catalog catalog)
    {
        var routes = new HashSet<(string, string)>();
        long limit = long.MaxValue - scenario.DurationUs;
        foreach (var r in scenario.SupplyRoutes)
        {
            if (r == null || !routes.Add((r.Warehouse, r.Recipient)) || r.Slots <= 0 ||
                r.PreparationUs <= 0 || r.PreparationUs > limit || r.TransportUs <= 0 || r.TransportUs > limit ||
                r.OpenUs < 0 || r.CloseUs <= r.OpenUs ||
                scenario.Boards.FirstOrDefault(b => b.Address == r.Warehouse) is not { } board ||
                r.Recipient != r.Warehouse &&
                !scenario.Actors.Any(a => a.Actor == r.Recipient && a.Side == board.Side) &&
                !scenario.Vehicles.Any(v => v.Vehicle == r.Recipient && scenario.SideOf(v.Vehicle) == board.Side))
                throw new InvalidDataException("Проверьте склад, получателя, уникальность, время и ёмкость маршрута.");
        }
        foreach (var d in scenario.Deliveries)
        {
            if (d?.Order is not { } order || string.IsNullOrWhiteSpace(order.Id) ||
                d.AtUs < 0 || order.Quantity <= 0 || Check(scenario, order, catalog) != null ||
                !scenario.Actors.Any(a => a.Actor == d.Author &&
                    scenario.Boards.Any(b => b.Address == order.Warehouse && b.Side == a.Side)))
                throw new InvalidDataException("Проверьте время, автора, ресурс и маршрут поставки по расписанию.");
        }
    }
}
