namespace Nrtk;

static class PreparedServiceSwapChecks
{
    public static void Run()
    {
        string Read(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Scenario", file));
        var pass = Scenario.Read<Scenario>(Read("pass.json"));
        var catalog = FieldCatalog.Extend(Scenario.Read<Catalog>(Read("catalog.json")));
        var plan = PreparedEndurance.Create(pass, catalog, "Юг");
        string initial = Scenario.Write(plan);
        Build Pick(string name) => catalog.Builds.First(b => b.Origin?.Name == name && b.Version == 1);
        PlacementAssessment Inspect(Scenario source, string vehicle, Build build) =>
            PlacementAssessment.Inspect(source, source.Vehicles.Single(v => v.Vehicle == vehicle), build, catalog.Builds);
        Scenario Swap(Scenario source, string vehicle, Build build)
        {
            var result = Inspect(source, vehicle, build);
            return result.Result ?? throw new InvalidOperationException(result.Rejection);
        }
        void Load(Scenario source)
        {
            using var run = Episode.Load(Scenario.Write(catalog.ForScenario(source)), Scenario.Write(source));
        }
        foreach (var (name, total) in new[] { ("Кварц Башня", 4328L), ("Оникс Двойка", 4368L), ("Пирит", 4244L) })
        {
            var assessment = Inspect(plan, "Оборона 01", Pick(name));
            var changed = assessment.Result ?? throw new InvalidOperationException(assessment.Rejection);
            Load(changed);
            Check.That(Prices.Quote(changed, catalog, "Юг") is { Affordable: true } quote && quote.Total == total &&
                assessment.Warnings.Any(w => w.Contains("Обслуживание") && w.Contains("полную смету")) &&
                ReferenceEquals(changed.Goals, plan.Goals) && ReferenceEquals(changed.Actors, plan.Actors) &&
                ReferenceEquals(changed.Functions, plan.Functions) && ReferenceEquals(changed.Permissions, plan.Permissions) &&
                ReferenceEquals(changed.People, plan.People) && ReferenceEquals(changed.WorkSites, plan.WorkSites) &&
                ReferenceEquals(changed.SupplyRoutes, plan.SupplyRoutes) && ReferenceEquals(changed.Deliveries, plan.Deliveries),
                "The actual preparation swap loads with its complete revised price and disclosed support, preserving roster, rights, staff and logistics.");
        }
        Load(Swap(plan, "Оборона 02", Pick("Кварц Башня")));
        var armedScout = Swap(plan, "Оборона 09", Pick("Кварц Башня"));
        Load(armedScout);
        Check.That(armedScout.WorkOrders.Any(w => w.Vehicle == "Оборона 09" && w.Part == "payload") &&
            ReferenceEquals(armedScout.Functions, plan.Functions) && ReferenceEquals(armedScout.Permissions, plan.Permissions),
            "An originally unarmed standard slot gains fitted-component service without receiving free firing authority.");
        var reserve = Swap(plan, "Оборона · поддержка 1", Pick("Пирит"));
        Load(reserve);
        Check.That(!reserve.Stock.Any(s => s.Id == "Оборона · поддержка 1 · батарея"),
            "A purchased supporting reserve gains no new spare-battery entitlement.");

        var unarmed = Swap(plan, "Оборона 01", Pick("Пирит"));
        var rearmed = Swap(unarmed, "Оборона 01", Pick("Кварц Башня"));
        Load(rearmed);
        Check.That(rearmed.WorkOrders.Any(w => w.Vehicle == "Оборона 01" && w.Part == "payload") &&
            Prices.Quote(rearmed, catalog, "Юг").Total == 4328,
            "An intact standard unarmed package acquires service for the newly fitted payload on the next ordinary swap.");

        var root = plan.WorkOrders.Single(w => w.Vehicle == "Оборона 01" && w.Part == "hull");
        var payload = plan.WorkOrders.Single(w => w.Vehicle == "Оборона 01" && w.Part == "payload");
        var custom = root with { DurationUs = 270_000_000 };
        var extra = new WorkOrder("Моя проверка", root.Site, root.Vehicle, "camera", WorkKind.Inspect, 10_000_000);
        var authored = plan with
        {
            WorkOrders = [.. plan.WorkOrders.Select(w => w == root ? custom : w), extra],
            Stock = [.. plan.Stock.Select(s => s.Kind == StockKind.Consumable ? s with { Quantity = 2 } : s)],
            WorkSites = [plan.WorkSites[0] with { Slots = 3 }]
        };
        var kept = Swap(authored, "Оборона 01", Pick("Кварц Башня"));
        Load(kept);
        Check.That(kept.WorkOrders.Contains(custom) && kept.WorkOrders.Contains(extra) &&
            kept.Stock.Single(s => s.Kind == StockKind.Consumable).Quantity == 2 &&
            ReferenceEquals(kept.WorkSites, authored.WorkSites),
            "Edited and additional compatible work, material quantity and workshop capacity remain authored.");
        var deleted = plan with { WorkOrders = [.. plan.WorkOrders.Where(w => w != payload)] };
        var omitted = Swap(deleted, "Оборона 01", Pick("Кварц Башня"));
        Load(omitted);
        Check.That(!omitted.WorkOrders.Any(w => w.Id == payload.Id), "An authored deletion is not reinitialized by a swap.");

        void Reject(Scenario source, Build build, string reason)
        {
            string before = Scenario.Write(source);
            var assessment = Inspect(source, "Оборона 01", build);
            Check.That(assessment.Result == null && assessment.Rejection!.Contains(reason) && Scenario.Write(source) == before,
                $"Reject the incompatible authored dependency atomically: {reason}.");
        }
        Reject(plan with { WorkOrders = [.. plan.WorkOrders.Select(w => w == payload ? w with { DurationUs = 9_000_000 } : w)] },
            Pick("Пирит"), payload.Id);
        string spare = "Оборона 01 · батарея";
        Reject(plan with { Stock = [.. plan.Stock.Select(s => s.Id == spare
            ? s with { Spare = s.Spare! with { EnergyUj = 0 } } : s)] }, Pick("Оникс Двойка"), spare);
        var shared = new WorkOrder("Батарея для другой машины", root.Site, "Оборона 02", "battery",
            WorkKind.Replace, 45_000_000, spare);
        Reject(plan with { WorkOrders = [.. plan.WorkOrders, shared] }, Pick("Кварц Башня"), shared.Id);

        var scheduled = plan with { Deliveries = [.. plan.Deliveries, new(1_000_000, "Оборона · связь · борт",
            new("Моя поставка", "Резерв обороны", "Материалы для ремонта", "Оборона 01") { WorkId = payload.Id })] };
        Reject(scheduled, Pick("Пирит"), "Моя поставка");
        var scheduleKept = Swap(scheduled, "Оборона 01", Pick("Кварц Башня"));
        Load(scheduleKept);
        Check.That(ReferenceEquals(scheduleKept.Deliveries, scheduled.Deliveries),
            "A compatible authored schedule survives with the same identity, author, time and explicit work choice.");

        // A non-factory plan never receives generated stock or rewritten work.
        var ordinary = pass with
        {
            WorkSites = [new("Своя мастерская", pass.Goals[0].Side, 1)],
            WorkOrders = [new("Свой осмотр", "Своя мастерская", pass.Vehicles[0].Vehicle, "hull", WorkKind.Inspect, 1_000_000)]
        };
        var plain = Swap(ordinary, ordinary.Vehicles[0].Vehicle, Pick("Кварц Башня"));
        Load(plain);
        Check.That(ReferenceEquals(plain.Stock, ordinary.Stock) && ReferenceEquals(plain.WorkOrders, ordinary.WorkOrders),
            "An ordinary authored service plan keeps its own compatible work and stock.");
        using var saved = Episode.Load(Scenario.Write(catalog.ForScenario(rearmed)), Scenario.Write(rearmed));
        saved.Advance(1);
        using var resumed = Episode.Resume(saved.Snapshot());
        Check.That(saved.Snapshot() == resumed.Snapshot() && Scenario.Write(plan) == initial,
            "Revised real spare models and work choices archive exactly; all source plans remain immutable.");
    }
}
