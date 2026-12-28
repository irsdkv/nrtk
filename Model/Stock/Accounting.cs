namespace Nrtk;

internal sealed partial class Stock
{
    private readonly Dictionary<string, StockView> knowledge = [];

    private IEnumerable<StockDestination> Destinations(StockItem item) =>
        (recipients?.Invoke(item) ?? []).SelectMany(to => scenario.WorkDestinations(item, to, Catalog));

    public StockView View(string actor) => knowledge.GetValueOrDefault(actor, StockView.Empty);

    // The complete history stays in the ledger. A decision needs the outstanding
    // requests and the latest settlement for this item, not every previous trip.
    private StockView Report(StockItem item)
    {
        var rows = requests.Values.Where(r => r.Order.Item == item.Id);
        static bool Closed(StockRequest r) => r.Stage is StockStage.Used or StockStage.Returned or StockStage.Cancelled;
        var last = rows.Where(Closed).MaxBy(r => r.ChangedUs);
        return new([Balance(item)], [.. rows.Where(r => !Closed(r) || r == last)])
        {
            Destinations = [.. Destinations(item)]
        };
    }

    private void Learn(string actor, StockView report)
    {
        var current = View(actor);
        var fresh = report.Balances.Single();
        string id = fresh.Item.Id;
        var previous = current.Balances.FirstOrDefault(b => b.Item.Id == id);
        if (previous?.ObservedUs > fresh.ObservedUs) return;
        knowledge[actor] = new(previous == null ? current.Balances.Add(fresh) : current.Balances.Replace(previous, fresh),
            [.. current.Requests.Where(r => r.Order.Item != id), .. report.Requests])
        {
            Last = current.Last,
            Destinations = [.. current.Destinations.Where(d => d.Item != id), .. report.Destinations]
        };
    }

    public void Refresh(PermissionKey? change = null)
    {
        foreach (var item in items.Values)
            if (change == null || change.Endpoint == item.Warehouse && change.Scope == item.Scope)
                Publish(item, change?.Actor);
    }

    private void Publish(StockItem item, string? actor = null)
    {
        foreach (var p in scenario.Permissions)
            if (p.Key.Kind == PermissionKind.IssueStock && p.Key.Endpoint == item.Warehouse && p.Key.Scope == item.Scope &&
                (actor == null || p.Key.Actor == actor) && !staff.Absent(p.Key.Actor) &&
                allowed(p.Key) && local(p.Key.Actor, item.Warehouse))
                Learn(p.Key.Actor, Report(item));
    }

    private static bool Valid(Spare part) =>
        !string.IsNullOrWhiteSpace(part.Model) && !string.IsNullOrWhiteSpace(part.Serial) &&
        part.Durability >= 0 && double.IsFinite(part.Durability) && part.EnergyUj >= 0 && part.OutageUntilUs >= 0;

    public static void Validate(Scenario s, Catalog catalog)
    {
        if (s.Stock.Length == 0) return;
        HashSet<string> ids = [], serials = [];
        foreach (var item in s.Stock)
        {
            if (item == null || string.IsNullOrWhiteSpace(item.Id) || !ids.Add(item.Id) ||
                string.IsNullOrWhiteSpace(item.Scope) || !Enum.IsDefined(item.Kind) || item.Quantity <= 0 ||
                s.Boards.FirstOrDefault(b => b.Address == item.Warehouse) is not { } board)
                throw new InvalidDataException("Проверьте склад, раздел, вид, остаток и уникальное имя запаса.");
            bool valid = item.Kind switch
            {
                StockKind.Equipment => item.Quantity == 1 && s.Vehicles.Any(v => v.Vehicle == item.Id &&
                    s.SideOf(v.Vehicle) == board.Side),
                StockKind.Person => item.Quantity == 1 && s.ReservePersonnel(board.Side).Contains(item.Id),
                StockKind.Module or StockKind.Battery => item.Quantity == 1 && item.Spare is { } spare &&
                    Valid(spare) && serials.Add(spare.Serial),
                _ => true
            };
            if (!valid && item.Kind == StockKind.Person)
                throw new InvalidDataException($"«{item.Id}» · для резерва нужен сотрудник своей стороны вне карты — техник без актора или свободный удалённый оператор.");
            if (!valid || (item.Kind is StockKind.Module or StockKind.Battery) != (item.Spare != null))
                throw new InvalidDataException($"Проверьте экземпляр в резерве «{item.Id}», его состояние и принадлежность.");
        }
        foreach (var v in s.Vehicles)
            if (catalog.Builds.FirstOrDefault(b => b.Id == v.BuildId && b.Version == v.Version) is { } build &&
                build.Design.Parts.Any(p => serials.Contains(Spare.OriginalSerial(v.Vehicle, p.Id))))
                throw new InvalidDataException($"Часть машины «{v.Vehicle}» уже учтена на складе.");
    }

    internal sealed record State(StockRequest[] Requests, Dictionary<string, Spare> Spares, Dictionary<string, StockView> Knowledge);

    public State Save() => new([.. Requests], items.Values.Where(i => i.Spare != null).ToDictionary(i => i.Id, i => i.Spare!),
        new(knowledge));

    public void Restore(State state, Trip[] trips)
    {
        static InvalidDataException Damage() => new("Повреждены сведения о запасах или поставках.");
        foreach (var r in state.Requests)
        {
            var o = r.Order;
            if (!items.TryGetValue(o.Item, out var item) || item.Warehouse != o.Warehouse || !Recipient(o, item) ||
                !scenario.Permissions.Any(p => p.Key == new PermissionKey(r.Author, PermissionKind.IssueStock,
                    item.Warehouse, Scope: item.Scope)) || o.Cancel || string.IsNullOrWhiteSpace(o.Id) ||
                o.Quantity <= 0 || o.Quantity > item.Quantity || r.Remaining < 0 || r.Remaining > o.Quantity ||
                (r.Remaining == 0) != (r.Stage == StockStage.Used) || !Enum.IsDefined(r.Stage) ||
                r.ChangedUs < 0 || r.ChangedUs > now() || !requests.TryAdd(o.Key, r))
                throw Damage();
        }
        HashSet<string> serials = [];
        foreach (var item in scenario.Stock)
        {
            if (item.Spare != null)
            {
                if (!state.Spares.TryGetValue(item.Id, out var part) || !Valid(part) ||
                    !Catalog.Interchangeable(item.Spare.Model, part.Model) || !serials.Add(part.Serial)) throw Damage();
                items[item.Id] = item with { Spare = part };
            }
            _ = Balance(item);
        }
        foreach (var person in staff.View().Where(p => items.GetValueOrDefault(p.Id)?.Kind == StockKind.Person))
        {
            var order = Requests.SingleOrDefault(r => r.Order.Item == person.Id &&
                r.Stage is not (StockStage.Returned or StockStage.Cancelled));
            bool delivered = order?.Stage is StockStage.Ready or StockStage.Used;
            bool waiting = order?.Stage == StockStage.Returning && !person.InStock &&
                !trips.Any(t => t?.Key == order.Order.Key);
            if (person.Reservation != (delivered ? null : order?.Order.Id) ||
                (order?.Stage != StockStage.Returning && person.InStock == delivered) ||
                (person.LostUs != null) != (order?.Stage == StockStage.Used) ||
                person.Vehicle != ((delivered || waiting) && !scenario.OperatorPost(items[person.Id])
                    ? order!.Order.Recipient : null))
                throw Damage();
        }
        foreach (var (actor, view) in state.Knowledge)
        {
            HashSet<string> known = [];
            foreach (var b in view.Balances)
                if (!known.Add(b.Item.Id) || !items.TryGetValue(b.Item.Id, out var item) ||
                    b.Item != item with { Spare = b.Item.Spare } || b.ObservedUs < 0 || b.ObservedUs > now() ||
                    b.Reserved < 0 || b.Stored < b.Reserved || b.Stored > item.Quantity ||
                    !scenario.Permissions.Any(p => p.Key == new PermissionKey(actor, PermissionKind.IssueStock,
                        item.Warehouse, Scope: item.Scope))) throw Damage();
            // Reports may lag physical custody, but cannot reference a different order.
            if (view.Requests.Any(r => !known.Contains(r.Order.Item) || Find(r.Order.Key) is not { } actual ||
                    actual.Order != r.Order || actual.Author != r.Author || r.ChangedUs > actual.ChangedUs) ||
                view.Destinations.Any(d => !known.Contains(d.Item))) throw Damage();
            knowledge.Add(actor, view);
        }
    }
}
