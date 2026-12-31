namespace Nrtk;

static class FieldGroundChecks
{
    public static void Run()
    {
        // Source coverage is independent of the number of playable variants per family.
        string[] sources =
        [
            "bobr", "courier", "frog", "hedgehog", "roy", "depesha", "baggi", "impuls", "marker",
            "uran6", "uran9", "uran14", "ratel_s", "gnom", "targan", "volia", "pegas", "khartia",
            "workshop5", "lynx", "lyut", "termit", "ratel_m", "ratel_h", "ratel_x", "protector",
            "nerva", "gereon", "barakuda", "themis", "viking", "hunter", "mv4", "mv10", "mrcv",
            "packbot525", "centaur", "vision60", "maars", "mutt", "wolf", "ripsaw", "centurio",
            "trx", "karakal", "nerekhta", "omich", "vatag", "konyk_one", "barkan", "acrob",
            "tmr-khan", "aslan", "kaplan", "alpar"
        ];
        var ground = FieldCatalog.All.Where(p => p.Domain == FieldDomain.Ground).ToLookup(p => p.SourceId);
        Check.That(sources.ToHashSet().SetEquals(ground.Select(g => g.Key)), "Ground families, including both workshops.");
        foreach (var family in ground)
        {
            Check.That(family.All(p => p.SpeedMps > 0 && p.Frame switch
            {
                FrameKind.Legs => p.Count == 4,
                FrameKind.Wheels => p.Count is 4 or 6 or 8,
                FrameKind.Tracks => p.Count >= 0 && p.Count % 2 == 0,
                _ => false
            }), $"Invalid ground chassis: {family.Key}");
            Check.That(family.DistinctBy(p => (p.Frame, p.Kit, p.CapacityKg, p.SpeedMps, p.RangeM,
                p.Minutes, p.Charges, string.Join(',', p.Channels))).Count() == family.Count(),
                $"Variants must differ in play: {family.Key}");
        }

        FieldPreset Find(string source, string? variant = null) => ground[source].Single(p => p.Variant == variant);
        var cargo = Find("gnom", "Грузовой");
        var tow = Find("gnom", "ЛМ");
        var carrier = FieldCatalog.Create(Find("gnom", "НД-Розвідник"));
        Check.That(ground["gnom"].Count() == 11 && cargo is { Frame: FrameKind.Wheels, Count: 4 }
            && FieldCatalog.Create(cargo).Design.OnBoard("cargo") && tow.Frame == FrameKind.Tracks
            && FieldCatalog.Create(tow).Design.Towed("cargo") && carrier.Design.Linked("controller", "cradle", Service.Control)
            && carrier.Design.Owner(FunctionKind.Payload) == null, "Cargo, trailer and aircraft mount are separate assemblies.");
        Check.That(ground["gnom"].Where(p => p.Kit == KitKind.Drop).Select(p => p.Charges).Order().SequenceEqual([1, 2, 5]),
            "Alternative tray capacities must not be added together or inferred from the photographed load.");

        var wheels = Find("depesha", "Колёсный 2025");
        var tracks = Find("depesha", "Гусеничный 2025");
        var legs = Find("vision60", "Обзорный");
        Check.That(wheels.CapacityKg > tracks.CapacityKg && legs.Frame == FrameKind.Legs
            && FieldCatalog.Create(wheels).Drive.RoughSpeedFactor < FieldCatalog.Create(tracks).Drive.RoughSpeedFactor
            && FieldCatalog.Create(tracks).Drive.RoughSpeedFactor < FieldCatalog.Create(legs).Drive.RoughSpeedFactor,
            "Chassis changes must affect movement on rough ground.");
        var presets = ground.SelectMany(family => family).ToArray();
        foreach (var preset in new[] { presets.MinBy(p => p.MassKg)!, presets.MaxBy(p => p.MassKg)! })
        {
            var build = FieldCatalog.Create(preset);
            Check.That(build.Design.Parts.Where(part => !part.Cargo).All(part =>
            {
                var resistance = part.Profile.Resistance;
                var contact = resistance.Contact;
                double gentle = contact.Damage(preset.MassKg * 4);
                return contact.Damage(preset.MassKg) == 0 && gentle > 0 &&
                    gentle < resistance.Durability * .1 &&
                    contact.Damage(preset.MassKg * 25) > resistance.Durability * .6 &&
                    contact.Damage(preset.MassKg * 36) >= resistance.Durability * (1 - 1e-12);
            }), $"{preset.Name}: game mass must not turn a gentle bump into a fatal hit; serious crashes still damage fitted receivers.");
        }
        var authored = FieldCatalog.Create(wheels);
        var hull = authored.Design.Root;
        var custom = authored with { Design = authored.Design with
        {
            Parts = [.. authored.Design.Parts.Select(part => part == hull ? part with
                { Profile = part.Profile with { Resistance = part.Profile.Resistance with { Contact = new(.07, 19) } } } : part)]
        } };
        var restored = Scenario.Read<Catalog>(Scenario.Write(new Catalog(2, [custom])));
        Check.That(FieldCatalog.Extend(restored).Get(custom.Id, custom.Version).Design.Root.Profile.Resistance.Contact
            == new ContactProfile(.07, 19), "Loading or extending an authored catalog cannot retune its contact profile.");
        Check.That(Find("ratel_m").Count == 4 && ground["ratel_h"].All(p => p.Count == 6)
            && Find("vatag").Count == 8 && Find("wolf", "Low Ground Pressure").Frame == FrameKind.Tracks,
            "Keep the photographed axle layouts and tracked conversion.");

        var rescue = FieldCatalog.Create(Find("courier", "Эвакуационный"));
        Check.That(rescue.Design.Get("cargo").Profile.Resistance.Contact == new ContactProfile(.02, 5),
            "Cargo retains its own contact profile after leaving the ground carrier.");
        var roller = FieldCatalog.Create(Find("courier", "Катковый трал"));
        var observation = FieldCatalog.Create(Find("trx"));
        Check.That(ground["courier"].Count() == 9 && rescue.Design.Get("cargo").Profile.Name == "Носилки"
            && rescue.Design.Owner(FunctionKind.Payload) == null && roller.Effect.Impact.WorkReachM > 0
            && roller.Assembly.Charges > 0, "Engineering equipment is separate from evacuation.");
        Check.That(observation.Sensors.Select(s => s.Channel).SequenceEqual([SensorChannel.Radar, SensorChannel.Visual])
            && observation.Design.Owner(FunctionKind.Payload) == null && observation.Design.Parts.All(p => p.Profile.Suppression == null),
            "Panel sensors must not imply a simulated microwave effect.");
        Check.That(ground["ripsaw"].Select(p => p.Kit).ToHashSet().SetEquals(
            [KitKind.Cargo, KitKind.Direct, KitKind.Carrier, KitKind.Area]), "Keep the three displays separate from the base deck.");
    }
}
