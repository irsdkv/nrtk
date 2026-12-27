namespace Nrtk;

public sealed partial class Episode
{
    private void AdvanceSupply()
    {
        // A completion can free a slot or release a serviced unit at this instant.
        supply.Advance(works.Arrive);
        works.Advance();
        supply.Advance(works.Arrive);
    }

    private string? TryEnter(string vehicle)
    {
        var u = Unit(vehicle);
        var pose = Scenario.Vehicles.Single(v => v.Vehicle == vehicle).Start;
        var other = OtherBodies(u);
        if (!GroundMotion.CanStand(pose, Terrain, u.Design, other) ||
            u.Mechanics.LooseBodies.Any(b => !Terrain.CanStand(b, other)))
            return "Место прибытия занято";

        u.Pose = pose;
        u.Z = Terrain.HeightAt(pose.Position);
        u.Path = new(u.Position, u.Position, default, default, 0);
        u.Present = true;
        units = roster.Where(v => v.Present).ToArray();
        ProcessHazards();
        return null;
    }

    private void SetReady(string vehicle, bool ready) => Unit(vehicle).Ready = ready;

    private string? TryLeave(string vehicle)
    {
        var u = Unit(vehicle);
        if (u.Velocity != default || u.Contact.Falling || u.Target != null ||
            u.Flight is { Airborne: true } or { Rolling: true } || u.Launch.Occupied ||
            units.Any(v => v.Launch.Mount?.Carrier == vehicle))
            return "Остановите машину и освободите крепления";
        if (u.Mechanics.Capture().Active != null || u.Payload.BusyUntilUs > NowUs ||
            terminals.Inspect(vehicle).Any(n => n.RemainingUs > 0) ||
            controls.Preparations.Any(p => p.Request.Vehicle == vehicle) ||
            staff.View().Any(p => p.Vehicle == vehicle && p.LostUs == null))
            return "Машина занята или на ней есть люди";
        if (u.Design.Parts.Any(p => u.Design.Towed(p.Id) ||
            u.Build.Design.OnBoard(p.Id) && !u.Design.OnBoard(p.Id)))
            return "Соберите отсоединённые части и освободите буксир";

        u.Contact = new();
        u.Intercepts.Clear();
        u.Ready = u.Present = false;
        units = roster.Where(v => v.Present).ToArray();
        return null;
    }

    private void ValidatePresence()
    {
        foreach (var u in roster)
        {
            bool reserve = Scenario.Stock.Any(i => i.Kind == StockKind.Equipment && i.Id == u.Vehicle);
            var request = stock.Requests.LastOrDefault(r => r.Order.Item == u.Vehicle &&
                r.Stage is StockStage.Arrived or StockStage.Ready or StockStage.Returning);
            bool present = !reserve || request != null && !Trips.Any(t => t.Key == request.Order.Key);
            if (u.Present != present || !present && u.Ready ||
                present && request?.Stage != StockStage.Returning && u.Ready != (!reserve || request?.Stage == StockStage.Ready) ||
                !present && (u.Contact.Falling || u.Launch.Occupied || u.Flight?.Airborne == true ||
                    staff.View().Any(p => p.Vehicle == u.Vehicle && p.LostUs == null)))
                throw new InvalidDataException($"Проверьте размещение и готовность машины «{u.Vehicle}».");
        }
    }
}
