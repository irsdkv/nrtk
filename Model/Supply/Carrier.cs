namespace Nrtk;

public sealed partial record Catalog
{
    internal double CargoKg(StockItem item) => item.Spare is { } spare
        ? Source(spare.Model)?.Part.Profile.MassKg ?? 0 : item.UnitKg;
}

internal sealed partial class Supply
{
    internal sealed record Tank(string Part, Transform3? RemovedAt = null);
    internal sealed record FuelDelivery(StockRef Key, Tank[] Tanks)
    {
        public bool Accepts(string part) => Tanks.Any(t => t.Part == part && t.RemovedAt == null);
    }

    // A physical delivery can precede generator readiness. Keep only its actual
    // destinations here. The quantity and all changes in custody stay in Stock.
    private readonly Dictionary<StockRef, FuelDelivery> fuel = [];

    public void PartReplaced(BattleUnit owner, string part)
    {
        foreach (var delivery in fuel.Values)
        {
            if (stock.Find(delivery.Key)!.Order.Recipient != owner.Vehicle) continue;
            int index = Array.FindIndex(delivery.Tanks, t => t.Part == part && t.RemovedAt == null);
            if (index >= 0) delivery.Tanks[index] = new(part, owner.World(part));
        }
    }

    private bool TankHandover(StockOrder order, BattleUnit recipient, BattleUnit carrier, double reach, bool loading)
    {
        bool Near(Transform3 p) =>
            double.Hypot(carrier.Pose.Position.DistanceTo(new(p.X, p.Y)), carrier.Z - p.Z) <= reach;

        bool Reached(string part)
        {
            if (!Near(recipient.World(part))) return false;
            if (recipient.Design.OnBoard(part) || recipient.Design.Towed(part)) return Stopped(recipient);
            return recipient.PartsOnMap && !recipient.Mechanics.Loads().Any(load =>
                (load.First || load.Speed != 0) && recipient.Mechanics.Subtree(load.Root.Id).Any(p => p.Id == part));
        }

        // After a swap unspent fuel stays at the removal point. The replacement
        // cannot take it away or become a new recipient at the same socket.
        if (loading) return fuel[order.Key].Tanks.Any(t => t.RemovedAt is { } p ? Near(p) : Reached(t.Part));
        if (!recipient.Present || recipient.Payload.Destroyed(recipient.Design.Root.Id)) return false;
        var tanks = recipient.Design.Parts.Where(p => recipient.Equipment.HasTank(p) &&
            !recipient.Design.InCargo(p.Id) && Reached(p.Id)).Select(p => new Tank(p.Id)).ToArray();
        if (tanks.Length == 0) return false;
        fuel.Add(order.Key, new(order.Key, tanks));
        return true;
    }

    private void RestoreFuel(FuelDelivery[]? saved)
    {
        foreach (var d in saved ?? [])
        {
            if (d == null || stock.Find(d.Key) is not { } r || !fuel.TryAdd(d.Key, d) ||
                d.Tanks.Length == 0 || d.Tanks.Any(t => t == null || t.RemovedAt?.Finite() == false) ||
                d.Tanks.DistinctBy(t => t.Part).Count() != d.Tanks.Length ||
                stock.Item(r.Order.Item).Kind != StockKind.Fuel || Route(r.Order).Carrier == null)
                throw new InvalidDataException("Проверьте сохранённые сведения о передаче топлива.");
            var target = unit(r.Order.Recipient);
            if (d.Tanks.Any(t => !target.Design.Parts.Any(p => p.Id == t.Part && target.Equipment.HasTank(p))))
                throw new InvalidDataException("У получателя нет указанного бака.");
        }
        foreach (var r in stock.Requests)
        {
            bool delivered = stock.Item(r.Order.Item).Kind == StockKind.Fuel && Route(r.Order).Carrier != null &&
                r.Stage is StockStage.Arrived or StockStage.Ready or StockStage.Returning && !trips.ContainsKey(r.Order.Key);
            if (delivered != fuel.ContainsKey(r.Order.Key))
                throw new InvalidDataException($"Заявка «{r.Order.Id}» · этап не соответствует сохранённым местам передачи топлива.");
        }
    }

    // Until physical pickup the returning load still belongs at the recipient.
    public bool AwaitingPickup(string vehicle) => stock.Requests.Any(r => r.Order.Recipient == vehicle &&
        r.Stage == StockStage.Returning && Route(r.Order).Carrier != null && !trips.ContainsKey(r.Order.Key));

    private double Mass(StockRequest request) =>
        stock.Catalog.CargoKg(stock.Item(request.Order.Item)) * request.Remaining;

    private bool Overloaded(BattleUnit carrier, double additionalKg)
    {
        double mounted = scenario.Vehicles.Select(v => unit(v.Vehicle))
            .Where(u => u.Launch.Mount?.Carrier == carrier.Vehicle).Sum(u => u.Mass);
        return carrier.Design.LoadKg + additionalKg + mounted > carrier.Design.CapacityKg * (1 + 1e-12);
    }

    // The ledger owns the serial or quantity. Sum in ledger order, including on
    // resume, so that removing one parcel never rounds the remaining mass away.
    private void UpdateLoad(string vehicle)
    {
        var carrier = unit(vehicle);
        double kg = stock.Requests.Where(r => trips.TryGetValue(r.Order.Key, out var trip) &&
            trip.DueUs == null && Route(r.Order).Carrier?.Vehicle == vehicle).Sum(Mass);
        carrier.Assembly.Design = carrier.Design with { StockKg = kg };
    }

    private static bool Stopped(BattleUnit u) => u.Present && u.Target == null && u.Velocity == default &&
        !u.Contact.Falling && !u.Launch.Occupied && u.Flight is not ({ Airborne: true } or { Rolling: true }) &&
        !u.Payload.Destroyed(u.Design.Root.Id);

    // No movement is issued here. The appointed driver must take the vehicle
    // between the warehouse station and the recipient through normal controls.
    private bool TransferAllowed(StockRequest request, bool atWarehouse, bool loading)
    {
        var o = request.Order;
        if (Route(o).Carrier is not { } c) return true;
        var carrier = unit(c.Vehicle);
        bool nearStock = carrier.Pose.Position.DistanceTo(scenario.WarehousePoint(o.Warehouse)!.Value) <= c.ReachM;
        var recipient = unit(o.Recipient);
        bool byTank = !atWarehouse && stock.Item(o.Item).Kind == StockKind.Fuel;
        string? reason = null;
        if (atWarehouse && (!nearStock || !Stopped(carrier)))
            reason = "Ожидается остановка перевозчика у склада";
        else if (!atWarehouse && (nearStock || !Stopped(carrier) || !byTank && (!Stopped(recipient) ||
            double.Hypot(carrier.Pose.Position.DistanceTo(recipient.Pose.Position), carrier.Z - recipient.Z) > c.ReachM)))
            reason = byTank ? "Ожидается остановка перевозчика вне зоны склада" :
                "Ожидается остановка рядом с получателем вне зоны склада";
        else if (carrier.Unavailable(FunctionKind.Controller, carrier.Allocate()) != null)
            reason = "Для передачи нужен работающий контроллер перевозчика";
        else if (loading && Overloaded(carrier, Mass(request)))
            reason = "Недостаточно свободной грузоподъёмности перевозчика";
        else if (byTank && !TankHandover(o, recipient, carrier, c.ReachM, loading))
            reason = loading ? "Ожидается перевозчик у остатка топлива" : "Ожидается перевозчик у бака генератора";

        if (reason == null) return true;
        stock.Wait(o.Key, reason);
        return false;
    }
}
