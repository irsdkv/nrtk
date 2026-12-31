namespace Nrtk;

internal sealed partial class Stock(Scenario scenario, Catalog catalog, Func<PermissionKey, bool> allowed, Staff staff, Journal journal,
    Func<long> now, Func<string, string, bool> local, Func<StockOrder, string?>? routeProblem = null,
    Func<StockItem, IEnumerable<string>>? recipients = null,
    Func<string, StockOrder, string?>? commandAdmission = null, Action<string, StockOrder>? commandAccepted = null,
    Func<string, StockOrder, OperatorStockAuthority, bool, string?>? operatorStockAuthority = null,
    Action<StockRequest>? operatorStockChanged = null)
{
    public Catalog Catalog { get; } = catalog;
    private readonly Dictionary<string, StockItem> items = scenario.Stock.ToDictionary(i => i.Id);
    private readonly Dictionary<StockRef, StockRequest> requests = [];

    public string? RouteProblem(StockOrder order) => routeProblem?.Invoke(order);
    public StockItem Item(string id) => items[id];
    public IEnumerable<StockRequest> Requests => requests.Values;
    public StockRequest? Find(StockRef key) => requests.GetValueOrDefault(key);
    public StockView Inventory => new([.. items.Values.Select(Balance)], [.. requests.Values])
    {
        Destinations = [.. items.Values.SelectMany(Destinations)],
        Technicians = [.. items.Values.SelectMany(Candidates)]
    };

    // A read-only ledger exposes recorded requests, not targets for new orders.
    public StockView Ledger(string warehouse) => new(
        [.. items.Values.Where(i => i.Warehouse == warehouse).Select(Balance)],
        [.. requests.Values.Where(r => r.Order.Warehouse == warehouse)]);

    // Only requests move quantities. A reservation still stands on the shelf,
    // and the unspent remainder counts there again only after physical return.
    private StockBalance Balance(StockItem item)
    {
        long stored = item.Quantity, reserved = 0;
        foreach (var r in requests.Values)
        {
            if (item.Spare != null && r.RepairSerial == item.Spare.Serial && r.HoldsSpare) reserved++;
            if (r.Order.Item != item.Id || r.Stage == StockStage.Cancelled) continue;
            if (r.Stage is StockStage.Reserved or StockStage.Preparing)
                reserved += r.Order.Quantity;
            else
                stored -= r.Order.Quantity - (r.Stage == StockStage.Returned ? r.Remaining : 0);
        }
        if (stored < reserved) throw new InvalidDataException("Выдано или зарезервировано больше доступного остатка.");
        return new(item, (int)stored, (int)reserved, now());
    }

    private bool MayIssue(string actor, StockItem item) =>
        allowed(new(actor, PermissionKind.IssueStock, item.Warehouse, Scope: item.Scope));

    private bool MayIssue(StockRequest request, StockItem item) =>
        MayIssue(request.OperatorAuthority?.Commander ?? request.Author, item);

    private bool Recipient(StockOrder order, StockItem item)
    {
        string? side = scenario.Boards.FirstOrDefault(b => b.Address == order.Warehouse)?.Side;
        if (side == null) return false;
        if (scenario.OperatorPost(item)) return order.Recipient == item.Id;
        if (scenario.Vehicles.Any(v => v.Vehicle == order.Recipient && scenario.SideOf(v.Vehicle) == side)) return true;
        return item.Kind != StockKind.Person && (order.Recipient == order.Warehouse ||
            scenario.Actors.Any(a => a.Actor == order.Recipient && a.Side == side));
    }

    // Called only at the warehouse, by a delivered operation or a scheduled request.
    public string? Apply(string author, StockOrder order,
        Func<StockRequest, WorkChange, string?>? reassign = null, Func<StockRequest, string?>? disconnect = null,
        bool scheduled = false, OperatorStockAuthority? operatorAuthority = null)
    {
        if (!items.TryGetValue(order.Item, out var item) || item.Warehouse != order.Warehouse)
            return "Нет права на выдачу запаса";
        if (operatorAuthority != null)
        {
            if (operatorStockAuthority == null) return "Нет действующего поручения на эту складскую операцию";
            if (operatorStockAuthority(author, order, operatorAuthority, true) is { } rejection) return rejection;
        }
        string authorizer = operatorAuthority?.Commander ?? author;
        if (!MayIssue(authorizer, item)) return "Нет права на выдачу запаса";
        if (string.IsNullOrWhiteSpace(order.Id) || order.Quantity <= 0 || !Recipient(order, item))
            return "Проверьте номер заявки, количество и получателя";
        if (Find(order.Key) is { } prior)
        {
            if (operatorAuthority != null && (prior.Author != author || prior.OperatorAuthority == null))
                return "Это не собственная делегированная заявка оператора";
            if (prior.Order != order with { Cancel = false, Change = null, WithdrawReturn = null, Disconnect = null })
                return "Этот номер занят другой заявкой";
            if (order.Disconnect is { } approval)
            {
                if (order.Cancel || order.Change != null || order.WithdrawReturn != null || disconnect == null)
                    return "Выберите одно действие с заявкой";
                if (approval != prior.Disconnect)
                    return "Условия возврата изменились. Провода не отключены. Запросите учёт";
                return disconnect(prior);
            }
            if (order.WithdrawReturn is long revision)
            {
                if (order.Cancel || order.Change != null) return "Выберите одно действие с заявкой";
                if (prior.ReturnFrom is not { } stage || prior.ReturnRevision != revision)
                    return "Возврат уже изменился или машина выехала. Запросите учёт";
                Move(prior with { ReturnFrom = null, ReturnRevision = revision + 1, Disconnect = null }, stage);
                return null;
            }
            if (order.Change is { } change)
            {
                if (order.Cancel || reassign == null) return "Выберите одно действие с заявкой";
                if (prior.Stage != StockStage.Arrived || prior.Service?.Revision != change.Revision)
                    return "Работа уже изменилась. Запросите учёт";
                return reassign(prior, change);
            }
            return order.Cancel ? Cancel(prior, item) : null;
        }
        if (order.Cancel || order.Change != null || order.WithdrawReturn != null || order.Disconnect != null)
            return "Заявка не найдена";
        if (RouteProblem(order) is { } problem) return problem;
        if (commandAdmission?.Invoke(authorizer, order) is { } commandProblem) return commandProblem;
        if (Balance(item).Free < order.Quantity) return "Недостаточно свободного запаса";
        if (item.Kind == StockKind.Person)
        {
            if (!staff.Available(item.Id)) return "Человек занят или недоступен";
            staff.Reserve(item.Id, order.Id);
        }
        string? serial = null;
        if (BenchSlot(order) is { } slot)
        {
            if (Balance(slot).Free == 0) return "Деталь ещё не вернулась на склад или уже зарезервирована";
            var spare = slot.Spare!;
            if ((!scheduled || order.RepairSerial != null) && order.RepairSerial != spare.Serial)
                return "Экземпляр на складе изменился. Запросите учёт";
            if (spare.Durability >= Maximum(spare)) return "Деталь не требует ремонта";
            serial = spare.Serial;
        }
        Set(new(order, author, StockStage.Reserved, order.Quantity, now())
            { RepairSerial = serial, OperatorAuthority = operatorAuthority });
        commandAccepted?.Invoke(authorizer, order);
        return null;
    }

    private string? Cancel(StockRequest r, StockItem item)
    {
        if (r.Stage is StockStage.Cancelled or StockStage.Returning or StockStage.Returned) return null;
        if (r.Stage == StockStage.Used)
            return item.Kind == StockKind.Person ? "Возврат невозможен · игровая потеря" : "Ресурс уже израсходован";
        bool before = r.Stage is StockStage.Reserved or StockStage.Preparing;
        if (item.Kind == StockKind.Person)
        {
            if (before) staff.Cancel(item.Id, r.Order.Id);
            else if (r.Stage == StockStage.Ready)
            {
                if (!staff.CanReturn(item.Id)) return "Человек занят или недоступен для возврата";
                staff.Reserve(item.Id, r.Order.Id);
            }
        }
        if (item.Kind == StockKind.Equipment && r.Stage is StockStage.Ready or StockStage.Arrived)
            r = r with { ReturnFrom = r.Stage, ReturnRevision = r.ReturnRevision + 1 };
        Move(r, before ? StockStage.Cancelled : StockStage.Returning);
        return null;
    }

    private void Set(StockRequest request)
    {
        var r = request with { ChangedUs = now() };
        var o = r.Order;
        bool existing = requests.ContainsKey(o.Key);
        requests[o.Key] = r;
        journal.Add(r.ChangedUs, "stock", o.Warehouse,
            $"{o.Id} · {r.Author} · {o.Item} → {o.Recipient} · {r.StageLabel(Item(o.Item).Kind)} · " +
            $"{r.Remaining}/{o.Quantity} {Item(o.Item).Unit}" + (r.Reason == null ? "" : $" · {r.Reason}"));
        Publish(Item(o.Item));
        if (r.RepairSerial != null) Publish(BenchSlot(o)!);
        if (existing && r.OperatorAuthority != null) operatorStockChanged?.Invoke(r);
    }

    private StockItem? BenchSlot(StockOrder order) => order.WorkId != null &&
        scenario.WorkOrders.FirstOrDefault(w => w.Id == order.WorkId && w.Kind == WorkKind.RepairStock) is { } work
            ? Item(work.Part) : null;

    private double Maximum(Spare spare) => Catalog.Source(spare.Model)!.Value.Part.Profile.Resistance.Durability;

    public Spare RepairStock(StockRef key)
    {
        var request = At(key, StockStage.Arrived);
        var slot = BenchSlot(request.Order)!;
        var spare = slot.Spare!;
        if (request.RepairSerial != spare.Serial) throw new InvalidOperationException("Экземпляр для ремонта изменился.");
        var fixedPart = spare with { Durability = Maximum(spare) };
        items[slot.Id] = slot with { Spare = fixedPart };
        Use(key);
        return fixedPart;
    }

    private void Move(StockRequest r, StockStage stage) => Set(r with { Stage = stage, Reason = null });

    private StockRequest At(StockRef key, StockStage expected)
    {
        var r = requests[key];
        return r.Stage == expected ? r : throw new InvalidOperationException("Неверный этап поставки.");
    }

    public void Wait(StockRef key, string? reason, string? connections = null)
    {
        var r = requests[key];
        bool changed = r.Disconnect?.Connections != connections;
        if (r.Reason == reason && !changed) return;
        long revision = changed ? r.ReturnRevision + 1 : r.ReturnRevision;
        Set(r with { Reason = reason, ReturnRevision = revision,
            Disconnect = connections == null ? null : new(revision, connections) });
    }

    public void ReportWork(StockRef key, WorkJob job, string reason)
    {
        var r = requests[key];
        if (r.ServiceStage != StockStage.Arrived) throw new InvalidOperationException("Неверный этап обслуживания.");
        var service = new WorkAssignment(checked((r.Service?.Revision ?? 0) + 1), job.Order.Id,
            job.Worker ?? job.RequestedWorker, job.Stage == WorkStage.Working, job.HandoverUntilUs != null,
            scenario.WorkSites.Single(s => s.Id == job.Order.Site).HandoverUs);
        Set(r with { Reason = r.ReturnFrom == null ? reason : r.Reason, Service = service });
    }

    public void Prepare(StockRef key) => Move(At(key, StockStage.Reserved), StockStage.Preparing);

    public bool Issue(StockRef key)
    {
        var r = At(key, StockStage.Preparing);
        if (!MayIssue(r, Item(r.Order.Item))) return false;
        Move(r, StockStage.Transit);
        return true;
    }

    public void Arrive(StockRef key) => Move(At(key, StockStage.Transit), StockStage.Arrived);

    public void Ready(StockRef key)
    {
        var r = At(key, StockStage.Arrived);
        var item = Item(r.Order.Item);
        bool remote = scenario.OperatorPost(item);
        if (item.Kind == StockKind.Person)
            staff.Activate(item.Id, r.Order.Id, remote ? null : r.Order.Recipient);
        Move(r, StockStage.Ready);
        if (remote)
            foreach (var other in items.Values)
                if (other != item) Publish(other, item.Id);
    }

    public bool RecordLoss(StockRequest request)
    {
        var o = request.Order;
        if (!staff.Lost(o.Item)) return false;
        staff.Cancel(o.Item, o.Id);
        Move(request with { Remaining = 0 }, StockStage.Used);
        return true;
    }

    public void Depart(StockRef key)
    {
        var r = At(key, StockStage.Returning);
        if (Item(r.Order.Item).Kind == StockKind.Person) staff.Depart(r.Order.Item);
        if (r.ReturnFrom != null || r.Disconnect != null)
            Set(r with { ReturnFrom = null, ReturnRevision = r.ReturnRevision + 1, Reason = null, Disconnect = null });
        else Wait(key, null);
    }

    public void Return(StockRef key)
    {
        var r = At(key, StockStage.Returning);
        if (Item(r.Order.Item).Kind == StockKind.Person) staff.Return(r.Order.Item);
        Move(r, StockStage.Returned);
    }

    public void Use(StockRef key, int quantity = 1)
    {
        var r = requests[key];
        if (r.Stage is not (StockStage.Arrived or StockStage.Ready) || quantity <= 0 || quantity > r.Remaining ||
            Item(r.Order.Item).Kind is not (StockKind.Light or StockKind.Fuel or StockKind.Consumable))
            throw new InvalidOperationException("Недоступный материал или количество.");
        int left = r.Remaining - quantity;
        var item = Item(r.Order.Item);
        Set(r with
        {
            Remaining = left,
            Stage = left == 0 ? StockStage.Used : StockStage.Ready,
            Reason = left > 0 && item.Kind is StockKind.Fuel or StockKind.Light
                ? $"Остаток у получателя для возврата · {left} {item.Unit}" : null
        });
    }

    public Spare Exchange(StockRef key, Spare removed)
    {
        var r = At(key, StockStage.Arrived);
        var item = Item(r.Order.Item);
        if (item.Spare is not { } spare || !Catalog.Interchangeable(spare.Model, removed.Model) ||
            items.Values.Any(i => i.Spare?.Serial == removed.Serial))
            throw new InvalidOperationException("Несовместимый или уже учтённый модуль.");
        items[item.Id] = item with { Spare = removed };
        Move(r with { Exchange = new(spare.Serial, removed.Serial, now()) }, StockStage.Returning);
        return spare;
    }
}
