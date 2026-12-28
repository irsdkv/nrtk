namespace Nrtk;

static class WorkChecks
{
    public static void Run()
    {
        const string v = "Атлас", other = "Гараж", board = "Склад", side = "Север", actor = "Альфа";
        const string battery = "battery", kit = "Комплект", replacement = "Запас", site = "Пост";
        const long second = 1_000_000;
        string Read(string name) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Scenario", name));
        var catalog = Read("catalog.json");
        var build = Scenario.Read<Catalog>(catalog).Builds[0];
        var s = Scenario.Read<Scenario>(Read("pass.json"));
        var spare = new Spare("Смена", WorkOrder.Model(build, battery), 9, 1_000_000_000.75m);
        var request = new StockOrder("2", board, replacement, other);
        s = s with
        {
            DurationUs = 12 * second,
            Vehicles = [s.Vehicles[0] with { Conditions = [new("camera", 0)] }, s.Vehicles[1],
                new(other, build.Id, build.Version, new(new(32, 85), 0))
                    { Side = side, Conditions = [new(battery, 0, EnergyUj: 20_000_000.25m)] }],
            Goals = [s.Goals[0] with { Vehicles = [v] }, s.Goals[1]],
            People = [new("Мастер", side, false, true, 0, 0)],
            WorkSites = [new(site, side, 2)],
            WorkOrders = [new("Осмотр", site, v, "camera", WorkKind.Inspect, second),
                new("Ремонт", site, v, "camera", WorkKind.Repair, 2 * second, kit),
                new("Обмен", site, other, battery, WorkKind.Replace, 2 * second, replacement)],
            Actors = [.. s.Actors.Select(a => a with { Local = true, CanDrive = false, CanUsePayload = false })],
            Terminals = [new(v, v, "radio", 4096, Addresses: [v, actor, board]),
                new("Вега", "Вега", "radio", 4096, Addresses: ["Вега", "Бета"]),
                new(other, other, "radio", 4096, Addresses: [other])],
            Boards = [new(side, board, [], [])],
            Permissions = [new(new(actor, PermissionKind.IssueStock, board, Scope: "запас"))],
            Stock = [new(kit, board, "запас", StockKind.Consumable),
                new(replacement, board, "запас", StockKind.Battery, Spare: spare)],
            SupplyRoutes = [new(board, v, true, 1, second, second), new(board, other, true, 1, second, second)],
            Deliveries = [new(0, actor, new("1", board, kit, v)), new(0, actor, request)]
        };
        var manual = s with { Deliveries = [s.Deliveries[0]] };
        using var battle = Episode.Load(catalog, Scenario.Write(manual));
        Check.That(battle.View(actor).Stock.Balances.Length == 2 && battle.ReadStock(actor, board, "запас") == null &&
            battle.View(actor).Stock.Last?.ReceivedUs == 0 && battle.RequestStock(actor, request) == null &&
            battle.View(actor).Stock.Last is { Id: "2", ReceivedUs: 0 } && battle.Inventory.Requests.Length == 2 &&
            !battle.Events.Any(e => e.Kind == "queued"),
            "A powered onboard warehouse must accept and answer a local request without radio loopback.");
        var old = battle.PartState(other, battery);
        var serial = battle.PartState(v, "camera").Serial;
        battle.Advance(3);
        Check.That(battle.Jobs is [{ Stage: WorkStage.Waiting }, { Stage: WorkStage.Working },
            { Stage: WorkStage.Waiting, Reason: "Нет свободного техника на время работы" }] &&
            battle.Inventory.Requests.All(r => r.Stage == StockStage.Arrived) &&
            !battle.Machines.Single(m => m.Vehicle == other).Camera,
            "A failed inspection yields to the repair. Delivery alone cannot bypass a busy worker.");
        using var resumed = Episode.Resume(battle.Snapshot());
        battle.RunToEnd();
        resumed.RunToEnd();
        Check.That(resumed.Jobs.SequenceEqual(battle.Jobs) && resumed.Jobs.All(j => j.Stage == WorkStage.Completed) &&
            resumed.Events.SequenceEqual(battle.Events), "Resume preserves work timing and the exact event sequence.");
        Check.That(resumed.PartState(v, "camera").Serial == serial &&
            resumed.PartState(v, "camera").Durability == build.Design.Get("camera").Profile.Resistance.Durability &&
            resumed.Inventory.Requests.Single(r => r.Order.Item == kit) is { Stage: StockStage.Used, Remaining: 0 },
            "Repair keeps the same part and consumes the delivered material only once.");
        using var settled = Episode.Resume(resumed.Snapshot());
        Check.That(settled.Inventory.Requests.Single(r => r.Order.Item == replacement).Stage == StockStage.Returned &&
            settled.Inventory.Balances.Single(b => b.Item.Id == replacement).Item.Spare == old &&
            settled.PartState(other, battery) is { Serial: "Смена", Durability: 9, EnergyUj: > 0 and < 1_000_000_000.75m } &&
            settled.Machines.Single(m => m.Vehicle == other).Camera,
            "A single swap restores power and returns the original damaged cell unchanged.");

        // Repair the actual removed battery at the warehouse, then fit it again.
        var repair = new StockOrder("На верстак", board, kit, board) { WorkId = "Восстановить", RepairSerial = old.Serial };
        var plan = s with
        {
            DurationUs = 25 * second, Stock = [s.Stock[0] with { Quantity = 2 }, s.Stock[1]],
            SupplyRoutes = [.. s.SupplyRoutes, new(board, board, false, 1, second, second) { WarehouseRepairOnly = true }],
            WorkOrders = [s.WorkOrders[2], new(repair.WorkId, site, board, replacement, WorkKind.RepairStock, 3 * second, kit)],
            Deliveries = [s.Deliveries[1]]
        };
        using var refurbishing = Episode.Load(catalog, Scenario.Write(plan));
        refurbishing.Advance(5);
        refurbishing.RequestStock(actor, repair);
        Check.That(refurbishing.Inventory.Requests is [{ Stage: StockStage.Returning }],
            "A part on the way back cannot be reserved for repair.");
        refurbishing.Advance(1);
        var shelf = refurbishing.View(actor).Stock;
        Check.That(shelf.Destinations.Any(d => d.RepairSlot == replacement && d.WorkId == repair.WorkId) &&
            shelf.Destinations.Any(d => d.Item == replacement && d.Replacement) && shelf.Balances[1].Item.Spare == old,
            "The delivered ledger identifies both a bench repair and a replacement using this broken spare.");
        refurbishing.RequestStock(actor, repair with { RepairSerial = spare.Serial });
        Check.That(refurbishing.Inventory.Requests.Length == 1, "A stale serial must not allocate the returned battery.");
        refurbishing.RequestStock(actor, repair);
        refurbishing.RequestStock(actor, repair with { Id = "Повтор" });
        var refit = request with { Id = "Обратно" };
        refurbishing.RequestStock(actor, refit);
        Check.That(refurbishing.Inventory.Balances is [{ Free: 1 }, { Reserved: 1, Free: 0 }] &&
            refurbishing.Inventory.Requests.Length == 2, "Reserve one kit and one physical spare, excluding competing orders.");
        refurbishing.Advance(3);
        using var continuing = Episode.Resume(refurbishing.Snapshot());
        using var abort = Episode.Resume(refurbishing.Snapshot());
        abort.RequestStock(actor, repair with { Cancel = true });
        abort.Advance(2);
        Check.That(abort.Inventory.Balances is [{ Free: 2 }, { Free: 1 }] &&
            abort.Inventory.Balances[1].Item.Spare == old && abort.Jobs.Last().Stage == WorkStage.Cancelled,
            "Cancellation releases the unhealed spare and returns the unspent kit.");
        foreach (var e in new[] { refurbishing, continuing })
        {
            e.RequestStock(actor, repair);
            e.Advance(4);
            var repaired = old with { Durability = build.Design.Get(battery).Profile.Resistance.Durability };
            Check.That(e.Inventory.Balances is [{ Free: 1 }, { Free: 1 }] && e.Inventory.Balances[1].Item.Spare == repaired &&
                e.Jobs.Last() is { Worker: "Мастер", Stage: WorkStage.Completed } && e.People.Single().EffortUs >= 5 * second,
                "One paid repair restores only durability, preserving serial and fractional charge.");
            e.RequestStock(actor, refit);
            e.Advance(5);
            Check.That(e.PartState(other, battery).Serial == old.Serial, "The repaired original can be fitted again.");
        }
        Check.That(refurbishing.Snapshot() == continuing.Snapshot(), "Continuation and retries never repeat a bench job.");

        // One kit can serve different jobs, but each shipment funds only its selected repair.
        var repairs = s with
        {
            Vehicles = [s.Vehicles[0] with { Conditions = [new("camera", 0), new("drive", 0)] }, .. s.Vehicles.Skip(1)],
            WorkOrders = [s.WorkOrders[1], new("Ходовая", site, v, "drive", WorkKind.Repair, 2 * second, kit),
                new("Ячейка", site, other, battery, WorkKind.Repair, 2 * second, kit)],
            Deliveries = []
        };
        using var choose = Episode.Load(catalog, Scenario.Write(repairs));
        var options = choose.View(actor).Stock.Destinations.Where(d => d.Item == kit).ToArray();
        Check.That(options.Select(d => d.WorkId).SequenceEqual(["Ремонт", "Ходовая", null]) &&
            options[2].Recipient == other, "Only an ambiguous recipient needs an explicit work choice.");
        var issue = s.Deliveries[0].Order;
        var supplier = choose.View(actor) with
        {
            Brief = Organization.Initial(s.Actors[0] with { Role = ActorRole.Supply, Charter = "" }),
            Addresses = [new("Пост")], Inbox = [new(1, "Пост", 0, 0, "Заявка на снабжение", null)]
        };
        var scripted = new ReferenceProgram().DecideAsync(new(default, supplier, "{}"), default).Result;
        Check.That(scripted.Actions.Any(a => a.Stock is { Recipient: v, WorkId: "Ремонт" }),
            "The supplier sends the actual recipient and work choice from its own report.");
        try
        {
            using var invalid = Episode.Load(catalog, Scenario.Write(repairs with { Deliveries = [s.Deliveries[0]] }));
            throw new Exception("An ambiguous scheduled repair cannot start.");
        }
        catch (InvalidDataException e) when (e.Message.Contains("Выберите работу")) { }
        choose.RequestStock(actor, issue);
        Check.That(choose.View(actor).Stock.Last?.Answer == "Выберите работу для этой поставки",
            "An unspecified repair cannot silently select the first damaged part.");
        choose.RequestStock(actor, issue with { WorkId = "Ячейка" });
        Check.That(choose.Inventory.Requests.Length == 0 && choose.Inventory.Balances[0].Free == 1,
            "A job on a different recipient cannot claim this kit.");
        var selected = issue with { WorkId = options[1].WorkId };
        choose.RequestStock(actor, selected);
        choose.Advance(3);
        using var chosen = Episode.Resume(choose.Snapshot());
        chosen.RequestStock(actor, selected);
        chosen.RunToEnd();
        Check.That(chosen.Jobs is [{ Order.Id: "Ходовая", Stage: WorkStage.Completed }] &&
            chosen.PartState(v, "drive").Durability > 0 && chosen.PartState(v, "camera").Durability == 0 &&
            chosen.Inventory.Requests is [{ Stage: StockStage.Used, Remaining: 0 }],
            "The chosen repair survives resume and retry without healing the other part or spending a second kit.");

        var crew = repairs with
        {
            WorkSites = [new(site, side, 1, HandoverUs: 2 * second)],
            People = [.. repairs.People, new("Смена", side, false, true, 0, 0),
                new("Отдых", side, false, true, 0, 0) { Rest = [new(0, 11 * second, true)] }],
            Deliveries = [new(0, actor, selected)]
        };
        using var relief = Episode.Load(catalog, Scenario.Write(crew));
        relief.Advance(3);
        var report = relief.View(actor).Stock;
        var active = report.Requests.Single().Service!;
        var transfer = selected with { Change = new(active.Revision, active.WorkId, "Смена") };
        var untouched = relief.Jobs.Single();
        relief.RequestStock(actor, selected with { Change = new(active.Revision, active.WorkId, "Отдых") });
        Check.That(report.Technicians.Any(c => c.Worker == "Смена") && !report.Technicians.Any(c => c.Worker == "Отдых") &&
            relief.Jobs.Single() == untouched && relief.Inventory.Requests.Single().Service == active,
            "Refusing a sleeping technician must not release the current worker or spend progress.");
        relief.RequestStock(actor, transfer);
        var handed = relief.Jobs.Single();
        Check.That(handed is { Worker: "Смена", HandoverUntilUs: 5 * second } &&
            handed.RemainingUs == untouched.RemainingUs && relief.People.Single(p => p.Id == "Мастер").EffortUs == second,
            "A paid transfer keeps earned work and releases the original technician.");
        using var changing = Episode.Resume(relief.Snapshot());
        changing.RequestStock(actor, transfer);
        Check.That(changing.Jobs.Single() == handed && changing.View(actor).Stock.Last?.Answer?.Contains("изменилась") == true,
            "A delayed duplicate cannot restart the handover after resume.");
        changing.RunToEnd();
        Check.That(changing.Inventory.Requests is [{ Stage: StockStage.Used }] &&
            changing.Events.Count(e => e.Kind == "work-handover") == 1 && changing.Jobs.Single().EndUs > 5 * second,
            "The successor pays the transfer and completes exactly once.");

        using var redirect = Episode.Load(catalog, Scenario.Write(crew with { WorkSites = repairs.WorkSites }));
        redirect.Advance(3);
        redirect.RequestStock(actor, transfer);
        Check.That(redirect.Jobs.Single().Worker == "Мастер", "Zero transfer time disallows active handover.");
        redirect.RequestStock(actor, selected with { Change = new(active.Revision, "Ремонт", "Смена") });
        Check.That(redirect.Jobs is [{ Order.Id: "Ремонт", StartedUs: 3 * second, Worker: "Смена",
                HandoverUntilUs: null, RemainingUs: 2 * second }],
            "Redirecting a kit to another repair starts from zero, without a handover fee.");
        using var redirected = Episode.Resume(redirect.Snapshot());
        redirected.RequestStock(actor, selected);
        redirected.RunToEnd();
        Check.That(redirected.PartState(v, "camera").Durability > 0 && redirected.PartState(v, "drive").Durability == 0 &&
            redirected.Inventory.Requests is [{ Stage: StockStage.Used, Remaining: 0 }] &&
            redirected.People.Single(p => p.Id == "Мастер").EffortUs == second,
            "The original request remains idempotent and cannot spend the redirected material again.");

        using var bench = Episode.Load(catalog, Scenario.Write(crew with
        {
            WorkSites = [new(site, side, 1)],
            WorkOrders = [new("Осмотр", site, v, "hull", WorkKind.Inspect, 4 * second), .. crew.WorkOrders]
        }));
        bench.Advance(3);
        var waiting = bench.View(actor).Stock.Requests.Single().Service!;
        bench.RequestStock(actor, selected with { Change = new(waiting.Revision, waiting.WorkId, "Смена") });
        using var assigned = Episode.Resume(bench.Snapshot());
        assigned.Advance(2);
        Check.That(!waiting.Working && assigned.Jobs.Last() is { Worker: "Смена", StartedUs: 4 * second } &&
            assigned.People.Single(p => p.Id == "Смена").EffortUs == second &&
            !assigned.Events.Any(e => e.Kind == "work-handover"),
            "A named technician starts when the bench frees up. Waiting is neither work nor handover.");

        // The repair loses its worker before a second workshop can exchange the same cell.
        var full = spare with { Durability = build.Design.Get(battery).Profile.Resistance.Durability };
        using var superseded = Episode.Load(catalog, Scenario.Write(s with
        {
            People = [s.People[0] with { Rest = [new(5 * second, 9 * second, false)] },
                new("Монтажник", side, false, true, 0, 0, v)],
            WorkSites = [new(site, side, 1, HandoverUs: second), new("Монтаж", side, 1, v)],
            WorkOrders = [new("Ремонт", site, other, battery, WorkKind.Repair, 6 * second, kit),
                s.WorkOrders[2] with { Site = "Монтаж" }],
            Stock = [s.Stock[0], s.Stock[1] with { Spare = full }],
            Deliveries = [new(0, actor, new("1", board, kit, other)), s.Deliveries[1]]
        }));
        superseded.Advance(6);
        using var paused = Episode.Resume(superseded.Snapshot());
        paused.RunToEnd();
        Check.That(paused.Jobs is [{ Stage: WorkStage.Cancelled, Reason: not null }, { Stage: WorkStage.Completed }] &&
            paused.PartState(other, battery).Serial == full.Serial &&
            paused.People.Single(p => p.Id == "Мастер").EffortUs == 3 * second &&
            paused.Inventory.Requests.Single(r => r.Order.Item == kit) is { Stage: StockStage.Ready, Remaining: 1 },
            "The original labor stays spent. A healthy replacement does not inherit repair progress or consume a kit.");

        using var damaged = Episode.Load(catalog, Scenario.Write(superseded.Scenario with
        {
            Stock = [s.Stock[0], s.Stock[1] with { Spare = full with { Durability = full.Durability / 2 } }]
        }));
        damaged.Advance(9);
        Check.That(damaged.Jobs[0] is { Stage: WorkStage.Working, Worker: "Мастер", RemainingUs: 6 * second },
            "A damaged replacement still needs repair, starting at zero progress on the new serial.");

        // The warehouse references v1. All deployed machines use a repainted v2 with a renamed socket occupant.
        const string cell = "cell";
        var repainted = build with
        {
            Version = 2, Design = build.Design with
            {
                Parts = [.. build.Design.Parts.Select(p => p.Id == battery
                    ? p with { Id = cell, Profile = p.Profile with
                        { Skin = "#41A57D", Maintenance = "Осмотр", InspectOnIntake = true } } : p)],
                Connections = [.. build.Design.Connections.Select(c => c with
                    { From = c.From == battery ? cell : c.From, To = c.To == battery ? cell : c.To })]
            }
        };
        var repaint = s with
        {
            Vehicles = [.. s.Vehicles.Select(p => p with { Version = 2, Conditions = [.. p.Conditions.Select(c =>
                c.Part == battery ? c with { Part = cell } : c)] })],
            WorkOrders = [.. s.WorkOrders.Select(w => w.Kind == WorkKind.Replace ? w with { Part = cell } : w)]
        };
        var versions = new Catalog(2, [build, repainted, build with { Version = 3 }]);
        using var compatible = Episode.Load(Scenario.Write(versions), Scenario.Write(repaint));
        var removed = compatible.PartState(other, cell);
        compatible.Advance(3);
        using var checkpoint = System.Text.Json.JsonDocument.Parse(compatible.Snapshot());
        var pinned = Scenario.Read<Catalog>(checkpoint.RootElement.GetProperty("Catalog").GetRawText());
        Check.That(pinned.Builds.Select(b => b.Version).ToHashSet().SetEquals([1, 2]),
            "Save only the installed and spare source versions, never the latest unrelated revision.");
        using var restored = Episode.Resume(compatible.Snapshot());
        restored.RunToEnd();
        using var exchanged = Episode.Resume(restored.Snapshot());
        Check.That(exchanged.PartState(other, cell) == settled.PartState(other, battery) &&
            exchanged.Inventory.Balances.Single(b => b.Item.Id == replacement).Item.Spare == removed,
            "New service instructions, skin and slot name preserve the exact incoming serial, model and condition and the returned part.");

        // One stock slot carries an original v1 part through a different v2 host and back to the bench.
        var fit = s.WorkOrders[2] with { Id = "Перенос", Vehicle = v, Part = cell };
        var move = request with { Id = "3", Recipient = v, WorkId = fit.Id };
        using var rotation = Episode.Load(Scenario.Write(versions), Scenario.Write(plan with
        {
            DurationUs = 30 * second,
            Vehicles = [s.Vehicles[0] with { Version = 2 }, s.Vehicles[1],
                s.Vehicles[2] with { Conditions = [new(battery, 7, EnergyUj: 1_000_000_000.25m)] }],
            WorkOrders = [.. plan.WorkOrders, fit, fit with { Id = "Возврат" }],
            Deliveries = [new(0, actor, request), new(7 * second, actor, move),
                new(14 * second, actor, move with { Id = "4", WorkId = "Возврат" })]
        }));
        var home = rotation.PartState(v, cell);
        rotation.Advance(14);
        using var mounted = Episode.Resume(rotation.Snapshot());
        var moved = mounted.PartState(v, cell);
        Check.That(moved.Serial == old.Serial && moved.Model == old.Model && moved.Durability == 7,
            "A machine's original part must not acquire its second host's model.");
        mounted.Advance(7);
        using var back = Episode.Resume(mounted.Snapshot());
        var withdrawn = back.Inventory.Balances[1].Item.Spare!;
        Check.That(withdrawn.Serial == old.Serial && withdrawn.Model == old.Model && withdrawn.EnergyUj % 1 == .25m &&
            back.PartState(v, cell).Serial == home.Serial && back.PartState(other, battery).Serial == spare.Serial,
            "All three serials survive three exchanges across two compatible profiles.");
        back.RequestStock(actor, repair);
        back.RunToEnd();
        using var fixedOriginal = Episode.Resume(back.Snapshot());
        Check.That(fixedOriginal.Inventory.Balances[0].Free == 1 &&
            fixedOriginal.Inventory.Balances[1].Item.Spare == (withdrawn with { Durability = full.Durability }),
            "One kit repairs the returned v1 serial without altering its source profile or charge.");
        foreach (var (key, value) in new[] { ("Model", home.Model), ("Serial", spare.Serial) })
        {
            var corrupt = System.Text.Json.Nodes.JsonNode.Parse(mounted.Snapshot())!;
            corrupt["Inventory"]!["Spares"]![replacement]![key] = value;
            try
            {
                using var invalid = Episode.Resume(corrupt.ToJsonString());
                throw new Exception("A relabeled or duplicate physical part must fail restore.");
            }
            catch (InvalidDataException) { }
        }

        // The installed controller must provide the number of decisions its source was priced for.
        const string cpu = "controller";
        var design = build.Design;
        var root = design.Root.Profile;
        var unlocked = root with { Ports = [.. root.Ports.Select(p => p.Id == cpu ? p with { Releasable = true } : p)] };
        var removable = build with { ComputeSlots = 4, Design = design with
        {
            Included = [.. design.Included.Where(id => id != cpu)],
            ReferenceKg = design.ReferenceKg - design.Get(cpu).Profile.MassKg,
            Parts = [.. design.Parts.Select(p => p == design.Root ? p with { Profile = unlocked } : p)]
        } };
        var slower = removable with { Version = 2, ComputeSlots = 1 };
        var same = removable with { Version = 3 };
        var computers = new Catalog(2, [removable, slower, same]);
        string Controller(Build b) => WorkOrder.Model(b, cpu);
        Check.That(computers.Interchangeable(Controller(removable), Controller(same)) &&
            !computers.Interchangeable(Controller(removable), Controller(slower)) &&
            computers.Interchangeable(WorkOrder.Model(removable, battery), WorkOrder.Model(slower, battery)),
            "Different controller limits block controller exchanges only.");

        // Equal dimensions alone do not imply equal power or data limits.
        var restricted = build with
        {
            Design = build.Design with
            {
                Parts = [.. build.Design.Parts.Select(p => p with { Profile = p.Profile with
                {
                    Ports = [.. p.Profile.Ports.Select(port => port.Id switch
                    {
                        "out" => port with { Watts = port.Watts / 2 },
                        "bus" => port with { BytesPerSecond = port.BytesPerSecond / 2 },
                        _ => port
                    })]
                } })]
            }
        };
        var limited = new Catalog(2, [restricted, repainted]);
        Check.That(!limited.Interchangeable(spare.Model, removed.Model) &&
            !limited.Interchangeable(WorkOrder.Model(restricted, "camera"), WorkOrder.Model(repainted, "camera")),
            "Power output and data port limits must both match before exchanging parts.");
        try
        {
            using var invalid = Episode.Load(Scenario.Write(limited), Scenario.Write(repaint));
            throw new Exception("Reject an incompatible replacement before starting the episode.");
        }
        catch (InvalidDataException e) when (e.Message.Contains("Обмен")) { }

        using var cancelled = Episode.Load(Scenario.Write(versions), Scenario.Write(repaint with
        {
            Deliveries = [.. repaint.Deliveries, new(6 * second, actor, request with { Cancel = true })]
        }));
        cancelled.RunToEnd();
        Check.That(cancelled.Jobs.Last().Stage == WorkStage.Cancelled &&
            cancelled.PartState(other, cell) == removed && cancelled.People.Single(p => p.Id == "Мастер").Job == null &&
            cancelled.Inventory.Balances.Single(b => b.Item.Id == replacement) is { Free: 1 } returned &&
            returned.Item.Spare == spare, "Returning a spare while work is active releases the worker and prevents exchange.");

        var oneWay = build with
        {
            Design = build.Design with
            {
                Connections = [.. build.Design.Connections.Where(c => c.Service != Service.Data || c.From != "radio")]
            }
        };
        using var silent = Episode.Load(Scenario.Write(new Catalog(2, [oneWay])), Scenario.Write(manual));
        Check.That(silent.Connection(actor, board) && !silent.Connection(board, actor) &&
            silent.RequestStock(actor, request) == null && silent.Inventory.Requests.Length == 2 &&
            silent.View(actor).Stock is { Last.Answer: null, Balances.IsEmpty: true },
            "The warehouse may receive the request without a return path for either the ledger or a reply.");
        using var offline = Episode.Load(catalog, Scenario.Write(manual with
        {
            Vehicles = [s.Vehicles[0] with { Conditions = [new("radio", 0)] }, .. s.Vehicles.Skip(1)]
        }));
        Check.That(offline.View(actor).Stock.Balances.IsEmpty && offline.RequestStock(actor, request) != null &&
            offline.Inventory.Requests.Length == 1, "A disabled warehouse terminal cannot receive or publish.");
    }
}
