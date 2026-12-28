namespace Nrtk;

public sealed partial record Catalog
{
    internal double CargoKg(StockItem item) => item.Spare is { } spare
        ? Source(spare.Model)?.Part.Profile.MassKg ?? 0 : item.UnitKg;
}

internal sealed partial class Supply
{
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
        string? reason = null;
        if (atWarehouse && (!nearStock || !Stopped(carrier)))
            reason = "Ожидается остановка перевозчика у склада";
        else if (!atWarehouse && (nearStock || !Stopped(carrier) || !Stopped(recipient) ||
            double.Hypot(carrier.Pose.Position.DistanceTo(recipient.Pose.Position), carrier.Z - recipient.Z) > c.ReachM))
            reason = "Ожидается остановка рядом с получателем вне зоны склада";
        else if (carrier.Unavailable(FunctionKind.Controller, carrier.Allocate()) != null)
            reason = "Для передачи нужен работающий контроллер перевозчика";
        else if (loading && Overloaded(carrier, Mass(request)))
            reason = "Недостаточно свободной грузоподъёмности перевозчика";

        if (reason == null) return true;
        stock.Wait(o.Key, reason);
        return false;
    }
}
