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
}

public sealed partial class Episode
{
    private readonly Supply supply;
    public Trip[] Trips => supply.Capture().Trips;
}

internal sealed partial class Supply
{
    public static IEnumerable<string> Recipients(Scenario scenario, StockItem item) =>
        scenario.SupplyRoutes.Where(r => r.Warehouse == item.Warehouse &&
            (item.Kind == StockKind.Equipment ||
             !scenario.WorkOrders.Any(w => w.Item == item.Id && w.Vehicle != r.Recipient)) &&
            (item.Kind != StockKind.Person || scenario.Vehicles.Any(v => v.Vehicle == r.Recipient)))
            .Select(r => r.Recipient);

    public static string? Check(Scenario scenario, StockOrder order)
    {
        var item = scenario.Stock.FirstOrDefault(i => i.Id == order.Item && i.Warehouse == order.Warehouse);
        if (item == null || !Recipients(scenario, item).Contains(order.Recipient))
            return "Нет маршрута для этого ресурса и получателя";
        return null;
    }

    public static void Validate(Scenario scenario)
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
                d.AtUs < 0 || order.Quantity <= 0 || Check(scenario, order) != null ||
                !scenario.Actors.Any(a => a.Actor == d.Author &&
                    scenario.Boards.Any(b => b.Address == order.Warehouse && b.Side == a.Side)))
                throw new InvalidDataException("Проверьте время, автора, ресурс и маршрут поставки по расписанию.");
        }
    }
}
