namespace Nrtk;

internal sealed record DepartureBlock(string Reason, string? Connections = null);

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
        if (!CanPlace(u, pose))
            return "Место прибытия занято";

        u.Pose = pose;
        u.Z = GroundMotion.StandingHeight(pose, Terrain, u.Design);
        u.Path = new(u.Position, u.Position, default, default, 0);
        u.Present = true;
        RecordCommandIntroduction(vehicle);
        u.LeftLoose = false;
        units = roster.Where(v => v.Present).ToArray();
        ProcessHazards();
        return null;
    }

    private void SetReady(string vehicle, bool ready)
    {
        var unit = Unit(vehicle);
        bool wasReady = unit.Ready;
        unit.Ready = ready;
        if (ready && !wasReady) RefreshCommandVehicleAuthority(vehicle);
    }

    private DepartureBlock? TryLeave(string vehicle, string? approved)
    {
        var u = Unit(vehicle);
        if (ProtectedFromWithdrawal(u))
            return new("Учитываемую уцелевшую платформу обороны нельзя вывести с поля на склад");
        if (u.Velocity != default || u.Contact.Falling || u.Target != null ||
            u.Flight is { Airborne: true } or { Rolling: true } || u.Launch.Occupied ||
            units.Any(v => v.Launch.Mount?.Carrier == vehicle))
            return new("Остановите машину и освободите крепления");
        if (u.Mechanics.Capture().Active != null || u.Payload.BusyUntilUs > NowUs ||
            terminals.Inspect(vehicle).Any(n => n.RemainingUs > 0) ||
            controls.Preparations.Any(p => p.Request.Vehicle == vehicle) ||
            staff.View().Any(p => p.Vehicle == vehicle && p.LostUs == null))
            return new("Машина занята или на ней есть люди");
        if (u.Design.Parts.Any(p => u.Design.Towed(p.Id))) return new("Освободите буксир");
        if (supply.AwaitingPickup(vehicle)) return new("Дождитесь передачи возвращаемого запаса перевозчику");

        var crossing = u.Design.Connections.Where(c => u.Design.OnBoard(c.From) != u.Design.OnBoard(c.To)).ToArray();
        if (crossing.Length != 0)
        {
            // Every live connection belongs to the pinned build. A line name alone can cover
            // multiple services, including links entirely between parts left in the field.
            string links = string.Join(",", crossing.Select(c => Array.IndexOf(u.Build.Design.Connections, c)));
            var names = crossing.Select(c => u.Design.Get(u.Design.OnBoard(c.From) ? c.To : c.From).Profile.Name).Distinct();
            string parts = string.Join(", ", names);
            if (approved != links) return new($"К машине подключены оставленные на месте части — {parts}", links);
            u.Assembly.Design = u.Design with { Connections = [.. u.Design.Connections.Except(crossing)] };
            journal.Add(NowUs, "stock-disconnect", vehicle, $"При отправке на склад отключены части — {parts}");
        }
        else if (approved != null) return new("Подключения изменились. Запросите учёт");

        u.Contact = new();
        u.Intercepts.Clear();
        u.Impacts.Clear();
        u.LeftLoose = u.Mechanics.LooseParts.Any();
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
            if (u.LeftLoose && (present || !u.Mechanics.LooseParts.Any() ||
                !stock.Requests.Any(r => r.Order.Item == u.Vehicle && r.Stage is StockStage.Returning or StockStage.Returned)))
                throw new InvalidDataException($"Проверьте оставленные на местности части «{u.Vehicle}».");
            if (u.Present != present || !present && u.Ready ||
                present && request?.ServiceStage != StockStage.Returning &&
                    u.Ready != (!reserve || request?.ServiceStage == StockStage.Ready) ||
                !present && (u.Contact.Falling || u.Launch.Occupied || u.Flight?.Airborne == true ||
                    staff.View().Any(p => p.Vehicle == u.Vehicle && p.LostUs == null)))
                throw new InvalidDataException($"Проверьте размещение и готовность машины «{u.Vehicle}».");
        }
    }
}
