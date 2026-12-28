using System.Text.Json.Nodes;

namespace Nrtk;

static class SupplyChecks
{
    static string Read(string name) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Scenario", name));

    public static void Run()
    {
        var baseline = Scenario.Read<Scenario>(Read("pass.json"));
        var first = new StockOrder("1", "Склад", "Запас", "Атлас");
        var second = first with { Id = "2" };
        var scenario = baseline with
        {
            DurationUs = 11_000_000,
            Actors = [.. baseline.Actors.Select(a => a with { Charter = "Жди" })],
            Boards = [new("Север", "Склад", [], [])],
            Terminals = [new("стол", "", "", 4096, Addresses: ["Склад", "Альфа"],
                Station: new(new(25, 85, 1), "Север", new()))],
            Permissions = [new(new("Альфа", PermissionKind.IssueStock, "Склад", Scope: "тыл"))],
            Stock = [new("Запас", "Склад", "тыл", StockKind.Consumable, 2)],
            SupplyRoutes = [new("Склад", "Атлас", true, 1, 500_000, 2_000_000, 500_000)],
            Deliveries = [new(0, "Альфа", first), new(0, "Альфа", second),
                new(0, "Альфа", first with { Id = "3" }), new(1_500_000, "Альфа", first with { Cancel = true })]
        };
        using var battle = Episode.Load(Read("catalog.json"), Scenario.Write(scenario));
        Check.That(battle.Inventory.Balances.Single() is { Free: 0, Reserved: 2 } && battle.Trips.Length == 0,
            "The closed route must hold only real stock, without overbooking.");
        battle.Advance(2);
        Check.That(battle.Trips is [{ Stage: TripStage.Transit, DueUs: 3_000_000 }] &&
            battle.Inventory.Requests[1] is { Stage: StockStage.Reserved, Reason: not null },
            "Cancellation cannot teleport a load back to its source or release the route.");
        using var resumed = Episode.Resume(battle.Snapshot());
        battle.Advance(2);
        Check.That(battle.Trips is [{ Stage: TripStage.Returning, DueUs: 5_000_000 }] &&
            battle.Inventory.Balances.Single().Free == 0, "An issued load remains unavailable until it returns.");
        battle.RunToEnd();
        resumed.RunToEnd();
        Check.That(battle.Inventory.Requests is [{ Stage: StockStage.Returned, ChangedUs: 5_000_000 },
            { Stage: StockStage.Ready, ChangedUs: 7_500_000 }] && battle.Inventory.Balances.Single().Free == 1 &&
            battle.Events.SequenceEqual(resumed.Events) && battle.Inventory == resumed.Inventory,
            "The second load must wait for the return slot. Resume must preserve both timed legs and ledger.");
        var tech = first with { Item = "Техник" };
        var recall = scenario with
        {
            People = [new(tech.Item, "Север", false, true, 0, 0)],
            Stock = [new(tech.Item, tech.Warehouse, "тыл", StockKind.Person), .. scenario.Stock],
            Deliveries = [new(0, "Альфа", tech), new(3_000_000, "Альфа", second),
                new(4_000_000, "Альфа", tech with { Cancel = true })],
            Impacts = [new(tech.Warehouse, 4_500_000, baseline.Vehicles[0].Start.Position, 4, 1000, 1)]
        };
        using var queued = Episode.Load(Read("catalog.json"), Scenario.Write(recall));
        queued.Advance(4);
        Check.That(queued.People.Single() is { Vehicle: "Атлас", Reservation: "1" } &&
            queued.Trips.Single().Key == second.Key, "A recall cannot detach a technician while the route is full.");
        using var waiting = Episode.Resume(queued.Snapshot());
        queued.RunToEnd();
        waiting.RunToEnd();
        Check.That(queued.People.Single() is { LostUs: 4_500_000, InStock: false, Reservation: null } &&
            queued.Inventory.Requests[0] is { Stage: StockStage.Used, Remaining: 0 } &&
            queued.Inventory.Balances[0].Free == 0 && queued.Snapshot() == waiting.Snapshot(),
            "Losing the host before departure closes the recall without returning a person to stock.");

        var vehicle = first with { Item = "Резерв" };
        var backup = baseline.Vehicles[0] with { Vehicle = vehicle.Item, Side = "Север", Start = new(new(25, 85), 0) };
        var onboard = new ActorProfile("Север", "Борт", vehicle.Item, default, false, false, 1, true)
            { Addresses = [new("Связист")] };
        var equipment = scenario with
        {
            Actors = [.. scenario.Actors, onboard, onboard with { Actor = "Связист", Addresses = [] }],
            Vehicles = [.. baseline.Vehicles, backup],
            Goals = [baseline.Goals[0] with { Vehicles = ["Атлас"] }, baseline.Goals[1]],
            Stock = [new(vehicle.Item, "Склад", "тыл", StockKind.Equipment)],
            Impacts = [new(vehicle.Warehouse, 5_000_000, new(25, 86), 2, 3, 1)],
            Deliveries = [new(0, "Альфа", vehicle), new(4_000_000, "Альфа", vehicle with { Cancel = true }),
                new(6_500_000, "Альфа", vehicle with { Id = "2" })]
        };
        var local = new SupplyRoute("Склад", "Склад", false, 1, 1_000_000, 1_000_000);
        var shortcut = vehicle with { Recipient = local.Warehouse };
        var sameAddress = equipment with
        {
            SupplyRoutes = [local], Stock = [.. equipment.Stock, .. scenario.Stock], Deliveries = []
        };
        using var generic = Episode.Load(Read("catalog.json"), Scenario.Write(sameAddress));
        generic.RequestStock("Альфа", shortcut);
        Check.That(generic.Inventory.Requests.Length == 1, "Existing unrestricted routes retain their recipients.");
        var bench = sameAddress with { SupplyRoutes = [local with { WarehouseRepairOnly = true }] };
        using var limited = Episode.Load(Read("catalog.json"), Scenario.Write(bench));
        limited.RequestStock("Альфа", shortcut);
        limited.RequestStock("Альфа", second with { Recipient = local.Warehouse });
        Check.That(limited.Inventory.Requests.IsEmpty && limited.View("Альфа").Stock.Destinations.IsEmpty,
            "An internal repair handoff cannot deploy reserve equipment or move unrelated material.");
        try
        {
            using var invalid = Episode.Load(Read("catalog.json"), Scenario.Write(bench with
                { Deliveries = [new(0, "Альфа", shortcut)] }));
            throw new Exception("A scheduled equipment order must not bypass a repair-only route.");
        }
        catch (InvalidDataException e) when (e.Message.Contains("Нет маршрута")) { }

        using var machines = Episode.Load(Read("catalog.json"), Scenario.Write(equipment));
        Check.That(!machines.Machines.Any(m => m.Vehicle == vehicle.Item) && machines.Loose(vehicle.Item).Length == 0,
            "A stored unit and its authored generator cannot appear before actual arrival.");
        Check.That(machines.SendMail(onboard.Actor, "Связист", "До ввода") == null &&
            machines.View("Связист").Inbox.IsEmpty, "Stored controllers cannot exchange local mail.");
        machines.Advance(3);
        Check.That(machines.SendMail(onboard.Actor, "Связист", "На месте") != null &&
            machines.View("Связист").Inbox is [{ Text: "На месте" }], "The same actors can communicate on entry.");
        var generator = machines.Loose(vehicle.Item).Single();
        Check.That(Math.Abs(generator.Bottom(machines.Terrain) - machines.Terrain.HeightAt(generator.Center)) < 1e-9,
            "The reserve generator must stand on its own ground at the receiving gate.");
        long charge = machines.Machines.Single(m => m.Vehicle == vehicle.Item).EnergyUj;
        var power = machines.PartState(vehicle.Item, "generator");
        var hull = machines.PartState(vehicle.Item, "hull");
        machines.Advance(1);
        Check.That(!machines.Machines.Any(m => m.Vehicle == vehicle.Item) &&
            machines.Inventory.Balances.Single().Free == 0 && machines.Footprint(vehicle.Item).Length == 0 &&
            machines.Detached(vehicle.Item).Single().Body == generator,
            "Only the generator remains in the field while the carrier returns.");
        Check.That(machines.SendMail(onboard.Actor, "Связист", "В пути") == null &&
            machines.View("Связист").Inbox.Count == 1, "Withdrawal stops new dispatches but keeps earlier reports.");
        using var returning = Episode.Resume(machines.Snapshot());
        machines.Advance(2);
        Check.That(machines.PartState(vehicle.Item, "generator") == power with { Durability = power.Durability - 2.7 } &&
            machines.PartState(vehicle.Item, "hull") == hull && machines.Loose(vehicle.Item).Single() == generator,
            "An impact on the field reaches the original loose serial, not its absent carrier.");
        machines.Advance(3);
        returning.Advance(5);
        Check.That(machines.Snapshot() == returning.Snapshot() && machines.Loose(vehicle.Item).Single() == generator &&
            machines.Machines.Single(m => m.Vehicle == vehicle.Item).EnergyUj < charge,
            "Reissue must keep the same machine and the energy it actually spent.");

        var catalog = Scenario.Read<Catalog>(Read("catalog.json"));
        var model = catalog.Get(backup.BuildId, backup.Version);
        Reentry(model, equipment, backup);
        foreach (var at in new Transform3[] { new(0, 0, .2), new(0, 2, .2), new(0, -3, -.2) })
        {
            // Only the stored unit has the extra box, inside its hull, generator or the ground.
            var box = new Part("box", PartTemplates.Create(PartKind.Cargo), null, null, at);
            var crowded = model with { Id = "Тесный", Design = model.Design with { Parts = [.. model.Design.Parts, box] } };
            var blocked = equipment with { Vehicles = [.. baseline.Vehicles, backup with { BuildId = crowded.Id }] };
            using var gate = Episode.Load(Scenario.Write(new Catalog(2, [model, crowded])), Scenario.Write(blocked));
            gate.Advance(3);
            Check.That(!gate.Machines.Any(m => m.Vehicle == backup.Vehicle) &&
                gate.Inventory.Requests is [{ Stage: StockStage.Transit, Reason: "Место прибытия занято" }],
                "A reserve cannot enter with an overlapping or buried load.");
            using var saved = Episode.Resume(gate.Snapshot());
            gate.Advance(1);
            saved.Advance(1);
            Check.That(saved.Snapshot() == gate.Snapshot() && saved.Trips is [{ Stage: TripStage.Returning }],
                "A blocked arrival still holds the trip across save and cancellation.");
            gate.Advance(2);
            Check.That(gate.Inventory.Requests.Single().Stage == StockStage.Returned &&
                gate.Detached(backup.Vehicle).Length == 0, "A diverted trip cannot leave equipment on the map.");
        }

        var supplier = new ActorProfile("Север", "Снабженец", "", default, false, false, 1, false)
            { Role = ActorRole.Supply, Addresses = [new("Альфа")] };
        var request = scenario with
        {
            Actors = [baseline.Actors[0] with { Addresses = [new(supplier.Actor)], Charter = "Запроси Снабженец" },
                baseline.Actors[1], supplier],
            Permissions = [new(new(supplier.Actor, PermissionKind.IssueStock, "Склад", Scope: "тыл"))],
            Terminals = [scenario.Terminals[0] with { Addresses = ["Склад", "Альфа", supplier.Actor] }],
            Deliveries = []
        };
        using var granted = Episode.Load(Read("catalog.json"), Scenario.Write(request));
        using var denied = Episode.Load(Read("catalog.json"), Scenario.Write(request with { Permissions = [] }));
        granted.RunToEnd();
        denied.RunToEnd();
        Check.That(granted.Inventory.Requests is [{ Author: "Снабженец", Stage: StockStage.Ready }] &&
            granted.View("Альфа").Stock.Balances.IsEmpty && denied.Inventory.Requests.IsEmpty &&
            denied.View("Альфа").Inbox.Any(m => m.Text == "Нет права на выдачу запасов"),
            "A delivered request authorises no stock by itself. Only the supplier may issue once through the warehouse.");

        var build = Scenario.Read<Catalog>(Read("catalog.json")).Builds[0];
        StockItem Battery(string id, double health, long outage = 0) =>
            new(id, first.Warehouse, "тыл", StockKind.Battery,
                Spare: new(id, WorkOrder.Model(build, "battery"), health, OutageUntilUs: outage));
        using var choice = Episode.Load(Read("catalog.json"), Scenario.Write(request with
        {
            Stock = [Battery("Сломана", 0), Battery("Отказ", 5, request.DurationUs), Battery("Исправна", 5)]
        }));
        choice.Advance(7);
        Check.That(choice.Inventory.Requests is [{ Order.Item: "Исправна" }],
            "The supplier skips broken or temporarily unavailable spares when filling a general request.");
        choice.RequestStock(supplier.Actor, first with { Item = "Сломана" });
        choice.RunToEnd();
        Check.That(choice.Inventory.Requests is [{ Order.Item: "Исправна" }, { Order.Item: "Сломана" }],
            "The warehouse must honor an explicit choice of item without substituting another spare.");
    }

    private static void Reentry(Build model, Scenario equipment, Placement backup)
    {
        // Isolate the gate from the return policy. Start with an actual
        // departed reserve and put its removable crate in the saved field.
        var crate = new Part("crate", PartTemplates.Create(PartKind.Cargo), "hull", "deck", default, Cargo: true);
        var carrier = model with { Id = "Транспорт", Design = model.Design with { Parts = [.. model.Design.Parts, crate] } };
        var setup = equipment with
        {
            Vehicles = [.. equipment.Vehicles[..^1], backup with { BuildId = carrier.Id }],
            Impacts = []
        };
        string id = backup.Vehicle;
        using var run = Episode.Load(Scenario.Write(new Catalog(2, [model, carrier])), Scenario.Write(setup));
        run.Advance(4);
        var serial = run.PartState(id, crate.Id).Serial;
        var state = JsonNode.Parse(run.Snapshot())!;
        var unit = state["Units"]!.AsArray()[^1]!;
        var box = unit["Parts"]!.AsArray()[^1]!;
        box["Parent"] = box["Mount"] = null;
        box["Cargo"] = false;
        foreach (bool blocked in new[] { false, true })
        {
            var center = blocked ? backup.Start.Position : new Point(35, 80);
            var world = new Transform3(center.X, center.Y, run.Terrain.HeightAt(center) + crate.Profile.HeightM / 2);
            // In the clear case the previous support has just moved away.
            var start = blocked ? world : world with { Z = world.Z + 3 };
            box["Local"] = System.Text.Json.JsonSerializer.SerializeToNode(start);
            unit["Mechanics"]!["AboveGround"] = blocked ? null : new JsonObject { [crate.Id] = 0 };
            using var resumed = Episode.Resume(state.ToJsonString());
            resumed.Advance(1);
            var body = resumed.Detached(id).Single(p => p.Id == crate.Id).Body;
            Check.That(body.Center == center && Math.Abs(body.BaseZ!.Value - run.Terrain.HeightAt(center)) < 1e-7,
                "Unsupported equipment settles while its carrier is outside the field.");
            resumed.Advance(4);
            Check.That(resumed.Detached(id).Single(p => p.Id == crate.Id).Body == body &&
                resumed.PartState(id, crate.Id).Serial == serial &&
                resumed.Machines.Any(m => m.Vehicle == id) == !blocked &&
                (resumed.Inventory.Requests.Last().Reason == "Место прибытия занято") == blocked,
                "The same crate stays at its actual pose and can obstruct its own carrier's return.");
        }
    }
}
