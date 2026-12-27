namespace Nrtk;

static class EffectsChecks
{
    public static void Run()
    {
        var terrain = new Terrain();
        var random = new CountingRandom();
        var journal = new Journal();
        var supply = new AssemblyProfile(new BatteryProfile(1000, 10), 1, 1, 50, 3);
        var profile = new EffectProfile(5, 10, 1, 12, 0.5, 2, 5, 0.5);
        var source = new Payload(profile);
        var equipment = new Equipment(supply);
        var origin = new Point(40, 80);
        var command = new Command(1, "a", "A", FunctionKind.Payload, new Point(42, 80), 0, 100);
        var target = new ImpactTarget("B", new Point(42.25, 80), 0.5, new Payload(profile), new Equipment(supply));

        var accepted = source.TryApply(command, 0, origin, terrain, equipment, out var first);
        Check.That(accepted.Accepted && first?.DueUs == 5 && target.Payload.Durability == 5,
            "Admission schedules an effect without immediate damage.");
        first!.Resolve([target with { Position = new Point(43, 80) }], terrain, random, journal);
        Check.That(target.Payload.Durability == 5 && journal.Entries.Single() is
            { Kind: "effect.miss", TimeUs: 5, CommandId: 1, Audience: null },
            "A stale estimate cannot follow a moving recipient or disclose the outcome to the sender.");

        var busy = source.TryApply(command with { Id = 2 }, 9, origin, terrain, equipment, out var denied);
        Check.That(!busy.Accepted && denied is null && equipment.Charges == 2 && equipment.EnergyUj == 950,
            "A busy payload cannot spend or schedule a second effect.");

        source.TryApply(command with { Id = 3 }, 10, origin, terrain, equipment, out var second);
        second!.Resolve([target], terrain, random, journal);
        Check.That(target.Payload.Durability == 2 && target.Equipment.Available(FunctionKind.Payload),
            "Apply transmission over two metres, convert and absorb half the damage exactly once.");

        source.TryApply(command with { Id = 4 }, 20, origin, terrain, equipment, out var third);
        third!.Resolve([target], terrain, random, journal);
        var reply = command with { Id = 5, Actor = "b", Vehicle = "B", Target = origin };
        Check.That(target.Payload.Durability == 0 && target.Equipment.Available(FunctionKind.Drive)
            && !target.Payload.TryApply(reply, 25, target.Position, terrain, target.Equipment, out _).Accepted
            && target.Equipment.Charges == 3 && equipment.Charges == 0,
            "Loss of the payload blocks the next use but preserves its unused stock and mobility.");

        var noHit = new Payload(profile with { HitChance = 0 });
        noHit.TryApply(command with { Id = 6 }, 30, origin, terrain, new Equipment(supply), out var fourth);
        var intact = target with { Payload = new Payload(profile), Equipment = new Equipment(supply) };
        fourth!.Resolve([intact], terrain, random, journal);
        Check.That(intact.Payload.Durability == 5 && journal.Entries.Last().Kind == "effect.miss"
            && random.Rolls == 4, "Roll once per use, never on refusal, and honor zero hit chance.");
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
