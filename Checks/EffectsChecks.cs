namespace Nrtk;

static class EffectsChecks
{
    public static void Run()
    {
        var terrain = new Terrain();
        var random = new CountingRandom();
        var journal = new Journal();
        var profile = new EffectProfile(new("Сброс", 5, 10, 1), new("Условный заряд", 12, 0.5), new(2, 0));
        var design = AssemblyDesign.Standard();
        for (int i = 0; i < design.Parts.Length; i++)
        {
            var part = design.Parts[i];
            var protection = part.Profile.Kind switch
            {
                PartKind.Payload => new ResistanceProfile(5, 0.5, 0) { PulseArmor = 0, FragmentArmor = 1 },
                PartKind.Battery => new ResistanceProfile(8, 1, 0.5),
                _ => part.Profile.Resistance
            };
            design.Parts[i] = part with { Profile = part.Profile with { Resistance = protection } };
        }
        string catalog = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Scenario", "catalog.json"));
        var build = Scenario.Read<Catalog>(catalog).Builds[0] with { Design = design, Effect = profile };
        var source = new Payload(profile, design);
        var equipment = new Equipment(build, new("A", design)) { Operational = source.Operational };
        var receiver = new Payload(profile, design);
        var supply = new Equipment(build, new("B", design)) { Operational = receiver.Operational };
        var origin = new Point(40, 80);
        var command = new Command(1, "a", "A", FunctionKind.Payload, new Point(42, 80), 0, 100);
        var frame = new Transform3(42.25, 80, 0);
        var target = new ImpactTarget("B", design, id => frame.Then(design.PoseOf(id)), receiver);

        var accepted = source.TryApply(command, 0, origin, terrain, equipment, out var first);
        Check.That(accepted.Accepted && first?.DueUs == 5 && receiver.Durability == 5,
            "Admission schedules an effect without immediate damage.");
        frame = frame with { X = 44 };
        first!.Resolve([target], terrain, random, journal);
        Check.That(receiver.Durability == 5 && journal.Entries.Single() is
            { Kind: "effect.miss", TimeUs: 5, CommandId: 1, Audience: null },
            "A stale estimate cannot follow a moving recipient or disclose the outcome to the sender.");

        var busy = source.TryApply(command with { Id = 2 }, 9, origin, terrain, equipment, out var denied);
        Check.That(!busy.Accepted && denied is null && equipment.Charges == build.Assembly.Charges - 1
            && equipment.EnergyUj == build.Assembly.Battery.CapacityUj - build.Assembly.ShotUj,
            "A busy payload cannot spend or schedule a second effect.");

        frame = frame with { X = 42.25 };
        source.TryApply(command with { Id = 3 }, 10, origin, terrain, equipment, out var second);
        second!.Resolve([target], terrain, random, journal);
        Check.That(receiver.Durability == 2 && supply.Available(FunctionKind.Payload)
            && receiver.Capture().Parts[design.Root.Id].Durability == design.Root.Profile.Resistance.Durability,
            "Apply distance loss, conversion and armor once to the exposed part, leaving the hull intact.");

        source.TryApply(command with { Id = 4 }, 20, origin, terrain, equipment, out var third);
        third!.Resolve([target], terrain, random, journal);
        var reply = command with { Id = 5, Actor = "b", Vehicle = "B", Target = origin };
        Check.That(receiver.Durability == 0 && supply.Available(FunctionKind.Drive)
            && !receiver.TryApply(reply, 25, command.Target, terrain, supply, out _).Accepted
            && supply.Charges == build.Assembly.Charges && equipment.Charges == build.Assembly.Charges - 3,
            "Loss of the payload blocks the next use but preserves unused stock and mobility.");

        var miss = profile with { Delivery = profile.Delivery with { HitChance = 0 } };
        new Payload(miss, design).TryApply(command with { Id = 6 }, 30, origin, terrain, equipment, out var fourth);
        fourth!.Resolve([target with { Payload = source }], terrain, random, journal);
        Check.That(source.Durability == 5 && journal.Entries.Last().Kind == "effect.miss"
            && random.Rolls == 4, "Roll once per use, never on refusal, and honor zero hit chance.");

        // A temporary outage of a shared supply crosses a save boundary after permanent module loss.
        var battery = design.Parts.Single(p => p.Profile.Kind == PartKind.Battery);
        var at = target.World(battery.Id);
        var outage = new PendingEffect(command with { Id = 7, Target = new(at.X, at.Y) }, origin, 40,
            profile with { Impact = new(0, 11) });
        Scenario.Read<PendingEffect>(Scenario.Write(outage)).Resolve([target], terrain, random, journal);
        Check.That(journal.Index.Highlights().Where(h => h.Kind == "effect.hit").Select(h => h.CommandId)
            .SequenceEqual([3L, 4L, 7L]), "Keep the payload loss between an earlier hit and a later battery outage.");
        var resumed = new Payload(profile, design);
        resumed.Restore(Scenario.Read<PayloadState>(Scenario.Write(receiver.Capture())), 41);
        supply.Operational = resumed.Operational;
        Check.That(resumed.NextUs == 46 && !supply.Available(FunctionKind.Drive)
            && resumed.Capture().Parts[battery.Id].Durability == battery.Profile.Resistance.Durability,
            "A temporary battery outage stops dependent functions without damaging the source.");
        resumed.Recover(46, "B", journal);
        Check.That(supply.Available(FunctionKind.Drive) && !supply.Available(FunctionKind.Payload)
            && resumed.Durability == 0 && resumed.NextUs == long.MaxValue && journal.For("a").Count == 0,
            "Recovery restores power without repairing permanent damage or disclosing hidden outcomes.");

        // One aim point, one delivery and the same armored receiver. A change
        // of altitude invalidates the point even when the XY estimate still matches.
        var current = new Payload(profile, design);
        var module = design.Owner(FunctionKind.Payload)!;
        var hit = target.World(module.Id);
        var aim = command with { Id = 8, Target = new(hit.X, hit.Y), TargetZ = hit.Z };
        var direct = new PendingEffect(aim, origin, 50, profile with { Load = new("Импульс", 2, 1) }, hit.Z);
        frame = frame with { Z = 10 };
        direct.Resolve([target with { Payload = current }], terrain, random, journal);
        (direct with { Command = aim with { TargetZ = null } })
            .Resolve([target with { Payload = current }], terrain, random, journal);
        Check.That(current.Durability == 5 && journal.Entries.TakeLast(2).All(e => e.Kind == "effect.miss"),
            "Point delivery does not follow a recipient that climbed away from its estimated altitude.");
        var high = target with { Id = "C", Payload = new(profile, design), World = id => target.World(id) with { Z = 10 } };
        frame = frame with { Z = 0 };
        var area = direct with { DueUs = 51, Profile = direct.Profile with { Impact = new(0, 10, .5) } };
        int rolls = random.Rolls;
        area.Resolve([target with { Payload = current }, high], terrain, random, journal);
        Check.That(random.Rolls == rolls + 1 && !current.Operational(module.Id) && current.Durability == 5
            && !current.Operational(design.Root.Id) && high.Payload.Operational(module.Id),
            "One area roll affects intersecting parts, leaving a higher assembly and durability intact.");
        current.Recover(61, "B", journal);
        (direct with { DueUs = 62 }).Resolve([target with { Payload = current }], terrain, random, journal);
        Check.That(current.Operational(module.Id) && current.Durability == 3,
            "Same delivery applies permanent kinetic damage after the temporary effect ends.");
        var contact = module.Profile.Resistance.Contact;
        current.ReceiveContact(module, contact.Damage(contact.Tolerance + 1 / contact.DamagePerSeverity));
        Check.That(current.Durability == 2 && random.Rolls == rolls + 2,
            "Armor and hit chance do not alter contact damage.");

        PartHealth After(MaterialClass material, string method)
        {
            var victim = new Payload(profile, design);
            var shot = direct with { Profile = direct.Profile with
            {
                Delivery = direct.Profile.Delivery with { Method = method },
                Impact = new(2, 10, Material: material)
            } };
            Scenario.Read<PendingEffect>(Scenario.Write(shot)).Resolve(
                [target with { Payload = victim }], terrain, random, new Journal());
            return victim.Capture().Parts[module.Id];
        }
        Check.That(After(MaterialClass.Pulse, "Первый") == new PartHealth(1, 60)
            && After(MaterialClass.Pulse, "Второй") == new PartHealth(1, 60)
            && After(MaterialClass.Fragment, "Первый") == new PartHealth(5, 60)
            && After(MaterialClass.Standard, "Первый") == new PartHealth(3, 60),
            "The material class alone selects protection, independent of delivery name and temporary outage.");

        var fallback = module.Profile.Resistance with { PulseArmor = null };
        Check.That(fallback.ArmorFor(MaterialClass.Pulse) == fallback.Armor
            && Scenario.Read<ResistanceProfile>(Scenario.Write(fallback)) == fallback,
            "An omitted class override uses the declared base protection after save and load.");
        static void Reject(Action validate)
        {
            try { validate(); }
            catch (ArgumentException) { return; }
            throw new InvalidOperationException("An invalid material class or mitigation was accepted.");
        }
        Reject((fallback with { PulseArmor = double.NaN }).Validate);
        Reject((fallback with { FragmentArmor = 1.1 }).Validate);
        Reject((profile.Impact with { Material = (MaterialClass)99 }).Validate);
    }

    private sealed class CountingRandom() : Random(1)
    {
        public int Rolls { get; private set; }
        public override double NextDouble()
        {
            Rolls++;
            return base.NextDouble();
        }
    }
}
