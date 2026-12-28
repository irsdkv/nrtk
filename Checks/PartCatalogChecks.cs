namespace Nrtk;

static class PartCatalogChecks
{
    public static void Run()
    {
        var examples = Scenario.Read<Catalog>(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Scenario", "catalog.json")));
        var basis = examples.Get("Гранит", 1) with { Design = AssemblyDesign.Standard() };
        var profile = PartTemplates.Create(PartKind.Module) with
        {
            Functions = [FunctionKind.Camera, FunctionKind.Payload],
            Resistance = new(12, .2, .7) { PulseArmor = .8 }, Power = new(DemandWatts: 1)
        };
        var source = Add(basis, profile, "unit") with
        {
            Camera = new(117, .72, 1.5, 2),
            Assembly = basis.Assembly with { SampleUj = 700, ShotUj = 321 },
            Sensors = [new(SensorChannel.Visual, Part: "camera"),
                new(SensorChannel.Radio, Band: 4, Part: "unit", RadioFix: RadioFix.Bearing)],
            Payloads = [.. basis.PayloadOptions(), new("unit", basis.Effect, 3)]
        };
        source.Validate();
        var saved = new PartCatalog([]).Publish(source, "unit", "Пост");
        string first = Scenario.Write(saved);
        var changed = source with { Camera = source.Camera with { RangeMeters = 25 } };
        var latest = saved.Publish(changed, "unit", "Пост").Publish(source, "battery", "Пост");
        var library = PartCatalog.Read(Scenario.Write(latest));
        Check.That(library.Parts.Select(p => p.Profile.Version).SequenceEqual([1, 2, 1]) &&
            library.Parts[1].Sensors.Single().RangeM == 25 &&
            library.Parts[2].Profile.Power!.CapacityUj == source.Assembly.Battery.CapacityUj,
            "Personal revisions distinguish part kinds and capture effective battery settings.");

        string prior = Scenario.Write(basis);
        var entry = library.Parts[0].Copy();
        var candidate = entry.Bind(basis, Add(basis, entry.Profile, "extra"), "extra");
        candidate.Validate();
        Check.That(candidate.Sensors[0] == (basis.Sensors[0] with { Part = "camera" }) &&
            candidate.Payloads[0] == basis.PayloadOptions().Single() &&
            candidate.Sensors[1] is { Part: "extra", Channel: SensorChannel.Radio, Band: 4,
                RangeM: 117, ErrorM: 1.5, Quality: .72, RadioFix: RadioFix.Bearing } &&
            candidate.Payloads[1] is { Part: "extra", Charges: 3, ShotUj: 321 } &&
            candidate.Design.Get("extra").Profile.Resistance.PulseArmor == .8 &&
            candidate.Assembly == basis.Assembly && candidate.Camera == basis.Camera,
            "Rebinding pins both old implicit providers, preserving the receiving machine's defaults.");
        var unit = new BattleUnit("A", new("Машина", basis.Id, 1, default), candidate, new Terrain());
        var equipment = unit.Equipment;
        long energy = equipment.EnergyUj;
        Check.That(unit.Devices(unit.Allocate()).All(d => d.Problem == null) &&
            equipment.TrySample("extra") && equipment.TryFire(candidate.Payloads[1]) &&
            equipment.EnergyUj == energy - basis.Assembly.SampleUj - 321 &&
            equipment.Stock(candidate.Payloads[1]) == 2 && equipment.Stock(candidate.Payloads[0]) == basis.Assembly.Charges,
            "Independent channels use machine sampling costs. Only the selected load spends its own stock and shot cost.");

        var empty = basis.StandaloneRelay();
        var firstDevice = entry.Bind(empty, Add(empty, entry.Profile, "one"), "one");
        firstDevice.Validate();
        Check.That(firstDevice.Sensors.Single() is { Part: "one", Channel: SensorChannel.Radio } &&
            firstDevice.Payloads.Single().Part == "one",
            "The first imported sensor must not inherit a dormant placeholder camera channel.");
        Reject(() => PartSnapshot.Capture(source with { Sensors = [new(SensorChannel.Radio)] }, "camera"));
        Reject(() => saved.Publish(basis, "hull", "Корпус"));
        Reject(() => PartCatalog.Read(Scenario.Write(new PartCatalog([entry, entry]))));
        var unresolved = entry with { Sensors = [new(SensorChannel.Radio)] };
        Reject(() => PartCatalog.Read(Scenario.Write(new PartCatalog([unresolved]))));

        var singleUse = basis.Effect with { Delivery = basis.Effect.Delivery with { Mode = DeliveryMode.SingleUse, ReachM = 1 } };
        Reject(() => saved.Publish(basis with { Effect = singleUse }, "payload", "Одноразовый"));
        var one = PartSnapshot.Capture(basis with { Effect = singleUse, Assembly = basis.Assembly with { Charges = 1 } }, "payload");
        Check.That(one.Loads.Single().Effect == singleUse, "An implicit one-use load retains its delivery conditions.");

        profile.Functions[0] = FunctionKind.Radio;
        entry.Profile.Ports[0].Services[0] = Service.Power;
        Check.That(Scenario.Write(saved) == first && Scenario.Write(basis) == prior &&
            library.Parts[0].Profile.Ports[0].Services[0] == Service.Mount,
            "Source edits, temporary previews and discarded changes cannot mutate published parts or the receiving machine.");
    }

    private static Build Add(Build build, PartProfile profile, string id) => build with
    {
        Design = build.Design with
        {
            Parts = [.. build.Design.Parts, new(id, profile, "hull", "deck", default)],
            Connections = [.. build.Design.Connections, new("battery", "out", id, "in", Service.Power),
                new("controller", "bus", id, "bus", Service.Control), new(id, "bus", "controller", "bus", Service.Data)]
        }
    };

    private static void Reject(Action action)
    {
        try { action(); }
        catch (Exception e) when (e is InvalidDataException or ArgumentException) { return; }
        throw new Exception("Invalid part revision accepted.");
    }
}
