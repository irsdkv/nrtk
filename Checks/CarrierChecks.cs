namespace Nrtk;

static class CarrierChecks
{
    private sealed class Driver(Func<long, Request?>? orders = null) : IActorProgram
    {
        public ValueTask<ProgramReply> DecideAsync(ProgramCall call, CancellationToken token)
        {
            Request? move = orders != null ? orders(call.Id.Cycle) : call.Id.Cycle switch
            {
                2 => new(FunctionKind.Drive, new(31, 85)),
                13 => new(FunctionKind.Drive, new(21, 85)) { Ground = GroundOrder.Reverse },
                _ => null
            };
            return new(new ProgramReply(move == null ? [] : [new() { Command = move }], "Рейс"));
        }
    }

    public static void Run()
    {
        const string depot = "Склад", vehicle = "Атлас", target = "Пост", driver = "Альфа", side = "Север";
        const long second = 1_000_000;
        string Read(string name) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Scenario", name));
        var basis = Scenario.Read<Scenario>(Read("pass.json"));
        var build = Scenario.Read<Catalog>(Read("catalog.json")).Get("Гранит", 1);
        build = build with { Design = build.Design with
        {
            Connections = [.. build.Design.Connections.Select(c => c.To == "drive" && c.Service == Service.Power
                ? c with { Line = "drive" } : c)]
        } };
        var first = new StockOrder("1", depot, "А", target);
        var secondPack = first with { Id = "2", Item = "Б" };
        var kit = new StockOrder("3", depot, "Материал", target, 2);
        StockItem Pack(string id) => new(id, depot, "запас", StockKind.Battery,
            Spare: new("серия-" + id, WorkOrder.Model(build, "battery"), 9, 1_000_000_000));
        var pilot = basis.Actors[0] with { Local = true, Program = new("driver", "1", External: true) };
        var plan = basis with
        {
            DurationUs = 22 * second,
            Vehicles = [basis.Vehicles[0] with { Start = new(new(21, 85), 0) }, basis.Vehicles[1],
                new(target, build.Id, build.Version, new(new(34, 85), 0))
                    { Side = side, Conditions = [new("battery", 0, EnergyUj: 123), new("camera", 0)] }],
            Actors = [pilot, basis.Actors[1] with { Local = true, Charter = "Жди" }],
            Goals = [basis.Goals[0] with { Vehicles = [vehicle] }, basis.Goals[1]],
            Boards = [new(side, depot, [], [])],
            Terminals = [new(depot, "", "", 4096, Addresses: [depot], Station: new(new(21, 85, 1), side, new())),
                new(vehicle, vehicle, "radio", 4096, Addresses: [vehicle, driver]),
                new("Вега", "Вега", "radio", 4096, Addresses: ["Вега", "Бета"])],
            Permissions = [new(new(driver, PermissionKind.IssueStock, depot, Scope: "запас"))],
            People = [new("Мастер", side, false, true, 0, 0)],
            WorkSites = [new("Участок", side, 1)],
            WorkOrders = [new("Замена", "Участок", target, "battery", WorkKind.Replace, second, first.Item),
                new("Ремонт", "Участок", target, "camera", WorkKind.Repair, second, kit.Item)],
            Stock = [Pack(first.Item), Pack(secondPack.Item),
                new(kit.Item, depot, "запас", StockKind.Consumable, 3) { UnitKg = 1 }],
            SupplyRoutes = [new(depot, target, false, 3, second, second, Carrier: new(vehicle, 3.5))],
            Deliveries = [new(0, driver, first), new(0, driver, secondPack), new(0, driver, kit),
                new(4 * second, driver, secondPack with { Cancel = true }),
                new(11 * second, driver, kit with { Cancel = true })]
        };
        Episode Start(Scenario scenario, string? save = null)
        {
            var run = save == null ? Episode.Load(Scenario.Write(new Catalog(2, [build])), Scenario.Write(scenario))
                : Episode.Resume(save);
            run.Bind(driver, new Driver());
            return run;
        }
        double Load(Episode e) => e.Inspect(vehicle).Design.LoadKg - build.Design.LoadKg;
        using var full = Start(plan);
        using var preparing = Start(plan, full.Snapshot());
        using var empty = Start(plan with { Deliveries = [] });
        full.Advance(4);
        empty.Advance(4);
        Check.That(Load(full) == 10 && full.Trips.All(t => t.DueUs == null) &&
            full.Trips.Single(t => t.Key == secondPack.Key).Stage == TripStage.Returning &&
            full.Inventory.Balances[1].Free == 0 && full.Jobs.Length == 0 &&
            full.Machines[0].Pose.Position.X > 21 && full.Machines[0].Pose.Position.X < empty.Machines[0].Pose.Position.X,
            "Two distinct batteries plus exactly two units load the drive. A recall en route leaves the parcel aboard.");
        using var moving = Start(plan, full.Snapshot());
        Check.That(Load(moving) == 10, "Continuation must recover all cargo mass once.");
        using var stranded = Start(plan, full.Snapshot());
        stranded.CutLine(vehicle, "drive");
        stranded.RunToEnd();
        Check.That(stranded.Machines[0].Pose == full.Machines[0].Pose && Load(stranded) == 10 &&
            stranded.Jobs.Length == 0 && stranded.Inventory.Balances[1].Free == 0,
            "Loss of drive power strands both outbound and recalled parcels on the same carrier.");
        full.Advance(8);
        empty.Advance(8);
        Check.That(full.Machines[0].Pose == empty.Machines[0].Pose && full.Machines[0].EnergyUj < empty.Machines[0].EnergyUj,
            "At the same stop the loaded trip has consumed more energy over the same distance.");
        Check.That(full.PartState(target, "battery").Serial == "серия-А" &&
            full.Inventory.Balances[0].Item.Spare is { Serial: "Пост/battery", EnergyUj: 123, Durability: 0 } &&
            full.Inventory.Balances[1].Item.Spare!.Serial == "серия-Б" &&
            full.Inventory.Balances[2].Free == 1 && full.Inventory.Requests[2].Remaining == 1 &&
            full.Trips.All(t => t.Stage == TripStage.Returning) && Load(full) == 9,
            "Return the removed battery, the recalled one and only the unspent material after servicing.");
        using var back = Start(plan, full.Snapshot());
        foreach (var e in new[] { full, preparing, moving, back }) e.RunToEnd();
        Check.That(Load(full) == 0 && full.Trips.Length == 0 && full.Inventory.Balances[2].Free == 2 &&
            full.Inventory.Requests.All(r => r.Stage == StockStage.Returned) &&
            new[] { preparing, moving, back }.All(e => e.Snapshot() == full.Snapshot() && Load(e) == 0),
            "Only the actual stop back at the warehouse releases the remaining quantities, identically after resume.");

        using var denied = Start(plan with { Actors = [pilot with { CanDrive = false }, plan.Actors[1]] });
        denied.RunToEnd();
        Check.That(denied.Machines[0].Pose.Position.X == 21 && denied.Jobs.Length == 0 &&
            denied.Inventory.Requests[0].Stage == StockStage.Transit,
            "Elapsed time and a warehouse grant cannot drive a carrier.");
        using var excess = Start(plan with { Stock = [plan.Stock[0], plan.Stock[1], plan.Stock[2] with { UnitKg = 2 }] });
        excess.Advance(2);
        Check.That(Load(excess) == 8 && excess.Inventory.Requests[2].Stage == StockStage.Preparing &&
            excess.Inventory.Balances[2] is { Stored: 3, Reserved: 2 },
            "An overloaded pickup must keep the whole request on the shelf.");
        using var absent = Start(plan with { Terminals = [plan.Terminals[0] with
            { Station = plan.Terminals[0].Station! with { Position = new(60, 85, 1) } }, .. plan.Terminals.Skip(1)] });
        absent.RunToEnd();
        Check.That(Load(absent) == 0 && absent.Inventory.Balances[0].Reserved == 1 && absent.Jobs.Length == 0,
            "A visit to the recipient without a pickup cannot move stock.");
        using var rejected = Start(plan with { Vehicles = [plan.Vehicles[0], plan.Vehicles[1],
            plan.Vehicles[2] with { Conditions = [new("hull", 0)] }] });
        rejected.Advance(10);
        Check.That(rejected.Machines[0].Pose.Position.X == 31 && Load(rejected) == 10 &&
            rejected.Inventory.Requests[0].Stage == StockStage.Transit && rejected.Jobs.Length == 0,
            "A destroyed recipient cannot accept cargo even after the carrier has arrived.");

        var reserve = new StockOrder("Ввод", depot, target, vehicle);
        using var pickup = Start(plan with
        {
            Stock = [.. plan.Stock, new(target, depot, "запас", StockKind.Equipment)],
            SupplyRoutes = [.. plan.SupplyRoutes, new(depot, vehicle, true, 1, second, second)],
            Deliveries = [new(0, driver, reserve), new(0, driver, kit), new(15 * second, driver, kit with { Cancel = true }),
                new(15 * second, driver, reserve with { Cancel = true })]
        });
        pickup.Advance(18);
        Check.That(pickup.Inventory.Requests is [{ ReturnFrom: StockStage.Ready },
                { Stage: StockStage.Returning, Remaining: 1 }] && pickup.Trips.Length == 0 &&
            pickup.Machines.Any(m => m.Vehicle == target) && Load(pickup) == 0,
            "The driver left before pickup. The recipient must wait with the uncollected material.");

        var aircraft = build with
        {
            Id = "Борт", Flight = FlightProfile.Heavy, Launch = new(Release: true),
            Design = build.Design with { Parts = [.. build.Design.Parts.Where(p => build.Design.OnBoard(p.Id))] }
        };
        var mounted = plan with { Vehicles = [.. plan.Vehicles,
            new("Борт", aircraft.Id, 1, plan.Vehicles[0].Start)
                { Side = side, Mount = new(vehicle, new(0, 0, 2), 35, 3) }] };
        var chassis = build with { Design = build.Design with { CapacityKg = 45 } };
        using var coupled = Episode.Load(Scenario.Write(new Catalog(2, [chassis, aircraft])), Scenario.Write(mounted));
        coupled.Bind(driver, new Driver());
        coupled.Advance(1);
        Check.That(Load(coupled) == 4 && coupled.Inventory.Requests[1].Stage == StockStage.Preparing,
            "A mounted aircraft leaves only five kilograms for supplies, so only one battery can be picked up.");

        var fuel = new StockOrder("Бак", depot, "Топливо", target, 10);
        var station = plan.Vehicles[2] with { Start = new(new(54, 85), 0), Conditions = [new("generator", FuelMl: 0)] };
        var tanker = plan with
        {
            Vehicles = [plan.Vehicles[0], plan.Vehicles[1], station],
            Actors = [pilot, pilot with { Actor = "Пилот", Vehicle = target, CanUsePayload = false }, plan.Actors[1]],
            Terminals = [.. plan.Terminals, new(target, target, "radio", 4096, Addresses: [target, "Пилот"])],
            WorkOrders = [],
            Stock = [new(fuel.Item, depot, "запас", StockKind.Fuel, 20) { UnitKg = .001 }],
            Deliveries = [new(0, driver, fuel)]
        };
        decimal Fuel(Episode e, string id = "generator") => e.Inspect(target).Sources.Single(s => s.Id == id).FuelMl;
        using var distant = Start(tanker);
        distant.Bind("Пилот", new Driver(n => n == 1 ? new(FunctionKind.Drive, new(34, 85)) { Ground = GroundOrder.Reverse } : null));
        distant.Advance(8);
        var truck = distant.Machines[0].Pose.Position;
        Check.That(truck.DistanceTo(distant.Machines.Single(m => m.Vehicle == target).Pose.Position) == 3 &&
            truck.DistanceTo(distant.Detached(target).Single().Body.Center) > 23 && Fuel(distant) == 0 &&
            distant.Inventory.Requests.Single().Stage == StockStage.Transit && Load(distant) > 0,
            "Stopping near a chassis must not refill the generator it left 23 m away.");

        Episode Deliver(Build model, Scenario s, string? save = null)
        {
            var run = save == null ? Episode.Load(Scenario.Write(new Catalog(2, [build, model])), Scenario.Write(s))
                : Episode.Resume(save);
            run.Bind(driver, new Driver());
            run.Bind("Пилот", new Driver(n => n == 9 ? new(FunctionKind.Drive, new(44, 85)) : null));
            return run;
        }
        var generator = build.Design.Get("generator");
        var bank = build with
        {
            Id = "Баки",
            Design = build.Design with { Parts = [.. build.Design.Parts,
                generator with { Id = "near1", Local = new(-23, -2, .3) },
                generator with { Id = "near2", Local = new(-21, -2, .3) }] }
        };
        var multi = tanker with { Vehicles = [plan.Vehicles[0], plan.Vehicles[1],
            station with { BuildId = bank.Id, Conditions = [.. station.Conditions, new("near1", FuelMl: 15), new("near2", FuelMl: 0)] }] };
        using var off = Deliver(bank, multi);
        off.SetExternalPower(target, false);
        off.Advance(8);
        Check.That(off.Inventory.Requests.Single().Stage == StockStage.Arrived && Load(off) == 0 &&
            Fuel(off, "near1") == 15 && Fuel(off, "near2") == 0,
            "A physical delivery to nearby detached tanks releases the truck before the generators can accept fuel.");
        var missing = System.Text.Json.Nodes.JsonNode.Parse(off.Snapshot())!;
        missing["Supply"]!.AsObject().Remove("Fuel");
        try
        {
            using var invalid = Episode.Resume(missing.ToJsonString());
            throw new InvalidOperationException("Cannot infer a pending physical fuel delivery from current positions.");
        }
        catch (InvalidDataException e) when (e.Message.Contains("местам передачи топлива")) { }
        using var deferred = Deliver(bank, multi, off.Snapshot());
        foreach (var e in new[] { off, deferred })
        {
            e.Advance(11);
            e.SetExternalPower(target, true);
        }
        Check.That(Fuel(off) == 0 && Fuel(off, "near1") == 20 && Fuel(off, "near2") == 5 &&
            off.Inventory.Requests.Single().Stage == StockStage.Used && off.Snapshot() == deferred.Snapshot(),
            "After the truck leaves, only the reached tanks refill in part order, identically after a checkpoint.");

        var limited = multi with
        {
            Vehicles = [plan.Vehicles[0], plan.Vehicles[1], multi.Vehicles[2] with
                { Conditions = [.. station.Conditions, new("near1", FuelMl: 15), new("near2", FuelMl: 19)] }],
            Deliveries = [.. multi.Deliveries, new(11 * second, driver, fuel with { Cancel = true })]
        };
        using var partial = Deliver(bank, limited);
        partial.Advance(10);
        Check.That(Fuel(partial) == 0 && partial.Inventory.Requests.Single() is { Stage: StockStage.Ready, Remaining: 4 },
            "Six ml fit in the two reached tanks. A third empty tank outside the radius cannot absorb the rest.");
        using var collected = Deliver(bank, limited, partial.Snapshot());
        collected.RunToEnd();
        Check.That(collected.Inventory.Requests.Single().Stage == StockStage.Returned &&
            collected.Inventory.Balances.Single().Free == 14 && Fuel(collected) == 0,
            "The four unused ml can be collected at the reached tanks and credited only on return.");

        var mountedTank = build with { Id = "Бак на борту",
            Design = build.Design.Move("generator", "hull", "deck", default) };
        var exchange = new StockOrder("Смена", depot, "Новый", target);
        var swap = tanker with
        {
            Vehicles = [plan.Vehicles[0], plan.Vehicles[1],
                station with { BuildId = mountedTank.Id, Start = new(new(34, 85), 0) }],
            Stock = [.. tanker.Stock, new(exchange.Item, depot, "запас", StockKind.Module,
                Spare: new(exchange.Item, WorkOrder.Model(mountedTank, "generator"), 12))],
            WorkOrders = [new("Смена", "Участок", target, "generator", WorkKind.Replace, second, exchange.Item)],
            Deliveries = [.. tanker.Deliveries, new(0, driver, exchange),
                new(11 * second, driver, fuel with { Cancel = true })]
        };
        using var replaced = Deliver(mountedTank, swap);
        replaced.SetExternalPower(target, false);
        replaced.Advance(9);
        Check.That(replaced.PartState(target, "generator").Serial == exchange.Item &&
            replaced.Inventory.Requests[0].Stage == StockStage.Arrived, "Swap the tank while its fuel is waiting.");
        using var restored = Deliver(mountedTank, swap, replaced.Snapshot());
        foreach (var e in new[] { replaced, restored })
        {
            e.SetExternalPower(target, true);
            e.RunToEnd();
        }
        Check.That(Fuel(restored) == 0 && restored.Machines.Single(m => m.Vehicle == target).Pose.Position.X == 44 &&
            restored.Inventory.Balances[0].Free == 20 && restored.Inventory.Requests[0].Stage == StockStage.Returned &&
            replaced.Snapshot() == restored.Snapshot(),
            "Pending fuel is recovered at the exchange point. A replacement moving away cannot take it.");
    }
}
