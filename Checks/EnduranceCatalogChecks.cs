namespace Nrtk;

static class EnduranceCatalogChecks
{
    public static void Run()
    {
        string Read(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Scenario", file));
        var catalog = FieldCatalog.Extend(Scenario.Read<Catalog>(Read("catalog.json")));
        var options = PreparedEndurance.DefenseOptions(catalog);
        var entries = options.Select(b => EnduranceCatalogEntry.Inspect(b, false)).ToArray();
        Build Named(string name) => options.Single(b => b.Origin?.Name == name);
        var weapon = entries.Single(e => e.Build == Named("Кварц Клин"));
        var scout = entries.Single(e => e.Build == Named("Галечник"));
        Check.That(weapon.Preferred == EndurancePurpose.Weapons && weapon.Matches(EndurancePurpose.Weapons) &&
                !weapon.Matches(EndurancePurpose.Observation) && scout.Preferred == EndurancePurpose.Observation &&
                scout.Matches(EndurancePurpose.Observation) && !scout.Matches(EndurancePurpose.Weapons),
            "The opening purchase separates an actual point weapon from an unarmed camera platform, even though the weapon also has observation.");
        Check.That(entries.All(e => e.Matches(EndurancePurpose.All)) &&
                entries.All(e => Enum.GetValues<EndurancePurpose>().Except([EndurancePurpose.All]).Any(e.Matches)) &&
                entries.All(e => e.Price == Prices.Quote(e.Build).Total && e.Role.Length > 0),
            "Every eligible platform remains discoverable by a useful purpose and in All; row prices use the ordinary equipment quote.");

        var custom = scout.Build with { Id = "Мой тепловой дозор", Version = 7, Sensors = [new(SensorChannel.Heat)] };
        var saved = EnduranceCatalogEntry.Inspect(custom, true);
        var library = catalog with { Builds = [.. catalog.Builds, custom] };
        Check.That(PreparedEndurance.DefenseOptions(library).Contains(custom) && saved.Name == custom.Id &&
                saved.Build.Version == 7 && saved.Personal && saved.Role.Contains("Тепловизор") &&
                !saved.Role.Contains("Камера") && saved.Matches(EndurancePurpose.Observation),
            "A renamed saved version keeps its exact name/version and changed sensor role despite retaining its old origin and appearance.");

        var load = weapon.Build.PayloadOptions().Single();
        var empty = weapon.Build with { Payloads = [load with { Charges = 0 }] };
        var emptyEntry = EnduranceCatalogEntry.Inspect(empty, true);
        Check.That(emptyEntry.Matches(EndurancePurpose.Weapons) && emptyEntry.Brief.Contains("нет зарядов"),
            "An empty fitted weapon stays findable as hardware, while its real missing charges are explained rather than falsely making it ready.");
        var screen = load with
        {
            Effect = load.Effect with
            {
                Load = load.Effect.Load with { Name = "Завеса" },
                Impact = new(0, 0, 20, Zone: new(8_000_000, 0, .3))
            }
        };
        var changed = weapon.Build with { Id = "Моя завеса", Payloads = [screen] };
        changed.Validate();
        var support = EnduranceCatalogEntry.Inspect(changed, true);
        Check.That(support.Matches(EndurancePurpose.Support) && !support.Matches(EndurancePurpose.Weapons) &&
                support.Role.Contains("Завеса") && support.Preferred == EndurancePurpose.Support,
            "Replacing a saved build's destructive effect with a screen changes its browsing purpose without trusting its old weapon appearance.");
        var combined = changed with { Payloads = [load, screen] };
        combined.Validate();
        var multi = EnduranceCatalogEntry.Inspect(combined, true);
        Check.That(multi.Matches(EndurancePurpose.Weapons) && multi.Matches(EndurancePurpose.Support) &&
                !multi.Matches(EndurancePurpose.Observation) && multi.Role.Contains("орудие") && multi.Role.Contains("Завеса"),
            "A genuine combined weapon and support suite is available under both relevant purposes, not reduced to a nominal kit.");

        Console.WriteLine($"Purpose browsing: {entries.Length} eligible, " + string.Join(", ",
            Enum.GetValues<EndurancePurpose>().Select(p => $"{p} {entries.Count(e => e.Matches(p))}")));
    }
}
