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

        // A disconnected deck generator holds fuel even with no draw. Its old tank
        // travels back in the same stock slot while the new one is on the vehicle.
        var builds = Scenario.Read<Catalog>(catalog);
        int index = Array.FindIndex(builds.Builds, b => b.Id == "Гранит" && b.Version == 1);
        var truck = builds.Builds[index];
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
            split.Events.Count(e => e.Kind == "work-end") == 1 && split.PartState(reserve, "battery").EnergyUj > energy &&
            split.Snapshot() == takingOver.Snapshot() && split.Snapshot() == charging.Snapshot(),
            "The paid handover and remaining charge finish once, exactly when the second worker goes on break.");

        using var recalled = Start(shifts with
        {
            Deliveries = [.. shifts.Deliveries, new(28_000_000, actor, shifts.Deliveries[0].Order with { Cancel = true })]
        });
        recalled.Advance(28);
        Check.That(recalled.Jobs is [{ Stage: WorkStage.Cancelled, RemainingUs: 2_000_000 }] &&
            recalled.People.Single(p => p.Id == "Смена") is { Job: null, EffortUs: 500_000 } &&
            recalled.PartState(reserve, "battery").EnergyUj == energy && recalled.Inventory.Requests[1].Remaining == 10,
            "Recall during handover releases the worker without undoing actual labor, fuel delivery or charge.");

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
}
