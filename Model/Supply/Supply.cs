namespace Nrtk;

// Stock owns custody. A trip holds one route slot from preparation to unloading,
// or for the journey back. An issued load cannot be credited before reaching its source.
internal sealed partial class Supply(Scenario scenario, Stock stock, Func<string, BattleUnit> unit,
    Func<string, string?> tryEnter, Action<string, bool> setReady, Func<string, string?> tryLeave,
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
                if (trip.DueUs > at) next = Math.Min(next, trip.DueUs);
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
            if (request.Stage != StockStage.Cancelled && trip.DueUs <= at) Finish(request, trip, arrive);
            else if (request.Stage == StockStage.Returning && trip.Stage == TripStage.Transit)
                stock.Wait(key, "Возврат после прибытия к получателю");
        }

        while (cursor < schedule.Length && schedule[cursor].AtUs <= at)
        {
            var d = schedule[cursor++];
            var problem = stock.Apply(d.Author, d.Order);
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
                    int loaded = target.Equipment.Refill(item.Kind, request.Remaining, out string blocked);
                    if (loaded == 0) stock.Wait(o.Key, blocked);
                    else stock.Use(o.Key, loaded);
                }
            }
            if (item.Kind == StockKind.Equipment && request.Stage == StockStage.Ready && !unit(o.Item).Ready)
                setReady(o.Item, true);
            if (request.Stage is StockStage.Ready or StockStage.Arrived) continue;
            var route = Route(o);
            bool returning = request.Stage == StockStage.Returning;
            if (!returning && (at < route.OpenUs || at >= route.CloseUs))
            {
                stock.Wait(o.Key, at < route.OpenUs ? "Маршрут ещё не открыт" : "Приём заявок на маршруте завершён");
                continue;
            }
            if (Full(route))
            {
                stock.Wait(o.Key, "Все места на маршруте заняты");
                continue;
            }
            if (returning)
            {
                if (item.Kind == StockKind.Equipment && unit(o.Item).Present && tryLeave(o.Item) is { } reason)
                {
                    stock.Wait(o.Key, reason);
                    continue;
                }
                if (item.Kind == StockKind.Person) stock.Depart(o.Key);
                stock.Wait(o.Key, null);
                Start(o, TripStage.Returning);
            }
            else
            {
                stock.Prepare(o.Key);
                Start(o, TripStage.Preparing);
            }
        }
    }

    private void Start(StockOrder order, TripStage stage)
    {
        var route = Route(order);
        long due = now() + (stage == TripStage.Preparing ? route.PreparationUs : route.TransportUs);
        trips[order.Key] = new(order.Key, stage, due);
        string task = stage switch
        {
            TripStage.Preparing => "подготовка",
            TripStage.Transit => "доставка",
            _ => "возврат"
        };
        string destination = stage == TripStage.Returning ? order.Warehouse : order.Recipient;
        journal.Add(now(), "supply-trip", order.Warehouse, FormattableString.Invariant(
            $"{order.Id} · {(route.External ? "внешний" : "местный")} маршрут → {destination} · {task} до {due / 1e6:0.######} с"));
    }

    private void Finish(StockRequest request, Trip trip, Func<StockRef, bool>? arrive)
    {
        var o = request.Order;
        if (trip.Stage == TripStage.Preparing)
        {
            if (stock.Issue(o.Key)) Start(o, TripStage.Transit);
            else stock.Wait(o.Key, "Нет права выдачи после подготовки");
            return;
        }
        if (trip.Stage == TripStage.Returning)
        {
            stock.Return(o.Key);
            trips.Remove(o.Key);
            return;
        }
        if (request.Stage == StockStage.Returning)
        {
            // A cancellation during transport diverts the load at the receiving gate.
            stock.Wait(o.Key, null);
            Start(o, TripStage.Returning);
            return;
        }
        var item = stock.Item(o.Item);
        if (item.Kind == StockKind.Equipment && tryEnter(o.Item) is { } reason)
        {
            stock.Wait(o.Key, reason);
            return;
        }
        trips.Remove(o.Key);
        stock.Arrive(o.Key);
        if (item.Kind is not (StockKind.Person or StockKind.Fuel or StockKind.Light) && arrive?.Invoke(o.Key) != true)
            stock.Ready(o.Key);
    }

    internal sealed record State(Trip[] Trips);
    public State Capture() => new([.. trips.Values.OrderBy(t => t.Key.Warehouse, StringComparer.Ordinal)
        .ThenBy(t => t.Key.Id, StringComparer.Ordinal)]);

    public void Restore(State state)
    {
        while (cursor < schedule.Length && schedule[cursor].AtUs <= now()) cursor++;
        foreach (var t in state.Trips)
        {
            if (t == null || stock.Find(t.Key) is not { } r || t.DueUs < 0 || !trips.TryAdd(t.Key, t) ||
                !(t.Stage switch
                {
                    TripStage.Preparing => r.Stage == StockStage.Preparing,
                    TripStage.Transit => r.Stage is StockStage.Transit or StockStage.Returning,
                    TripStage.Returning => r.Stage == StockStage.Returning && t.DueUs > now(),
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
    }
}
