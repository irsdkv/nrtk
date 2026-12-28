namespace Nrtk;

static class EquipmentIndexChecks
{
    public static void Run()
    {
        var supplied = Scenario.Read<Catalog>(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Scenario", "catalog.json")));
        FieldPreset scout = new("ripsaw", "RIPSAW M3", "США", "След", "Разведка", "Игровой пример",
            FrameKind.Tracks, KitKind.Scout, 2, 1.4, 66, 20, 3, 200, 190, [SensorChannel.Visual], Variant: "Обзор");
        FieldPreset cargo = scout with { Name = "Путь", Role = "Перевозка", Kit = KitKind.Cargo, Variant = "Груз" };
        FieldPreset drone = scout with { SourceId = "air-mavic3", Original = "DJI Mavic 3", Name = "Высь",
            Country = "Китай", Frame = FrameKind.Copter, Variant = null };
        FieldPreset sensor = scout with { SourceId = "sensor-rf360", Original = "RF-360", Name = "Дозор",
            Country = "Германия / США", Frame = FrameKind.Mast, SpeedMps = 0, Variant = null };
        FieldPreset[] presets = [scout, cargo, drone, sensor];

        var example = supplied.Get("Гранит", 1);
        var prior = example with { Id = scout.BuildId };
        var copy = FieldCatalog.Create(drone) with { Id = "Моя версия", Appearance = null };
        var versions = new Catalog(2, [prior, prior with { Id = $"{prior.Id} (образец 2)" }, copy]);
        var draft = example with { Id = copy.Id };
        var drafts = new Catalog(2, [draft, example with { Id = cargo.BuildId }]);
        var full = FieldCatalog.Extend(supplied, versions, presets);
        var index = new EquipmentIndex(full, versions, drafts);
        var ground = index.Find(EquipmentSource.Field, FieldDomain.Ground).Single();
        var actual = ground.Variants.Single(b => b.Origin!.Variant == "Обзор");
        var ready = new Catalog(2, [.. full.Builds, .. versions.Builds]);
        Check.That(ready.Get(prior.Id, prior.Version).Origin == null &&
            ready.Get(actual.Id, actual.Version).Origin!.BuildId == scout.BuildId &&
            ready.Get(cargo.BuildId, cargo.Version).Origin!.Variant == "Груз",
            "Only the colliding preset moves. A pinned player build and a same-name draft retain their identities.");
        var revised = versions.Publish(actual with { Version = actual.Version + 1 });
        Check.That(FieldCatalog.Extend(supplied, revised, presets).Get(actual.Id, actual.Version).Origin == actual.Origin,
            "Publishing a new version of a disambiguated preset cannot invalidate the original scenario pin.");

        var fields = index.Find(EquipmentSource.Field).ToArray();
        Check.That(fields.Length == 3 && ground.Variants.Length == 2 &&
            fields.SelectMany(f => f.Variants).Count() == presets.Length &&
            fields.All(f => f.Variants.All(b => b.Origin!.Domain == f.Domain)) &&
            index.Find(EquipmentSource.Example).SelectMany(f => f.Variants).SequenceEqual(supplied.Builds),
            "Group only the original variants and keep every game example accessible with its exact version.");
        Check.That(index.Find(EquipmentSource.Published, query: "мавик").Single().Variants.Single() == copy &&
            index.Find(EquipmentSource.Draft, query: copy.Id).Single().Variants.Single() == draft &&
            !index.Find(EquipmentSource.Field, query: copy.Id).Any(),
            "A renamed copy keeps source aliases, and the draft with the same key remains a distinct selection.");
        Check.That(index.Find(EquipmentSource.Field, query: " РИПСО  гусеничное перевозка ").Single()
                .Variants.Single().Origin!.Name == cargo.Name &&
            index.Find(EquipmentSource.Field, query: "маВик").Single().Domain == FieldDomain.Air &&
            index.Find(EquipmentSource.Field, query: "rf360").Single().Domain == FieldDomain.Device &&
            !index.Find(EquipmentSource.Field, query: "обзор груз").Any(),
            "Search original names, aliases, roles and chassis within a single matching variant.");
        Check.That(index.Find(EquipmentSource.Field, country: "США").Count() == 2 &&
            index.Find(EquipmentSource.Field, country: "Германия").Single().Domain == FieldDomain.Device &&
            !index.Find(EquipmentSource.Field, country: "Герм").Any(),
            "A country selection matches either origin country exactly, without selecting substrings.");

        var catalog = new EquipmentIndex(FieldCatalog.Extend(supplied), versions, drafts);
        // The catalog opens the first variant on the first result card. Both siblings
        // share the original title, even when it includes a specific model number.
        string?[] FirstCard(string query, string? country = null) => catalog.Find(EquipmentSource.Field,
            query: query, country: country).First().Variants.Select(b => b.Origin!.Variant).ToArray();
        Check.That(FirstCard("m30t").SequenceEqual(["M30T", "M30"]) &&
            FirstCard("S350F").SequenceEqual(["S350F", "S350"]) &&
            FirstCard("Wingman 105").SequenceEqual(["105", "103"]) &&
            FirstCard("RF-360T", "США").SequenceEqual(["RF-360T", "RF-360"]) &&
            FirstCard("тень V4 Про").SequenceEqual(["V4 Про", "V4"]),
            "A specific model must open ahead of matches found only in the shared family title.");
        Check.That(FirstCard("Wingman").SequenceEqual(["103", "105"]) &&
            FirstCard("Supercam S350 / S350F").SequenceEqual(["S350", "S350F"]) &&
            FirstCard("RF-360").SequenceEqual(["RF-360", "RF-360T"]),
            "Broad or tied searches keep all matching variants in authored order.");

        Check.That(FirstCard("Reliant РАЗВЕДКА", "Германия").SequenceEqual(["ISR"]) &&
            FirstCard("Reliant развед").SequenceEqual(["ISR", "AUSA 2025"]) &&
            FirstCard("Reliant разведчик тепловизор").SequenceEqual(["ISR"]) &&
            !catalog.Find(EquipmentSource.Field, query: "AUSA тепловизор").Any() &&
            catalog.Find(EquipmentSource.Field, FieldDomain.Air, "разведчик").Any(f => f.Variants[0].Origin!.SourceId != "air-reliant") &&
            FirstCard("PackBot наблюдение").Length == 1 &&
            !catalog.Find(EquipmentSource.Field, query: "MAARS наблюдение").Any(),
            "Match scout and observation roles without classifying every driving camera as a scout. A shared title keeps its literal matches.");

        var warm = copy with { Sensors = [new(SensorChannel.Heat, Part: copy.Design.Owner(FunctionKind.Camera)!.Id)] };
        var missing = warm with { Sensors = [new(SensorChannel.Heat, Part: "missing")] };
        var edited = new EquipmentIndex(supplied, new(2, [warm]), new(2, [missing]));
        Check.That(edited.Find(EquipmentSource.Published, query: "мавик тепловизор").Single().Variants.Single() == warm &&
            !edited.Find(EquipmentSource.Published, query: "наблюдение").Any() &&
            !edited.Find(EquipmentSource.Draft, query: "тепловизор").Any() &&
            edited.Find(EquipmentSource.Draft, query: missing.Id).Single().Variants.Single() == missing,
            "Search the current sensor binding, not the source kit or incomplete channels in a same-key draft.");

        var originals = catalog.Find(EquipmentSource.Field).ToArray();
        Check.That(originals.Length == FieldCatalog.All.DistinctBy(p => p.SourceId).Count() &&
            originals.SelectMany(f => f.Variants).Select(b => (b.Id, b.Version)).ToHashSet()
                .SetEquals(FieldCatalog.All.Select(p => (p.BuildId, p.Version))),
            "All authored families and every exact playable variant must remain discoverable.");
    }
}
