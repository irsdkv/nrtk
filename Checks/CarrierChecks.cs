namespace Nrtk;

static class CarrierChecks
{
    private sealed class Driver : IActorProgram
    {
        public ValueTask<ProgramReply> DecideAsync(ProgramCall call, CancellationToken token)
        {
            Request? move = call.Id.Cycle switch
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
    }
}
