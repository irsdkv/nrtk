namespace Nrtk;

public sealed record BatteryProfile(long CapacityUj, int OutputWatts);

// Fixed ground assembly: one controller, one battery, drive, camera, radio and payload.
// The build selects the operating profiles. This part describes their shared supply.
public sealed record AssemblyProfile(
    BatteryProfile Battery, int TransmitWatts, long SampleUj, long ShotUj, int Charges)
{
    public void Validate()
    {
        if (Battery is null || Battery.CapacityUj <= 0 || Battery.OutputWatts <= 0)
            throw new ArgumentException("Ёмкость и мощность батареи должны быть положительными.");
        if (TransmitWatts <= 0 || TransmitWatts > Battery.OutputWatts)
            throw new ArgumentException("Мощность передатчика должна быть положительной и не превышать мощность батареи.");
        if (SampleUj <= 0 || ShotUj <= 0 || Charges < 0)
            throw new ArgumentException("Расход энергии должен быть положительным, число зарядов — неотрицательным.");
    }
}

public sealed class Equipment
{
    private readonly HashSet<FunctionKind> disabled = [];
    // Watts × microseconds = microjoules. Preserve fractional µJ across segment boundaries.
    private decimal remainingUj;

    public AssemblyProfile Profile { get; }
    public int Charges { get; private set; }
    public long EnergyUj => (long)remainingUj;

    public Equipment(AssemblyProfile profile)
    {
        profile.Validate();
        Profile = profile;
        Charges = profile.Charges;
        remainingUj = profile.Battery.CapacityUj;
    }

    public bool Disable(FunctionKind function) => disabled.Add(function);

    public bool Available(FunctionKind function) => !disabled.Contains(function) && function switch
    {
        FunctionKind.Payload => Charges > 0 && remainingUj >= Profile.ShotUj,
        FunctionKind.Camera => remainingUj >= Profile.SampleUj,
        FunctionKind.Drive or FunctionKind.Controller or FunctionKind.Radio => remainingUj > 0,
        _ => false
    };

    public bool TrySample()
    {
        if (!Available(FunctionKind.Camera))
            return false;
        remainingUj -= Profile.SampleUj;
        return true;
    }

    public bool TryFire()
    {
        if (!Available(FunctionKind.Payload))
            return false;
        remainingUj -= Profile.ShotUj;
        Charges--;
        return true;
    }

    public int RadioWatts(bool transmitting) =>
        transmitting && Available(FunctionKind.Radio) ? Profile.TransmitWatts : 0;

    public double DriveLimitWatts(int radioWatts) =>
        Available(FunctionKind.Drive) ? Profile.Battery.OutputWatts - radioWatts : 0;

    // The last partial microsecond ends at the first representable exhaustion time.
    public long LimitInterval(long intervalUs, double totalWatts)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(intervalUs);
        if (!double.IsFinite(totalWatts) || totalWatts < 0 || totalWatts > Profile.Battery.OutputWatts)
            throw new ArgumentOutOfRangeException(nameof(totalWatts));

        decimal watts = (decimal)totalWatts;
        if (watts == 0 || intervalUs * watts <= remainingUj)
            return intervalUs;
        return (long)decimal.Ceiling(remainingUj / watts);
    }

    public void Consume(long elapsedUs, double totalWatts)
    {
        if (LimitInterval(elapsedUs, totalWatts) < elapsedUs)
            throw new ArgumentOutOfRangeException(nameof(elapsedUs), "Interval crosses battery exhaustion.");
        remainingUj = Math.Max(0, remainingUj - elapsedUs * (decimal)totalWatts);
    }
}
