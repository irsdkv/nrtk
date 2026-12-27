namespace Nrtk;

static class ObjectsChecks
{
    public static void Run()
    {
        var profile = new AssemblyProfile(new BatteryProfile(18_000_000_000, 300), 20, 50, 100, 1);
        var first = new Equipment(profile);
        var second = new Equipment(profile);

        Check.That(first.TrySample() && first.TryFire() && !first.TryFire()
            && first.EnergyUj == profile.Battery.CapacityUj - 150 && first.Charges == 0,
            "An empty payload cannot spend energy twice.");
        first.Disable(FunctionKind.Camera);
        Check.That(!first.TrySample() && first.Available(FunctionKind.Drive)
            && second.Available(FunctionKind.Camera) && second.Charges == 1,
            "Damage and stocks must belong to one instance.");

        int radio = second.RadioWatts(true);
        double draw = 212.8 + radio;
        const long cutoffUs = 77_319_588;
        Check.That(second.DriveLimitWatts(radio) == 280
            && second.LimitInterval(90_000_000, draw) == cutoffUs,
            "Drive and radio must share the same 5 Wh source.");
        // A whole-µJ debit per segment would shift the cutoff by at least a microsecond.
        for (int i = 0; i < 1_000; i++)
            second.Consume(77_319, draw);
        second.Consume(cutoffUs - 77_319_000 - 1, draw);
        Check.That(second.RadioWatts(true) == 20 && second.LimitInterval(100_000, draw) == 1,
            "Splitting a segment must preserve the last powered microsecond.");
        second.Consume(1, draw);
        Check.That(second.EnergyUj == 0 && second.RadioWatts(true) == 0
            && second.DriveLimitWatts(0) == 0 && !second.TryFire() && second.Charges == 1,
            "Exhaustion must stop all loads without consuming unused charges.");
    }
}
