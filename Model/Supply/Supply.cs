using System.Text.Json.Serialization;

namespace Nrtk;

// Stock owns custody. A trip holds one route slot from preparation to unloading,
// or for the journey back. An issued load cannot be credited before reaching its source.
internal sealed partial class Supply(Scenario scenario, Stock stock, Func<string, BattleUnit> unit,
    Func<string, string?> tryEnter, Action<string, bool> setReady, Func<string, string?, DepartureBlock?> tryLeave,
    Journal journal, Func<long> now)
{
    private readonly ScheduledDelivery[] schedule = [.. scenario.Deliveries.OrderBy(d => d.AtUs)];
    private readonly Dictionary<(string, string), SupplyRoute> routes =
        scenario.SupplyRoutes.ToDictionary(r => (r.Warehouse, r.Recipient));
    private readonly Dictionary<StockRef, Trip> trips = [];
    private int cursor;

    private SupplyRoute Route(StockOrder order) => routes[(order.Warehouse, order.Recipient)];

    private bool Full(SupplyRoute route)
    {
        int occupied = 0;
        foreach (var key in trips.Keys)
            if (Route(stock.Find(key)!.Order) == route && ++occupied >= route.Slots) return true;
        return false;
    }

    public long NextUs
    {
        get
        {
            long at = now();
            long next = cursor < schedule.Length ? schedule[cursor].AtUs : long.MaxValue;
            foreach (var r in routes.Values)
            {
                if (r.OpenUs > at) next = Math.Min(next, r.OpenUs);
                if (r.CloseUs is long end && end > at) next = Math.Min(next, end);
            }
            foreach (var trip in trips.Values)
                if (trip.DueUs is long due && due > at) next = Math.Min(next, due);
            return next;
        }
    }

    public void Advance(Func<StockRef, bool>? arrive = null)
    {
        if (routes.Count == 0) return;
        long at = now();
        // Release occupied slots before admitting another request at this instant.
        foreach (var request in stock.Requests)
        {
            if (trips.Count == 0) break;
            var key = request.Order.Key;
            if (!trips.TryGetValue(key, out var trip)) continue;
            if (request.Stage != StockStage.Cancelled && (trip.DueUs == null || trip.DueUs <= at))
                Finish(request, trip, arrive);
            else if (request.Stage == StockStage.Returning && trip.Stage == TripStage.Transit)
                stock.Wait(key, "Возврат после прибытия к получателю");
        }

        while (cursor < schedule.Length && schedule[cursor].AtUs <= at)
        {
            var d = schedule[cursor++];
            var problem = stock.Apply(d.Author, d.Order, scheduled: true);
            journal.Add(at, "supply-schedule", d.Order.Warehouse,
                $"{d.Author} · {d.Order.Id} · {d.Order.Item} → {d.Order.Recipient} · {problem ?? "принято по расписанию"}");
        }

        foreach (var request in stock.Requests)
        {
            var o = request.Order;
            if (request.Stage == StockStage.Cancelled) trips.Remove(o.Key);
            if (request.Stage is not (StockStage.Reserved or StockStage.Returning or StockStage.Arrived or StockStage.Ready) ||
                trips.ContainsKey(o.Key)) continue;
            var item = stock.Item(o.Item);
            if (item.Kind == StockKind.Person && stock.RecordLoss(request)) continue;
            if (item.Kind == StockKind.Person && request.Stage == StockStage.Arrived)
            {
                if (scenario.OperatorPost(item))
                {
                    stock.Ready(o.Key);
                    continue;
                }
                var recipient = unit(o.Recipient);
                if (recipient.Present && !recipient.Payload.Destroyed(recipient.Design.Root.Id))
                    stock.Ready(o.Key);
                else stock.Wait(o.Key, "Получатель отсутствует или уничтожен");
            }
            if (item.Kind is StockKind.Light or StockKind.Fuel && request.Stage == StockStage.Arrived)
            {
                var target = unit(o.Recipient);
                // Fuel can power the charger required for acceptance.
                if (!target.Present || item.Kind == StockKind.Light && !target.Ready)
                    stock.Wait(o.Key, "Получатель отсутствует или ещё не готов");
                else
                {
                    var delivery = fuel.GetValueOrDefault(o.Key);
                    int loaded = target.Equipment.Refill(item.Kind, request.Remaining, out string blocked,
                        delivery == null ? null : delivery.Accepts);
                    if (loaded == 0) stock.Wait(o.Key, delivery != null && delivery.Tanks.All(t => t.RemovedAt != null)
                        ? "Баки заменены. Для получения остатка оформите возврат топлива" : blocked);
                    else
                    {
                        stock.Use(o.Key, loaded);
                        if (loaded == request.Remaining) fuel.Remove(o.Key);
                    }
                }
            }
            if (item.Kind == StockKind.Equipment && request.ServiceStage == StockStage.Ready && !unit(o.Item).Ready)
                setReady(o.Item, true);
            if (request.Stage is StockStage.Ready or StockStage.Arrived) continue;
            var route = Route(o);
            bool returning = request.Stage == StockStage.Returning;
            if (!returning && (at < route.OpenUs || at >= route.CloseUs))
            {
                stock.Wait(o.Key, at < route.OpenUs ? "Маршрут ещё не открыт" : "Приём заявок на маршруте завершён");
                continue;
            }
            if (returning) TryReturn(request, null);
            else if (Full(route)) stock.Wait(o.Key, "Все места на маршруте заняты");
            else
            {
                stock.Prepare(o.Key);
                Start(o, TripStage.Preparing);
            }
        }
    }

    // Approval belongs only to this admission attempt. A later retry needs fresh consent.
    public string? DisconnectAndReturn(StockRequest request) => TryReturn(request, request.Disconnect!.Connections);

    private string? TryReturn(StockRequest request, string? approved)
    {
        var o = request.Order;
        if (Full(Route(o)))
        {
            const string busy = "Все места на маршруте заняты";
            stock.Wait(o.Key, busy);
            return busy;
        }
        if (!TransferAllowed(request, atWarehouse: false, loading: true)) return stock.Find(o.Key)!.Reason;
        if (stock.Item(o.Item).Kind == StockKind.Equipment && unit(o.Item).Present &&
            tryLeave(o.Item, approved) is { } block)
        {
            stock.Wait(o.Key, block.Reason, block.Connections);
            return block.Reason;
        }
        stock.Depart(o.Key);
        fuel.Remove(o.Key);
        Start(o, TripStage.Returning);
        return null;
    }

    private void Start(StockOrder order, TripStage stage)
    {
        var route = Route(order);
        long? due = stage == TripStage.Preparing ? now() + route.PreparationUs :
            route.Carrier == null ? now() + route.TransportUs : null;
        trips[order.Key] = new(order.Key, stage, due);
        if (due == null) UpdateLoad(route.Carrier!.Vehicle);
        string task = stage switch
        {
            TripStage.Preparing => "подготовка",
            TripStage.Transit => "доставка",
            _ => "возврат"
        };
        string destination = stage == TripStage.Returning ? order.Warehouse : order.Recipient;
        string detail = due == null ? $"на «{route.Carrier!.Vehicle}»" :
            FormattableString.Invariant($"до {due / 1e6:0.######} с");
        journal.Add(now(), "supply-trip", order.Warehouse,
            $"{order.Id} · {(route.External ? "внешний" : "местный")} маршрут → {destination} · {task} {detail}");
    }

    private void Finish(StockRequest request, Trip trip, Func<StockRef, bool>? arrive)
    {
        var o = request.Order;
        if (trip.Stage == TripStage.Preparing)
        {
            if (!TransferAllowed(request, atWarehouse: true, loading: true)) return;
            if (stock.Issue(o.Key)) Start(o, TripStage.Transit);
            else stock.Wait(o.Key, "Нет права выдачи после подготовки");
            return;
        }
        if (request.Stage == StockStage.Returning && trip.Stage == TripStage.Transit)
        {
            // Timed routes divert at their gate. A physical load stays on
            // board and can turn back without visiting the recipient.
            stock.Wait(o.Key, null);
            Start(o, TripStage.Returning);
            return;
        }
        bool returning = trip.Stage == TripStage.Returning;
        if (!TransferAllowed(request, atWarehouse: returning, loading: false)) return;
        var item = stock.Item(o.Item);
        if (!returning && item.Kind == StockKind.Equipment && tryEnter(o.Item) is { } reason)
        {
            stock.Wait(o.Key, reason);
            return;
        }
        trips.Remove(o.Key);
        if (Route(o).Carrier is { } carrier) UpdateLoad(carrier.Vehicle);
        if (returning)
        {
            stock.Return(o.Key);
            return;
        }
        stock.Arrive(o.Key);
        if (item.Kind is not (StockKind.Person or StockKind.Fuel or StockKind.Light) && arrive?.Invoke(o.Key) != true)
            stock.Ready(o.Key);
    }

    internal sealed record State(Trip[] Trips,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] FuelDelivery[]? Fuel = null);
    public State Capture() => new([.. trips.Values.OrderBy(t => t.Key.Warehouse, StringComparer.Ordinal)
        .ThenBy(t => t.Key.Id, StringComparer.Ordinal)], fuel.Count == 0 ? null :
        [.. fuel.Values.OrderBy(d => d.Key.Warehouse, StringComparer.Ordinal).ThenBy(d => d.Key.Id, StringComparer.Ordinal)]);

    public void Restore(State state)
    {
        while (cursor < schedule.Length && schedule[cursor].AtUs <= now()) cursor++;
        foreach (var t in state.Trips)
        {
            if (t == null || stock.Find(t.Key) is not { } r || t.DueUs < 0 || !trips.TryAdd(t.Key, t) ||
                !routes.TryGetValue((r.Order.Warehouse, r.Order.Recipient), out var route) ||
                (t.DueUs == null) != (route.Carrier != null && t.Stage != TripStage.Preparing) ||
                !(t.Stage switch
                {
                    TripStage.Preparing => r.Stage == StockStage.Preparing,
                    TripStage.Transit => r.Stage is StockStage.Transit or StockStage.Returning,
                    TripStage.Returning => r.Stage == StockStage.Returning && (t.DueUs == null || t.DueUs > now()),
                    _ => false
                }))
                throw new InvalidDataException("Проверьте этап и время сохранённой поставки.");
        }
        foreach (var r in stock.Requests)
            if (stock.RouteProblem(r.Order) != null ||
                r.Stage is StockStage.Preparing or StockStage.Transit && !trips.ContainsKey(r.Order.Key))
                throw new InvalidDataException("У сохранённой заявки нет подходящего маршрута или рейса.");
        foreach (var group in trips.Keys.GroupBy(key => Route(stock.Find(key)!.Order)))
            if (group.Count() > group.Key.Slots)
                throw new InvalidDataException("Превышена пропускная способность маршрута.");
        RestoreFuel(state.Fuel);
        foreach (var vehicle in routes.Values.Where(r => r.Carrier != null).Select(r => r.Carrier!.Vehicle).Distinct())
        {
            UpdateLoad(vehicle);
            if (Overloaded(unit(vehicle), 0))
                throw new InvalidDataException($"Превышена грузоподъёмность перевозчика «{vehicle}».");
        }
    }
}
