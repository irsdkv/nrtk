namespace Nrtk;

static class PriceChecks
{
    public static void Run()
    {
        string Read(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Scenario", file));
        var catalog = Scenario.Read<Catalog>(Read("catalog.json"));
        var scenario = Scenario.Read<Scenario>(Read("pass.json"));
        var starter = catalog.Builds[0];
        var quote = Prices.Quote(starter);
        var vehicle = scenario.Vehicles[0];
        string side = scenario.SideOf(vehicle.Vehicle);
        Check.That(quote.Total == 219 && quote.Lines.Count(l => l.Serial != null) == starter.Design.Parts.Length &&
            quote.Lines.Single(l => l.Serial == Spare.OriginalSerial(starter.Id, "generator")).Amount == 15,
            "The starter includes the detached generator, twenty ml of fuel and four loads at three each.");
        var partial = vehicle with { Charges = 1, Conditions = [new("generator", FuelMl: 2.5m), new("battery", EnergyUj: 0)] };
        Check.That(Prices.Quote(starter, partial).Delta(quote) == -9 - 17,
            "Round fractional fuel up, count actual charges and rate a rechargeable battery by capacity.");
        var second = starter.Effect with { Load = new("Другая", 10, 1), Impact = new(1, 0, 3) };
        var two = starter with { Payloads = [new("payload", starter.Effect, 2), new("payload", second, 3)] };
        var oneLeft = vehicle with { PayloadCharges = [new("payload", second.Load.Name, 1)] };
        Check.That(Prices.Quote(two, oneLeft).Delta(Prices.Quote(two)) == -10,
            "An explicit override changes only that option, keeping the other load on the same device.");

        var changed = starter with
        {
            Id = "Копия", Version = 87, Design = starter.Design with
            {
                Parts = [.. starter.Design.Parts.Select(p => p with
                {
                    Profile = p.Profile with { Name = "Общий профиль", Skin = "#FF00FF" }
                })]
            }
        };
        Check.That(Prices.Quote(changed).Total == quote.Total &&
            Prices.Quote(starter with { Design = starter.Design.Move("camera", null, null, new(3, 5, 1)) }).Total == quote.Total,
            "Renaming, appearance and detachment cannot reduce the purchased value.");
        var enhanced = starter with { Camera = starter.Camera with { RangeMeters = 450 } };
        Check.That(Prices.Quote(enhanced).Delta(quote) > 0 &&
            Prices.Quote(starter with { Sensors = [new(SensorChannel.Visual, RangeM: 450)] }).Total == Prices.Quote(enhanced).Total,
            "Use the effective channel settings, including overrides.");
        var large = starter with { Assembly = starter.Assembly with { Charges = int.MaxValue } };
        Check.That(Prices.Quote(large).Total == 207 + 3L * int.MaxValue,
            "A custom loadout must not roll over the price counter.");
        foreach (var preset in FieldCatalog.All)
        {
            var build = FieldCatalog.Create(preset);
            var price = Prices.Quote(build);
            Check.That(price.Lines.All(l => l.Amount > 0) &&
                price.Lines.Count(l => l.Serial != null) == build.Design.Parts.Length,
                $"Price every real component of {preset.Name} exactly once.");
        }

        var capped = scenario with { Budget = new(side, quote.Total) };
        var exact = Prices.Quote(capped, catalog, side);
        using var episode = Episode.Load(Scenario.Write(catalog), Scenario.Write(capped));
        using var copy = Episode.Resume(episode.Snapshot());
        Check.That(exact is { Remaining: 0, Affordable: true } && copy.Scenario.Budget == capped.Budget &&
            Prices.Quote(capped, catalog, scenario.Goals[1].Side).Limit == null,
            "Only the selected side pays, independent of point of view. An exact fit survives a checkpoint.");
        var manual = starter with { Sensors = [starter.Sensors[0] with { Automatic = new(1, 0, 1) }] };
        var classified = starter with { Sensors = [starter.Sensors[0] with { Automatic = new(Classify: 1) }] };
        Check.That(Prices.Quote(manual).Delta(quote) == 0 && Prices.Quote(classified).Delta(quote) == 2,
            "Only non-default processing changes the channel price.");
        Reject(capped, new(2, [classified]), "Не хватает 2 ед.");
        var over = capped with { Budget = new(side, quote.Total - 1), PlayerSide = scenario.Goals[1].Side };
        Check.That(Prices.Quote(over, catalog, side) is { Remaining: -1, Affordable: false }, "Preview the shortfall.");
        Reject(over, catalog, "Не хватает 1 ед.");
        Reject(capped, new(2, [enhanced]), "Не хватает");
        Reject(capped with { Vehicles = [vehicle with { Version = 2 }, scenario.Vehicles[1]] }, catalog, "Не хватает");
        Reject(capped with { Budget = new(side, 0) }, catalog, "бюджет");
        Reject(capped with { Budget = new("Нет стороны", 100) }, catalog, "бюджет");
        using var uncapped = Episode.Load(Scenario.Write(new Catalog(2, [enhanced])), Scenario.Write(scenario));

        var service = Scenario.Read<Scenario>(Read("service.json"));
        long machines = service.Vehicles.Where(v => service.SideOf(v.Vehicle) == side)
            .Sum(v => Prices.Quote(catalog.Builds.Single(b => b.Id == v.BuildId && b.Version == v.Version), v).Total);
        var all = Prices.Quote(service, catalog, side);
        Check.That(all.Total == machines + 22 + 24 + 30 + 2 * 5 + 3 * 3 &&
            all.Lines.All(l => l.Item != "Сменщик С") &&
            all.Lines.Where(l => l.Serial != null).GroupBy(l => l.Serial).All(g => g.Count() == 1),
            "Count only the side's machines, spares, fuel, materials and lights. No people, reserve aliases or trips.");
        var stocked = service with { Budget = new(side, all.Total) };
        using var stockedRun = Episode.Load(Scenario.Write(catalog), Scenario.Write(stocked));
        var target = stocked.Vehicles[0];
        var upgrade = catalog.Builds.Single(b => b.Id == target.BuildId && b.Version == 2);
        var proposed = PlacementAssessment.Inspect(stocked, target, upgrade, catalog.Builds).Result!;
        var preview = Prices.Quote(proposed, catalog, side);
        long extra = Prices.Quote(upgrade, target).Delta(Prices.Quote(starter, target));
        Check.That(extra > 0 && preview.Delta(all) == extra && preview.Remaining == -extra &&
            Prices.Quote(stocked, catalog, side).Remaining == 0,
            "Preview a swap above the cap without losing existing stock or changing the editable original.");
        Reject(proposed, catalog, $"Не хватает {extra} ед.");
        var spare = new StockItem("Ещё", "Склад С", "Мастерская", StockKind.Module,
            Spare: new("Запас", WorkOrder.Model(starter, "generator"), 12, 500_000_000));
        Reject(stocked with { Stock = [.. stocked.Stock, spare] }, catalog, "Не хватает 20 ед.");

        static void Reject(Scenario plan, Catalog library, string reason)
        {
            try
            {
                using var invalid = Episode.Load(Scenario.Write(library), Scenario.Write(plan));
                throw new Exception("The edited scenario bypassed the budget.");
            }
            catch (InvalidDataException error) when (error.Message.Contains(reason)) { }
        }
    }
}
