namespace Nrtk;

static class PreparedEnduranceChecks
{
    public static void Run()
    {
        const long second = 1_000_000;
        string Read(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Scenario", file));
        var pass = Scenario.Read<Scenario>(Read("pass.json"));
        var catalog = FieldCatalog.Extend(Scenario.Read<Catalog>(Read("catalog.json")));
        string original = Scenario.Write(pass);
        var roster = PreparedEndurance.DefaultDefenders(catalog);
        var plan = PreparedEndurance.Create(pass, catalog, "Юг", roster);
        var quote = Prices.Quote(plan, catalog, "Юг");
        var material = plan.Stock.Single(i => i.Kind == StockKind.Consumable);
        Check.That(quote.Total == 4316 && material.Quantity == roster.Length &&
            plan.WorkOrders.Where(w => w.Kind == WorkKind.Repair).All(w => w.Item == material.Id) &&
            plan.WorkOrders.Any(w => w.Kind == WorkKind.Repair && w.Part == "payload") &&
            plan.WorkOrders.Any(w => w.Kind == WorkKind.Repair && w.Vehicle == "Оборона · связь"),
            "The same ten paid materials and unchanged complete quote support actual component choices, including purchased support machines.");
        Check.That(plan.DurationUs == 3_600 * second && plan.IntervalUs == second &&
            plan.Contest is { Kind: BattleKind.Endurance, CaptureSeconds: 45 } &&
            quote is { Affordable: true, Limit: PreparedEndurance.BudgetLimit } &&
            Prices.Quote(plan, catalog, "Север").Total > 3 * quote.Limit && Scenario.Write(pass) == original,
            "The separate one-hour economy battle keeps the real clock, finite materially larger opposition and a fixed affordable cap.");
        var selected = plan.Goals.Single(g => g.Side == "Юг").Vehicles!;
        Check.That(selected.Length == roster.Length && selected.All(v =>
                !plan.Stock.Any(i => i.Kind == StockKind.Equipment && i.Id == v)) &&
            plan.Stock.Count(i => i.Kind == StockKind.Equipment && plan.SideOf(i.Id) == "Юг") == 4 &&
            plan.People is [{ Technician: true }, { Technician: true }] &&
            plan.WorkOrders.Any(w => w.Kind == WorkKind.Replace) && plan.WorkOrders.Any(w => w.Kind == WorkKind.Repair),
            "Protected platforms start on the map. Purchased supporting reserves, energy swaps and staffed repairs are explicit and do not create extra lives.");
        var large = PreparedEndurance.Create(pass, catalog, null, minutes: 180,
            attackerCount: PreparedEndurance.MaxMachines - roster.Length - 6);
        Check.That(large.Vehicles.Length == 300 && large.Actors.Length == 300 &&
            large.Stock.Where(i => i.Kind == StockKind.Equipment).All(i => i.Quantity == 1) &&
            large.Deliveries.All(d => d.AtUs < large.DurationUs) &&
            large.Actors.Where(a => large.Stock.Any(i => i.Kind == StockKind.Equipment && i.Id == a.Vehicle))
                .All(a => a is { Local: true, Human: false, Role: ActorRole.Onboard }),
            "Three hours may use 300 distinct finite machines, with inactive local reserve programs rather than 300 simultaneous deployments.");
        var edited = roster[0] with { Id = "Своя сборка", Version = 2 };
        var personal = catalog with { Builds = [.. catalog.Builds, edited] };
        var changed = PreparedEndurance.Create(pass, personal, "Юг", [edited, .. roster.Skip(1)]);
        Check.That(changed.Vehicles[0] is { BuildId: "Своя сборка", Version: 2 } &&
            Prices.Quote(changed, personal, "Юг").Total == quote.Total,
            "A published custom version is pinned as chosen; its complete quote includes the same real incidental resources.");
        var initialOnly = PreparedEndurance.Create(pass, catalog, null, attackerCount: 12);
        using var minimum = Episode.Load(Scenario.Write(catalog.ForScenario(initialOnly)), Scenario.Write(initialOnly));
        Check.That(minimum.Machines.Count(m => m.Side == "Север") == 12,
            "The explicitly chosen initial-only opposition needs no nonexistent attacking warehouse or reserve authority.");
        Reject(() => PreparedEndurance.Create(pass, catalog, "Юг", roster[..9]), "от 10");
        Reject(() => PreparedEndurance.Create(pass, catalog, "Юг", minutes: 59), "60");
        var aircraft = catalog.Builds.First(b => b.Flight != null);
        Reject(() => PreparedEndurance.Create(pass, catalog, "Юг", [aircraft, .. roster.Skip(1)]), "наземная");
        var expensive = roster.OrderByDescending(b => Prices.Quote(b).Total).First();
        var over = PreparedEndurance.Create(pass, catalog, "Юг", Enumerable.Repeat(expensive, 16).ToArray());
        Check.That(!Prices.Quote(over, catalog, "Юг").Affordable,
            "The picker can preview an over-cap complete choice without raising the budget.");
        Reject(() => Episode.Load(Scenario.Write(catalog.ForScenario(over)), Scenario.Write(over)), "бюджет");

        // Short ordinary-clock fixture: only one real dispatch's logistics times are shortened.
        // It protects composition/continuation; it does not stand in for a one-hour playthrough.
        var first = plan.Deliveries.First(d => d.Author == "Атака · старший");
        var fixture = plan with
        {
            Deliveries = [first with { AtUs = second }],
            SupplyRoutes = [.. plan.SupplyRoutes.Select(r => r.Recipient == first.Order.Recipient
                ? r with { PreparationUs = second, TransportUs = 2 * second } : r)]
        };
        using var run = Episode.Load(Scenario.Write(catalog.ForScenario(fixture)), Scenario.Write(fixture));
        Check.That(run.Machines.GroupBy(m => m.Side).All(g => g.Count() == 12),
            "Both sides begin with twelve actual deployed machines; the rest are finite stock.");
        string actor = fixture.Actors.Single(a => a.Vehicle == first.Order.Recipient).Actor;
        run.Advance(3);
        Check.That(!run.Machines.Any(m => m.Vehicle == first.Order.Recipient) &&
            !run.EventsFor(actor).Any(e => e.Input != null),
            "No absent reserve actor participates before transport and admission.");
        using var resumed = Episode.Resume(run.Snapshot());
        run.Advance(5);
        resumed.Advance(5);
        Check.That(run.Machines.Any(m => m.Vehicle == first.Order.Recipient) &&
            run.EventsFor(actor).Any(e => e.Input?.Self is { SampleUs: >= 4 * second }) &&
            run.Snapshot() == resumed.Snapshot(),
            "The composed reserve acts from actual post-arrival samples and resumes exactly through its first admission.");
        Check.That(run.Machines.Any(m => m.Flight is { Landed: false } && m.Z > 1) &&
            run.Machines.Any(m => fixture.Vehicles.Single(v => v.Vehicle == m.Vehicle).Start.Position != m.Pose.Position),
            "The initial force has real ground movement and active airborne observation rather than decorative machines.");

        // Losing the first fighting platform must not remove every legitimate way
        // to request the already purchased reserve and repair material.
        var firstDefender = plan.Vehicles.Single(v => v.Vehicle == selected[0]);
        var noLead = fixture with { Vehicles = [.. fixture.Vehicles.Select(v => v == firstDefender
            ? v with { Conditions = [new(roster[0].Design.Root.Id, Durability: 0)] } : v)] };
        using var recovery = Episode.Load(Scenario.Write(catalog.ForScenario(noLead)), Scenario.Write(noLead));
        recovery.Advance(2);
        var rootWork = noLead.WorkOrders.Single(w => w.Vehicle == selected[0] &&
            w.Part == roster[0].Design.Root.Id && w.Kind == WorkKind.Repair);
        var order = new StockOrder("Ремонт по запросу связи", material.Warehouse, material.Id, selected[0])
            { WorkId = rootWork.Id };
        Check.That(recovery.RequestStock("Оборона · старший", order) != null &&
            recovery.RequestStock("Оборона · связь · борт", order) == null,
            "A destroyed local fighting lead cannot issue commands; the separately authorized surviving communications actor can request purchased support.");
        recovery.Advance(2);
        Check.That(recovery.Inventory.Requests.Any(r => r.Order.Id == order.Id &&
                r.Author == "Оборона · связь · борт" && r.Stage == StockStage.Preparing),
            "The warehouse actually authorizes and prepares that finite material request through the ordinary service path.");

        // A short service fixture isolates the repair effect from ordinary shooting
        // and depletion. Product delivery/work durations remain unchanged above.
        var battery = roster[0].Design.Parts.First(p => p.Profile.Kind == PartKind.Battery);
        var batteryWork = plan.WorkOrders.Single(w => w.Vehicle == selected[0] &&
            w.Part == battery.Id && w.Kind == WorkKind.Repair);
        var service = plan with
        {
            Actors = [.. plan.Actors.Select(a => a with { Charter = "Жди" })], Deliveries = [],
            Vehicles = [.. plan.Vehicles.Select(v => v.Vehicle == selected[0] ? v with
                { Conditions = [new(battery.Id, Durability: 0, EnergyUj: 0)] } : v)],
            Stock = [.. plan.Stock.Select(i => i == material ? i with { Quantity = 1 } : i)],
            SupplyRoutes = [.. plan.SupplyRoutes.Select(r => r with { PreparationUs = second, TransportUs = second })],
            WorkOrders = [.. plan.WorkOrders.Select(w => w with { DurationUs = second })]
        };
        using var repair = Episode.Load(Scenario.Write(catalog.ForScenario(service)), Scenario.Write(service));
        var before = repair.PartState(selected[0], battery.Id);
        int charges = repair.Machines.Single(m => m.Vehicle == selected[0]).Charges;
        Reject(() => Episode.Load(Scenario.Write(catalog.ForScenario(service)), Scenario.Write(service with
        {
            Deliveries = [new(second, "Оборона · связь · борт", order with { WorkId = null })]
        })), "Выберите работу");
        Check.That(repair.RequestStock("Оборона · связь · борт", order with
            { Id = "Батарея · ремонт", WorkId = batteryWork.Id }) == null, "A surviving authorized actor submits the selected fitted-component repair.");
        repair.Advance(5);
        var after = repair.PartState(selected[0], battery.Id);
        Check.That(after.Durability == battery.Profile.Resistance.Durability && after.Serial == before.Serial &&
            after.EnergyUj == 0 && repair.Machines.Single(m => m.Vehicle == selected[0]).Charges == charges &&
            repair.Jobs is [{ Stage: WorkStage.Completed }] &&
            repair.Inventory.Balances.Single(b => b.Item.Id == material.Id).Free == 0,
            "One real material repairs the selected component without creating energy, ammunition or another serial.");
        Check.That(repair.RequestStock("Оборона · связь · борт", order with
            { Id = "Материал исчерпан", WorkId = rootWork.Id }) == null, "A later request still uses ordinary warehouse validation.");
        repair.Advance(2);
        Check.That(repair.Inventory.Requests.Length == 1 && repair.Jobs.Length == 1,
            "Depleted material cannot start another repair.");
    }

    private static void Reject(Action action, string reason)
    {
        try { action(); }
        catch (InvalidDataException error)
        {
            Check.That(error.Message.Contains(reason), $"Explain the rejected choice: {error.Message}");
            return;
        }
        throw new InvalidOperationException("The invalid battle choice was accepted.");
    }
}
