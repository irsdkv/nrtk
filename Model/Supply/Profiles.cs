using System.Text.Json.Serialization;

namespace Nrtk;

public sealed record SupplyCarrier(string Vehicle, double ReachM);
public sealed record SupplyRoute(string Warehouse, string Recipient, bool External, int Slots,
    long PreparationUs, long TransportUs, long OpenUs = 0, long? CloseUs = null, SupplyCarrier? Carrier = null)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool WarehouseRepairOnly { get; init; }
}
public sealed record ScheduledDelivery(long AtUs, string Author, StockOrder Order);
public enum TripStage { Preparing, Transit, Returning }
public sealed record Trip(StockRef Key, TripStage Stage, long? DueUs);

public sealed partial record Scenario
{
    public SupplyRoute[] SupplyRoutes { get; init; } = [];
    public ScheduledDelivery[] Deliveries { get; init; } = [];

    public Point? WarehousePoint(string address)
    {
        var terminal = Terminals.FirstOrDefault(t => t?.Addresses?.Contains(address) == true);
        return terminal?.Station is { Position: var p } ? new(p.X, p.Y) : null;
    }

    // Equipment has an ordered intake plan. A kit or spare pays for one selected job.
    internal WorkOrder[] Alternatives(StockItem item, string recipient) => item.Kind == StockKind.Equipment
        ? [] : [.. WorkOrders.Where(w => w.Item == item.Id && w.Vehicle == recipient)];

    public IEnumerable<StockDestination> WorkDestinations(StockItem item, string recipient, Catalog catalog,
        bool showSingle = false)
    {
        var options = Alternatives(item, recipient);
        if (options is [{ Kind: WorkKind.RepairStock }, ..])
        {
            foreach (var w in options)
                yield return new(item.Id, recipient, w.Id, $"{WorkOrder.Label(w.Kind)} · {w.Part}") { RepairSlot = w.Part };
            yield break;
        }
        if (options.Length == 0 || options.Length == 1 && !showSingle)
        {
            yield return new(item.Id, recipient) { Replacement = options is [{ Kind: WorkKind.Replace }] };
            yield break;
        }
        var placement = Vehicles.Single(v => v.Vehicle == recipient);
        var build = catalog.Builds.FirstOrDefault(b => b.Id == placement.BuildId && b.Version == placement.Version);
        foreach (var w in options)
        {
            var name = build?.Design.Parts.FirstOrDefault(p => p.Id == w.Part)?.Profile.Name;
            yield return new(item.Id, recipient, w.Id, WorkOrder.Label(w.Kind) + (name == null ? "" : $" · {name}"))
                { Replacement = w.Kind == WorkKind.Replace };
        }
    }

    // The editor and the warehouse use the same pinned equipment profiles.
    // Damage and free capacity are checked later, at physical handover.
    public IEnumerable<string> Recipients(StockItem item, Catalog catalog)
    {
        bool service = item.Kind != StockKind.Equipment && WorkOrders.Any(w => w.Item == item.Id && w.Kind != WorkKind.RepairStock);
        foreach (var route in SupplyRoutes)
        {
            string to = route.Recipient;
            if (route.Warehouse != item.Warehouse || service && Alternatives(item, to).Length == 0) continue;
            if (route.WarehouseRepairOnly && !WorkOrders.Any(w =>
                w.Kind == WorkKind.RepairStock && w.Vehicle == to && w.Item == item.Id)) continue;
            if (route.Carrier != null && catalog.CargoKg(item) <= 0) continue;
            if (OperatorPost(item))
            {
                if (to == item.Id) yield return to;
                continue;
            }
            if (item.Kind is StockKind.Person or StockKind.Fuel or StockKind.Light)
            {
                if (Vehicles.FirstOrDefault(v => v.Vehicle == to) is not { } v) continue;
                if (catalog.Builds.FirstOrDefault(b => b.Id == v.BuildId && b.Version == v.Version) is not { } build)
                    continue;
                if (item.Kind == StockKind.Light && !build.PayloadOptions().Any(p =>
                    p.Effect.Delivery.Mode != DeliveryMode.Drop && p.Effect.Impact.Zone is { Light: > 0 } && p.Charges > 0)) continue;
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

    public ScheduledDelivery? ResearchNextDelivery() =>
        PlayerSide == null && !Finished ? supply.NextScheduled : null;
}

internal sealed partial class Supply
{
    internal ScheduledDelivery? NextScheduled =>
        cursor < schedule.Length && schedule[cursor].AtUs <= scenario.DurationUs ? schedule[cursor] : null;

    public static string? Check(Scenario scenario, StockOrder order, Catalog catalog)
    {
        var item = scenario.Stock.FirstOrDefault(i => i.Id == order.Item && i.Warehouse == order.Warehouse);
        if (item == null || !scenario.Recipients(item, catalog).Contains(order.Recipient))
            return "Нет маршрута для этого ресурса и получателя";
        var options = scenario.Alternatives(item, order.Recipient);
        if (options is [{ Kind: WorkKind.RepairStock }, ..])
        {
            if (order.Quantity != 1 || order.WorkId == null) return "Выберите ремонт на складе и одну единицу материала";
        }
        else if (order.RepairSerial != null) return "Экземпляр для ремонта указывают только при ремонте на складе";
        if (order.WorkId == null && options.Length > 1) return "Выберите работу для этой поставки";
        if (order.WorkId != null && !options.Any(w => w.Id == order.WorkId))
            return "Этот запас не подходит для выбранной работы или машины";
        return null;
    }

    public static void Validate(Scenario scenario, Catalog catalog)
    {
        foreach (var item in scenario.Stock)
            if (item.UnitKg < 0 || !double.IsFinite(item.UnitKg * item.Quantity) ||
                item.UnitKg != 0 && item.Kind is not (StockKind.Fuel or StockKind.Consumable or StockKind.Light))
                throw new InvalidDataException($"Проверьте массу единицы запаса «{item.Id}».");
        var routes = new HashSet<(string, string)>();
        long limit = long.MaxValue - scenario.DurationUs;
        foreach (var r in scenario.SupplyRoutes)
        {
            if (r == null || !routes.Add((r.Warehouse, r.Recipient)) || r.Slots <= 0 ||
                r.PreparationUs <= 0 || r.PreparationUs > limit ||
                r.TransportUs < 0 || r.TransportUs == 0 && r.Carrier == null || r.TransportUs > limit ||
                r.OpenUs < 0 || r.CloseUs <= r.OpenUs ||
                scenario.Boards.FirstOrDefault(b => b.Address == r.Warehouse) is not { } board ||
                r.Recipient != r.Warehouse &&
                !scenario.Actors.Any(a => a.Actor == r.Recipient && a.Side == board.Side) &&
                !scenario.Vehicles.Any(v => v.Vehicle == r.Recipient && scenario.SideOf(v.Vehicle) == board.Side))
                throw new InvalidDataException("Проверьте склад, получателя, уникальность, время и ёмкость маршрута.");
            if (r.WarehouseRepairOnly && (r.External || r.Warehouse != r.Recipient || r.Carrier != null))
                throw new InvalidDataException("Для складского ремонта укажите местную передачу на том же складе без перевозчика.");
            if (r.Carrier is { } c && (r.External || scenario.WarehousePoint(r.Warehouse) == null ||
                !double.IsFinite(c.ReachM) || c.ReachM <= 0 || c.Vehicle == r.Recipient ||
                !scenario.Vehicles.Any(v => v.Vehicle == r.Recipient && scenario.SideOf(v.Vehicle) == board.Side) ||
                scenario.Vehicles.FirstOrDefault(v => v.Vehicle == c.Vehicle) is not { } carrier ||
                scenario.SideOf(c.Vehicle) != board.Side ||
                scenario.Stock.Any(i => i.Kind == StockKind.Equipment && i.Id == c.Vehicle) ||
                !catalog.Builds.Any(b => b.Id == carrier.BuildId && b.Version == carrier.Version &&
                    b.Flight == null && b.Design.Owner(FunctionKind.Drive) != null && b.Design.CapacityKg > 0)))
                throw new InvalidDataException("Нужны местный склад на станции, наземный перевозчик вне резерва, другая машина-получатель и положительный радиус передачи.");
        }
        foreach (var d in scenario.Deliveries)
        {
            if (d?.Order is not { } order || string.IsNullOrWhiteSpace(order.Id) ||
                d.AtUs < 0 || order.Quantity <= 0 || order.Change != null ||
                order.WithdrawReturn != null || order.Disconnect != null ||
                !scenario.Actors.Any(a => a.Actor == d.Author &&
                    scenario.Boards.Any(b => b.Address == order.Warehouse && b.Side == a.Side)))
                throw new InvalidDataException("Проверьте время, автора, ресурс и маршрут поставки по расписанию.");
            if (Check(scenario, order, catalog) is { } problem)
                throw new InvalidDataException($"Заявка «{order.Id}» · {problem}");
        }
    }
}
