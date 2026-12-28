namespace Nrtk;

static class RestockChecks
{
    public static void Run()
    {
        string Read(string name) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Scenario", name));
        string catalog = Read("catalog.json");
        var setup = Scenario.Read<Scenario>(Read("service.json"));
        const string actor = "Снабженец С", light = "Заря С", generator = "Зарядная С";
        var fuel = new StockOrder("Бак", "Склад С", "Топливо С", generator, 30);
        var lamp = new StockOrder("Свет", "Склад С", "Освещение С", light, 3);
        var deliveries = setup with { Deliveries = [new(0, actor, fuel), new(0, actor, lamp)] };
        Episode Start(Scenario s) => Episode.Load(catalog, Scenario.Write(s));
        decimal Fuel(Episode e) => e.Inspect(generator).Sources.Single(s => s.Id == "generator").FuelMl;
        int Charges(Episode e) => e.Machines.Single(m => m.Vehicle == light).Charges;
        bool Lights(Episode e) => e.Fields.Zones.Any(z => z.Vehicle == light);
        using var control = Start(setup);
        const string camera = "Камера С", kit = "Комплект С", warehouse = "Склад С";
        var swapCamera = new StockOrder("Смена", warehouse, camera, "Пост С");
        var fix = new StockOrder("На ремонт", warehouse, kit, warehouse) { WorkId = "Ремонт камеры С" };
        // The same preset supports a scheduled exercise in the north and live orders in the south.
        using var workshop = Start(setup with { Deliveries = [new(0, actor, swapCamera), new(60_000_000, actor, fix)] });
        const string supplier = "Снабженец Ю", south = "Склад Ю";
        var original = workshop.PartState("Пост Ю", "camera");
        workshop.RequestStock(supplier, new("Смена", south, "Камера Ю", "Пост Ю"));
        var broken = workshop.PartState(swapCamera.Recipient, "camera");
        workshop.Advance(55);
        var ledger = workshop.View(actor).Stock;
        Check.That(ledger.Balances.Single(b => b.Item.Id == camera).Item.Spare == broken && broken.Durability == 0 &&
            ledger.Destinations.Any(d => d.Item == kit && d.Recipient == generator) &&
            ledger.Destinations.Single(d => d.Recipient == warehouse) is { Item: kit, RepairSlot: camera },
            "A warehouse job preserves direct kit destinations and identifies the removed camera in the ledger.");
        var cameraSwap = ledger.Requests.Single(r => r.Order == swapCamera).Exchange;
        Check.That(cameraSwap == new StockExchange(workshop.PartState("Пост С", "camera").Serial, broken.Serial,
            workshop.Jobs.Single(j => j.Request == swapCamera.Key).EndUs!.Value),
            "A successful exchange identifies both serials and the work completion time, distinct from return.");
        var transposed = System.Text.Json.Nodes.JsonNode.Parse(workshop.Snapshot())!;
        transposed["Works"]!["Serials"]![broken.Serial] = broken.Serial;
        transposed["Inventory"]!["Spares"]![camera]!["Serial"] = cameraSwap!.InstalledSerial;
        try
        {
            using var swapped = Episode.Resume(transposed.ToJsonString());
            throw new Exception("Two unique cameras of the same model cannot trade places without a replacement job.");
        }
        catch (InvalidDataException) { }
        workshop.RequestStock(actor, fix with { RepairSerial = camera });
        Check.That(workshop.Inventory.Requests.Length == 2, "Stale shelf knowledge must not authorize work on a different camera.");
        var report = workshop.View(supplier).Stock;
        var returnedCamera = report.Balances.Single(b => b.Item.Id == "Камера Ю");
        var target = report.Destinations.Single(d => d.Recipient == south);
        Check.That(returnedCamera.Free == 1 && returnedCamera.Item.Spare == original && original.Durability == 0 &&
            target.Item == "Комплект Ю" && target.RepairSlot == returnedCamera.Item.Id,
            "The supplier sees the returned camera and its repair kit.");
        workshop.RequestStock(supplier, new("На ремонт", south, target.Item, target.Recipient)
            { WorkId = target.WorkId, RepairSerial = returnedCamera.Item.Spare!.Serial });
        workshop.Advance(10);
        using var repaired = Episode.Resume(workshop.Snapshot());
        repaired.RunToEnd();
        var scheduled = repaired.Inventory.Requests.Single(q => q.Order == fix);
        Check.That(repaired.View(actor).Stock.Requests.Single(r => r.Order == swapCamera).Exchange == cameraSwap &&
            scheduled.Stage == StockStage.Used && scheduled.RepairSerial == broken.Serial &&
            repaired.Inventory.Balances.Single(b => b.Item.Id == kit).Free == 1 &&
            repaired.Inventory.Balances.Single(b => b.Item.Id == camera).Item.Spare == (broken with { Durability = 12 }) &&
            repaired.Jobs.Single(j => j.Order.Id == fix.WorkId).Stage == WorkStage.Completed,
            "Scheduled work binds the returned camera on acceptance and consumes one kit after resume.");
        var finished = repaired.View(supplier).Stock;
        Check.That(finished.Balances.Single(b => b.Item.Id == target.Item).Free == 1 &&
            finished.Balances.Single(b => b.Item.Id == returnedCamera.Item.Id) is { Free: 1 } restored &&
            restored.Item.Spare == (original with { Durability = 12 }) &&
            repaired.Jobs.Single(j => j.Order.Id == target.WorkId) is
                { Stage: WorkStage.Completed, Worker: "Мастер Ю", StartedUs: 57_000_000, Order.DurationUs: 8_000_000 },
            "The live request spends one kit and the technician's time to repair the same serial after resume.");

        using var loaded = Start(deliveries);
        loaded.Advance(11);
        using var resumed = Episode.Resume(loaded.Snapshot());
        loaded.Advance(1);
        control.Advance(12);
        Check.That(Fuel(loaded) == Fuel(control) + 8 && Fuel(loaded) is > 19 and <= 20 &&
            Charges(loaded) == 2 && Charges(control) == 1 &&
            loaded.Inventory.Requests is [{ Remaining: 22 }, { Remaining: 2 }],
            "Physical deposits use only remaining capacity, preserving sub-ml fuel and the rest of each shipment.");

        SideResult Totals(Episode e) => e.ResearchResults().Sides.Single(s => s.Side == "Север");
        var supplied = Totals(loaded);
        var unsupplied = Totals(control);
        Check.That(supplied.ChargesUsed == unsupplied.ChargesUsed && supplied.FuelUsedMl == unsupplied.FuelUsedMl,
            "Transferring fuel and illuminators to devices does not itself count as consumption.");

        using var handed = Episode.Resume(loaded.Snapshot());
        control.Advance(23);
        resumed.Advance(24);
        loaded.Advance(23);
        handed.Advance(23);
        Check.That(Fuel(control) == 0 && Fuel(loaded) > 0 && Lights(loaded) && !Lights(control) &&
            loaded.Snapshot() == resumed.Snapshot() && loaded.Snapshot() == handed.Snapshot(),
            "Only replenished devices can keep operating. Saving before or after handover cannot credit them twice.");
        loaded.RequestStock(actor, fuel with { Cancel = true });
        loaded.Advance(9);
        Check.That(!Lights(loaded) && loaded.Inventory.Balances.Single(b => b.Item.Id == fuel.Item).Free == 22,
            "The additional zone expires normally, and the return only credits untransferred fuel.");

        var builds = Scenario.Read<Catalog>(catalog);
        int index = Array.FindIndex(builds.Builds, b => b.Id == "Гранит" && b.Version == 1);
        var truck = builds.Builds[index];
        CatalogCamera(builds, truck, setup, new(0, actor, swapCamera));

        // A disconnected deck generator holds fuel even with no draw. Its old tank
        // travels back in the same stock slot while the new one is on the vehicle.
        builds.Builds[index] = truck with
        {
            Design = truck.Design.Move("generator", "hull", "deck", new(0, 0, 0))
        };
        var exchange = new StockOrder("Замена", "Склад С", "Генератор С", "Пост С");
        var spare = new Spare(exchange.Item, WorkOrder.Model(truck, "generator"), 12, 1_000_000_000);
        var service = setup with
        {
            Stock = [.. setup.Stock, new(exchange.Item, exchange.Warehouse, "Мастерская", StockKind.Module, Spare: spare)],
            WorkOrders = [new("Смена", "Мастерская С", exchange.Recipient, "generator", WorkKind.Replace, 1_000_000, exchange.Item)],
            Deliveries = [new(0, actor, exchange)]
        };
        using var swap = Episode.Load(Scenario.Write(builds), Scenario.Write(service));
        swap.Advance(10);
        using var returned = Episode.Resume(swap.Snapshot());
        returned.Advance(5);
        var totals = Totals(returned);
        var north = returned.ResearchResults().Equipment.Where(m => m.Side == totals.Side).ToArray();
        Check.That(returned.Inventory.Requests is [{ Stage: StockStage.Returning }] &&
            returned.PartState(exchange.Recipient, "generator").Serial == spare.Serial &&
            totals.RemainingFuelMl == north.Sum(m => m.Sources.Sum(s => s.FuelMl)) + 20 &&
            totals.InitialEnergyUj == unsupplied.InitialEnergyUj &&
            totals.RemainingEnergyUj == north.Sum(m => m.Sources.Sum(s => s.EnergyUj)) + 4_000_000_000,
            "The removed generator still carries 20 ml on its return. Only the spare battery contributes 4000 J.");
        returned.Advance(20);
        Check.That(returned.Inventory.Requests is [{ Stage: StockStage.Returned }] &&
            Totals(returned).FuelUsedMl == Totals(control).FuelUsedMl &&
            Totals(returned).RemainingFuelMl == Totals(control).RemainingFuelMl + 10,
            "A generator exchange adds no consumption. Its 1000 J of fuel count as 10 ml throughout.");

        const string reserve = "Резерв С";
        var waitingForFuel = setup with
        {
            Vehicles = [.. setup.Vehicles.Select(v => v.Vehicle == reserve ? v with
            {
                BuildId = "Гранит", Version = 2, Conditions = [new("generator", FuelMl: 0), new("battery", EnergyUj: 0)]
            } : v)],
            WorkOrders = [new("Зарядка", "Мастерская С", reserve, "battery", WorkKind.Charge, 4_000_000, reserve)],
            Deliveries = [new(0, actor, fuel with { Recipient = reserve })]
        };
        using var absent = Start(waitingForFuel);
        absent.Advance(13);
        Check.That(absent.Inventory.Requests is [{ Stage: StockStage.Arrived, Remaining: 30 }] &&
            absent.ResearchResults().Equipment.Single(e => e.Vehicle == reserve)
                .Sources.Single(s => s.Id == "generator").FuelMl == 0,
            "A compatible reserve unit still outside the field cannot accept a shipment.");

        using var waiting = Start(waitingForFuel with
        {
            Deliveries = [new(0, actor, new("Ввод", fuel.Warehouse, reserve, reserve)), .. waitingForFuel.Deliveries]
        });
        waiting.Advance(23);
        Check.That(waiting.Inventory.Requests is [{ Stage: StockStage.Arrived }, { Stage: StockStage.Transit }] &&
            waiting.Jobs is [{ Stage: WorkStage.Waiting }], "Acceptance must wait for fuel to power the charger.");
        using var beforeFuel = Episode.Resume(waiting.Snapshot());
        waiting.Advance(1);
        Check.That(waiting.Inventory.Requests is [{ Stage: StockStage.Arrived }, { Remaining: 10 }] &&
            waiting.Jobs is [{ Stage: WorkStage.Working }], "Refueling may start charging without clearing acceptance.");
        using var afterFuel = Episode.Resume(waiting.Snapshot());
        waiting.Advance(5);
        beforeFuel.Advance(6);
        afterFuel.Advance(5);
        Check.That(waiting.Inventory.Requests is [{ Stage: StockStage.Ready }, { Remaining: 10 }] &&
            waiting.PartState(reserve, "battery").EnergyUj > 0 &&
            waiting.Snapshot() == beforeFuel.Snapshot() && waiting.Snapshot() == afterFuel.Snapshot(),
            "The same machine finishes charging after a single deposit across either save boundary.");

        // A material delivery occupies the only route until 36 s. The machine is still here.
        var entry = waiting.Scenario.Deliveries[0].Order;
        var recall = entry with { Cancel = true };
        using var held = Start(waiting.Scenario with
        {
            People = [.. setup.People.Select(p => p.Id == "Мастер С" ? p with { Fatigue = 1, SleepDebt = 1 } : p)],
            Deliveries = [.. waiting.Scenario.Deliveries, new(24_000_000, actor,
                new("Запас", entry.Warehouse, "Комплект С", reserve)), new(27_500_000, actor, recall)]
        });
        held.Advance(28);
        var pendingReturn = held.View(actor).Stock.Requests.Single(r => r.Order == entry);
        Check.That(pendingReturn is { ReturnFrom: StockStage.Arrived, Reason: not null } &&
            held.Jobs is [{ Stage: WorkStage.Waiting, RemainingUs: 2_000_000 }] &&
            held.People.Single(p => p.Id == "Мастер С") is { Job: null, EffortUs: 3_500_000 },
            "A blocked recall pauses intake and releases the technician without erasing labor.");
        using var kept = Episode.Resume(held.Snapshot());
        var keep = entry with { WithdrawReturn = pendingReturn.ReturnRevision };
        kept.RequestStock(actor, keep);
        kept.Advance(4);
        Check.That(kept.Inventory.Requests[0] is { Stage: StockStage.Ready, ReturnFrom: null } &&
            kept.People.Single(p => p.Id == "Мастер С").EffortUs == 7_000_000 &&
            kept.Events.Count(e => e.Kind == "work-end") == 1, "Withdrawal resumes only the unfinished charge.");
        kept.RequestStock(actor, recall);
        var nextRecall = kept.Inventory.Requests[0];
        kept.RequestStock(actor, keep);
        Check.That(nextRecall.ReturnFrom == StockStage.Ready && kept.Inventory.Requests[0] == nextRecall &&
            kept.View(actor).Stock.Last?.Answer?.Contains("Запросите учёт") == true,
            "A delayed withdrawal cannot cancel a later recall.");
        kept.RequestStock(actor, entry with { WithdrawReturn = nextRecall.ReturnRevision });
        Check.That(kept.Inventory.Requests[0].Stage == StockStage.Ready && kept.Jobs.Length == 1,
            "Withdrawing a ready machine’s return does not repeat acceptance.");
        kept.RequestStock(actor, recall);
        var late = entry with { WithdrawReturn = kept.Inventory.Requests[0].ReturnRevision };
        kept.Advance(4);
        void Disconnect(Episode e)
        {
            var order = e.View(actor).Stock.Requests.Single(r => r.Order == entry);
            var generator = e.PartState(reserve, "generator");
            Check.That(order.Disconnect != null && e.Inspect(reserve).Design.Connections.Any(c => c.Line == "feed"),
                "A waiting recall must not cut the external generator.");
            e.RequestStock(actor, entry with { Disconnect = order.Disconnect });
            Check.That(e.Detached(reserve).Single().Id == "generator" &&
                e.PartState(reserve, "generator") == generator && !e.Machines.Any(m => m.Vehicle == reserve),
                "Only explicit warehouse handoff leaves the same generator and fuel behind.");
        }
        Disconnect(kept);
        kept.RequestStock(actor, late);
        Check.That(kept.Trips is [{ Stage: TripStage.Returning }] && kept.Inventory.Requests[0].ReturnFrom == null &&
            !kept.Machines.Any(m => m.Vehicle == reserve) && kept.View(actor).Stock.Last?.Answer?.Contains("Запросите учёт") == true,
            "A departed machine cannot be recalled into place.");

        using var asleep = Start(held.Scenario with
        {
            People = [.. held.Scenario.People.Select(p => p.Id == "Мастер С" ? p with
                { Rest = [new(31_000_000, 70_000_000, true)] } : p),
                new("Смена", "Север", false, true, 0, 0) { Rest = [new(0, 31_000_000, false)] }]
        });
        asleep.Advance(32);
        using var paused = Episode.Resume(asleep.Snapshot());
        paused.RequestStock(actor, entry with { WithdrawReturn = paused.Inventory.Requests[0].ReturnRevision });
        paused.Advance(37);
        Check.That(paused.Jobs is [{ Stage: WorkStage.Waiting, PreviousWorker: "Мастер С", RemainingUs: 2_000_000 }] &&
            paused.People.Single(p => p.Id == "Смена").EffortUs == 0,
            "Withdrawing a recall cannot silently transfer interrupted work to a free technician.");
        paused.Advance(5);
        Check.That(paused.Jobs is [{ Stage: WorkStage.Completed, Worker: "Мастер С", StartedUs: 70_000_000 }] &&
            paused.Events.Count(e => e.Kind == "work-end") == 1,
            "Without handover the original technician resumes the remaining work after sleep.");

        const string post = "Пост С";
        using var loss = Start(waiting.Scenario with
        {
            WorkSites = [new("Мастерская С", "Север", 1, post), new("Ремонт", "Север", 1)],
            WorkOrders = [.. waiting.Scenario.WorkOrders,
                new("Ремонт", "Ремонт", post, "hull", WorkKind.Repair, 1_000_000, kit)],
            People = [.. setup.People.Select(p => p.Id == "Мастер С" ? p with { Vehicle = post } : p),
                new("Ремонтник", "Север", false, true, 0, 0)],
            Deliveries = [.. waiting.Scenario.Deliveries, new(26_000_000, actor, new("Латка", warehouse, kit, post)),
                new(26_000_000, actor, new("Замена", warehouse, "Сменщик С", post))],
            Impacts = [new(warehouse, 26_000_000, setup.Vehicles.Single(v => v.Vehicle == post).Start.Position, 4, 1000, 1)]
        });
        loss.Advance(26);
        using var lost = Episode.Resume(loss.Snapshot());
        Check.That(lost.People.Single(p => p.Id == "Мастер С") is { Duty: Duty.Lost, EffortUs: 2_000_000 } &&
            lost.Jobs is [{ Stage: WorkStage.Waiting, RemainingUs: 4_000_000, Reason: { } why }] &&
            lost.Events.Count(e => e.Kind == "work-wait" && e.Detail.Contains(why)) == 1 &&
            lost.PartState(reserve, "battery").EnergyUj > 0 && lost.Inventory.Requests[1].Remaining == 10,
            "A lost technician cannot resume. Restart the operation without refunding labor, fuel or charge.");
        lost.Advance(29);
        Check.That(lost.Jobs[0] is { Stage: WorkStage.Completed, Worker: "Сменщик С", StartedUs: 50_000_000,
                EndUs: >= 54_000_000 } && lost.Inventory.Requests[0].Stage == StockStage.Ready,
            "After workshop repair the replacement must perform the entire operation before acceptance.");

        // Each worker needs 1.75 s per second of base work. Rest splits the charge exactly in half.
        var shifts = waiting.Scenario with
        {
            WorkSites = [new("Мастерская С", "Север", 1, HandoverUs: 2_000_000)],
            People = [.. setup.People.Select(p => p.Id == "Мастер С" ? p with
                { Fatigue = 1, SleepDebt = 1, Rest = [new(27_500_000, 50_000_000, true)] } : p),
                new("Смена", "Север", false, true, 1, 1) { Rest = [new(33_000_000, 50_000_000, false)] }]
        };
        using var split = Start(shifts);
        split.Advance(28);
        Check.That(split.Jobs is [{ Worker: "Смена", PreviousWorker: "Мастер С", HandoverUntilUs: 29_500_000,
                RemainingUs: 2_000_000 }] && split.People.Single(p => p.Id == "Мастер С") is
                { Duty: Duty.Sleeping, Job: null, EffortUs: 3_500_000 },
            "Rest releases the first technician. A qualified replacement takes over only the unfinished work.");
        var handover = split.Events.Single(e => e.Kind == "work-handover");
        Check.That(handover.Audience == null && handover.Detail.Contains("осталось базовой работы 2 с") &&
            handover.Detail.Contains("без передачи 3.5 с") && handover.Detail.Contains("×1.75") &&
            split.Inventory.Requests[0].Reason == handover.Detail.Split('\n')[0],
            "Only the research journal explains the duration of the unfinished work at admission.");
        using var takingOver = Episode.Resume(split.Snapshot());
        var energy = split.PartState(reserve, "battery").EnergyUj;
        split.Advance(1);
        Check.That(energy > 0 && split.PartState(reserve, "battery").EnergyUj <= energy,
            "Handover occupies the new worker without powering the charger.");
        split.Advance(2);
        using var charging = Episode.Resume(split.Snapshot());
        charging.Advance(2);
        split.Advance(2);
        takingOver.Advance(5);
        Check.That(split.Jobs is [{ Stage: WorkStage.Completed, EndUs: 33_000_000, RemainingUs: 0 }] &&
            split.People.Single(p => p.Id == "Смена") is { Duty: Duty.Break, EffortUs: 5_500_000, Job: null } &&
            split.Events.Where(e => e.Kind == "work-start").Select(e => e.Detail.Contains("×1.75")).SequenceEqual([true, false]) &&
            split.Events.Count(e => e.Kind == "work-end") == 1 && split.PartState(reserve, "battery").EnergyUj > energy &&
            split.Snapshot() == takingOver.Snapshot() && split.Snapshot() == charging.Snapshot(),
            "The paid handover and remaining charge finish once, exactly when the second worker goes on break.");

        using var recalled = Start(shifts with
        {
            Deliveries = [.. shifts.Deliveries, new(28_000_000, actor, shifts.Deliveries[0].Order with { Cancel = true })]
        });
        recalled.Advance(28);
        Disconnect(recalled);
        Check.That(recalled.Jobs is [{ Stage: WorkStage.Cancelled, RemainingUs: 2_000_000 }] &&
            recalled.People.Single(p => p.Id == "Смена") is { Job: null, EffortUs: 500_000 } &&
            recalled.PartState(reserve, "battery").EnergyUj == energy && recalled.Inventory.Requests[1].Remaining == 10,
            "Recall during handover releases the worker without undoing actual labor, fuel delivery or charge.");

        var intake = shifts with
        {
            WorkOrders = [.. shifts.WorkOrders,
                new("Проверка", "Мастерская С", reserve, "battery", WorkKind.Inspect, 2_000_000, reserve)]
        };
        // Only the reserve needs this build's intake. Its already deployed twins need no work orders.
        var required = Scenario.Read<Catalog>(catalog);
        var design = required.Builds.Single(b => b.Id == "Гранит" && b.Version == 2).Design;
        var battery = design.Get("battery");
        var box = design.Get("box");
        design.Parts[Array.IndexOf(design.Parts, battery)] = battery with
            { Profile = battery.Profile with { ChargeOnIntake = true } };
        design.Parts[Array.IndexOf(design.Parts, box)] = box with
            { Profile = box.Profile with { InstallOnIntake = true, InspectOnIntake = true } };
        var declared = Scenario.Write(required);
        var install = new WorkOrder("Монтаж", "Мастерская С", reserve, box.Id, WorkKind.Install, 1_000_000, reserve);
        var charge = intake.WorkOrders[0];
        var inspect = intake.WorkOrders[1] with { Part = box.Id };
        Episode Accept(params WorkOrder[] steps) => Episode.Load(declared, Scenario.Write(intake with { WorkOrders = steps }));
        try
        {
            using var unlinked = Accept(install, charge, inspect with { Item = null });
            throw new Exception("A standalone inspection cannot satisfy a required intake step.");
        }
        catch (InvalidDataException e) when (e.Message.Contains(reserve) && e.Message.Contains("Проверка")) { }
        try
        {
            using var reversed = Accept(inspect, install, charge);
            throw new Exception("Inspection cannot precede mounting the cargo.");
        }
        catch (InvalidDataException e) when (e.Message.Contains(reserve) && e.Message.Contains("установку")) { }

        using var chain = Accept(install, charge, inspect);
        chain.Advance(33);
        Check.That(chain.Inspect(reserve).Design.Installed(box.Id) &&
            chain.Jobs is [{ Stage: WorkStage.Completed }, { Stage: WorkStage.Completed },
                { Stage: WorkStage.Waiting, QueuedUs: 33_000_000 }] &&
            chain.Inventory.Requests[0].Stage == StockStage.Arrived,
            "Mounting and a split charge leave the inspection pending until a technician returns.");
        var between = chain.Snapshot();
        using var pending = Episode.Resume(between);
        chain.Advance(22);
        pending.Advance(22);
        Check.That(chain.Inventory.Requests[0].Stage == StockStage.Ready && chain.Jobs.All(j =>
                j.Request == intake.Deliveries[0].Order.Key && j.Stage == WorkStage.Completed) &&
            chain.Jobs[2].StartedUs == 50_000_000 && chain.Events.Count(e => e.Kind == "work-end") == 3 &&
            chain.Snapshot() == pending.Snapshot(), "Only the last obligation releases the machine, once after resume.");
        var invalid = System.Text.Json.Nodes.JsonNode.Parse(between)!;
        invalid["Works"]!["Jobs"]!.AsArray().RemoveAt(0);
        try
        {
            using var skipped = Episode.Resume(invalid.ToJsonString());
            throw new Exception("A missing first job cannot bypass intake.");
        }
        catch (InvalidDataException e) when (e.Message.Contains("очередь обслуживания")) { }

        using var interrupted = Start(intake with
        {
            Deliveries = [.. intake.Deliveries, new(51_000_000, actor, intake.Deliveries[0].Order with { Cancel = true })]
        });
        interrupted.Advance(51);
        Disconnect(interrupted);
        using var withdrawn = Episode.Resume(interrupted.Snapshot());
        withdrawn.Advance(12);
        Check.That(withdrawn.Jobs is [{ Stage: WorkStage.Completed }, { Stage: WorkStage.Cancelled }] &&
            withdrawn.Inventory.Requests[0].Stage == StockStage.Returned && withdrawn.Inventory.Requests[1].Remaining == 10 &&
            withdrawn.People.Single(p => p.Id == "Мастер С").EffortUs == 4_500_000,
            "Recall ends only unfinished service. Charge, fuel spent and the last second of labor remain accounted for.");

        // A different workshop fits a full battery while the charging technician is asleep.
        var van = builds.Builds.Single(b => b.Id == "Гранит" && b.Version == 2);
        var cell = new Spare("Полная", WorkOrder.Model(van, "battery"), 12, van.Assembly.Battery.CapacityUj);
        using var replaced = Start(intake with
        {
            People = [.. intake.People.Select(p => p.Id == "Смена" ? p with { Vehicle = generator, Rest = [] } : p)],
            WorkSites = [.. intake.WorkSites, new("Монтаж", "Север", 1, generator)],
            Stock = [.. intake.Stock, new(cell.Serial, fuel.Warehouse, "Мастерская", StockKind.Battery, Spare: cell)],
            Deliveries = [.. intake.Deliveries, new(0, actor, new("Замена", fuel.Warehouse, cell.Serial, reserve))],
            WorkOrders = [.. intake.WorkOrders, new("Монтаж", "Монтаж", reserve, "battery", WorkKind.Replace,
                1_000_000, cell.Serial)]
        });
        replaced.Advance(39);
        Check.That(replaced.PartState(reserve, "battery").Serial == cell.Serial &&
            replaced.Inventory.Requests[0].Stage == StockStage.Arrived &&
            replaced.Jobs.Last() is { Stage: WorkStage.Waiting, Order.Kind: WorkKind.Inspect },
            "A full replacement resolves paused charging but cannot bypass the pending inspection.");
        using var fitted = Episode.Resume(replaced.Snapshot());
        fitted.Advance(16);
        Check.That(fitted.Inventory.Requests[0].Stage == StockStage.Ready &&
            fitted.Events.Count(e => e.Kind == "work-start") == 3, "Only the inspection needs another worker.");

        using var failed = Start(deliveries with
        {
            Vehicles = [.. setup.Vehicles.Select(v => v.Vehicle == light ? v with
            {
                Charges = 0, Conditions = [.. v.Conditions, new("payload", Durability: 0)]
            } : v)]
        });
        failed.SetExternalPower(generator, false);
        failed.Advance(13);
        Check.That(failed.Inventory.Requests.All(r => r.Stage == StockStage.Arrived &&
                r.Reason != null && r.Remaining == r.Order.Quantity) && Charges(failed) == 0 &&
            failed.View(actor).Stock.Destinations.All(d => d.Item != lamp.Item || d.Recipient == light),
            "A disabled generator or broken lamp must wait. An ordinary payload cannot receive lighting stock.");
    }

    private static void CatalogCamera(Catalog builds, Build truck, Scenario setup, ScheduledDelivery swap)
    {
        const string id = "second";
        var entry = new PartCatalog([]).Publish(truck, "camera", "Вторая камера").Parts.Single();
        var design = truck.Design;
        var copy = design.Get("camera") with { Id = id, Mount = "spare", Profile = entry.Profile };
        var wires = design.Connections.Where(c => c.From == "camera" || c.To == "camera").Select(c => c with
        {
            From = c.From == "camera" ? id : c.From, To = c.To == "camera" ? id : c.To
        });
        // Only the first camera still inherits the receiving machine's range.
        var pair = entry.Bind(truck, truck with
        {
            Version = 3, Camera = truck.Camera with { RangeMeters = 90 },
            Design = design with { Parts = [.. design.Parts, copy], Connections = [.. design.Connections, .. wires] }
        }, id);
        // The spare leaves automatic processing blank. The second camera spells out the same defaults.
        pair.Sensors[1] = pair.Sensors[1] with { Automatic = new(1, 0, 1) };
        string post = swap.Order.Recipient;
        var test = setup with
        {
            Vehicles = [.. setup.Vehicles.Select(v => v.Vehicle == post
                ? v with { Version = pair.Version, Conditions = [new(id, 0)] } : v)],
            WorkOrders = [.. setup.WorkOrders.Select(w => w.Item == swap.Order.Item ? w with { Part = id } : w)],
            Deliveries = [swap]
        };
        var catalog = builds with { Builds = [.. builds.Builds, pair] };
        using var run = Episode.Load(Scenario.Write(catalog), Scenario.Write(test));
        var spare = setup.Stock.Single(i => i.Id == swap.Order.Item).Spare;
        var first = run.PartState(post, "camera");
        var removed = run.PartState(post, id);
        run.Advance(55);
        using var resumed = Episode.Resume(run.Snapshot());
        Check.That(resumed.PartState(post, "camera") == first && resumed.PartState(post, id) == spare &&
            resumed.Inventory.Balances.Single(b => b.Item.Id == swap.Order.Item).Item.Spare == removed,
            "The catalog camera accepts the original spare without replacing its neighbor.");
        var inaccurate = pair with { Sensors = [pair.Sensors[0], pair.Sensors[1] with { ErrorM = 2 }] };
        var filtered = pair with { Sensors = [pair.Sensors[0], pair.Sensors[1] with { Automatic = new(Detect: .9) }] };
        foreach (var variant in new[] { inaccurate, filtered })
        {
            var changed = builds with { Builds = [.. builds.Builds, variant] };
            Check.That(!changed.Interchangeable(WorkOrder.Model(truck, "camera"), WorkOrder.Model(variant, id)),
                "Different measurement error or automatic processing prevents replacement.");
        }
    }
}
