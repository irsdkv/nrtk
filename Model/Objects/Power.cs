namespace Nrtk;

// Efficiency is the fraction reaching the consumer. Divide actual loads by it once
// to avoid rounding a recurring reciprocal. A null port denotes device-wide output.
internal readonly record struct PowerLimit(string Id, string? Port, double Watts, decimal Efficiency);

internal sealed record PowerPath(string Source, decimal Efficiency, List<PowerLimit> Limits)
{
    public static PowerPath? Find(AssemblyDesign design, string id, Dictionary<string, PowerProfile> profiles,
        Func<string, bool> operational, Func<string, bool> running)
    {
        decimal efficiency = 1;
        List<PowerLimit> limits = [];
        while (design.Connections.FirstOrDefault(c => c.Service == Service.Power && c.To == id) is { } link)
        {
            if (!operational(link.From)) return null;
            limits.Add(new(id, link.ToPort, design.PortOf(id, link.ToPort).Watts, efficiency));
            efficiency *= (decimal)link.Efficiency;
            id = link.From;
            var profile = profiles[id];
            limits.Add(new(id, link.FromPort, design.PortOf(id, link.FromPort).Watts, efficiency));
            limits.Add(new(id, null, profile.OutputWatts, efficiency));
            if (design.Get(id).Profile.Kind != PartKind.Converter)
                return running(id) ? new(id, efficiency, limits) : null;
            efficiency *= profile.EfficiencyPercent / 100m;
        }
        return null;
    }

    public double Limit(Dictionary<(string, string?), decimal>? used)
    {
        decimal limit = decimal.MaxValue;
        foreach (var point in Limits)
        {
            decimal already = used?.GetValueOrDefault((point.Id, point.Port)) ?? 0;
            limit = Math.Min(limit, ((decimal)point.Watts - already) * point.Efficiency);
        }
        // Dividing by a scale-28 one removes trailing zeros without rounding.
        // A direct cast of 94.00000000000000000000000000 yields 93.99999999999999 W.
        return (double)(Math.Max(0, limit) / 1.0000000000000000000000000000m);
    }
}

public sealed class PowerPlan
{
    private readonly Dictionary<string, decimal> remaining;
    private readonly Dictionary<string, PowerProfile> profiles;
    private readonly Dictionary<(string, string?), decimal> used = [];
    private readonly Dictionary<string, decimal> fixedWatts = [];
    private readonly HashSet<string> powered = [];
    private readonly List<(string Battery, string Generator, decimal Rate, decimal Efficiency)> charging = [];
    private PowerPath? drive;

    internal PowerPlan(Dictionary<string, decimal> remaining, Dictionary<string, PowerProfile> profiles)
    {
        this.remaining = remaining;
        this.profiles = profiles;
    }

    public double DriveWatts { get; private set; }
    public bool Radio { get; private set; }
    internal bool Charging(string part) => charging.Any(c => c.Battery == part);
    internal string? FedController { get; init; }
    private HashSet<string>? recipients;
    internal bool Feeds(string vehicle) => recipients?.Contains(vehicle) == true;

    public bool HasPower(string partId) => FedController == partId || powered.Contains(partId);
    public bool Supplied(string partId) => profiles[partId].DemandWatts == 0 || HasPower(partId);

    internal void Idle(string id, int watts) => fixedWatts[id] = watts;

    private double Reserve(PowerPath path, double request, double minimum)
    {
        double grant = Math.Min(request, path.Limit(used));
        if (grant < minimum || grant <= 0) return 0;
        foreach (var point in path.Limits)
        {
            var key = (point.Id, point.Port);
            used[key] = used.GetValueOrDefault(key) + (decimal)grant / point.Efficiency;
        }
        return grant;
    }

    internal bool Supply(string id, PowerPath path, double watts)
    {
        if (Reserve(path, watts, watts) == 0) return false;
        powered.Add(id);
        fixedWatts[path.Source] += (decimal)watts / path.Efficiency;
        return true;
    }

    // Export only from a running source, after all local reservations. The
    // recipient's finite input is dedicated to its one fixed controller load.
    internal void Export(string vehicle, string source, Port port, int watts)
    {
        if (!fixedWatts.ContainsKey(source)) return;
        var path = new PowerPath(source, 1, [new(source, port.Id, port.Watts, 1),
            new(source, null, profiles[source].OutputWatts, 1)]);
        if (Reserve(path, watts, watts) == 0) return;
        fixedWatts[source] += watts;
        (recipients ??= []).Add(vehicle);
    }

    internal void Transmit(PowerPath path, double watts)
    {
        Radio = Reserve(path, watts, watts) > 0;
        if (Radio) fixedWatts[path.Source] += (decimal)watts / path.Efficiency;
    }

    internal void Drive(PowerPath path, double max, double idle)
    {
        DriveWatts = Reserve(path, max, idle);
        drive = path;
    }

    internal void Charge(string id, PowerPath path)
    {
        var profile = profiles[id];
        decimal efficiency = profile.EfficiencyPercent / 100m;
        double request = profile.ChargeWatts;
        if (remaining[id] == profile.CapacityUj)
            request = Math.Min(request, (double)(used.GetValueOrDefault((id, null)) / efficiency));
        double grant = Reserve(path, request, 0);
        if (grant > 0) charging.Add((id, path.Source, (decimal)grant * efficiency, path.Efficiency * efficiency));
    }

    // Watts × microseconds = microjoules. Segment only at the first representable boundary.
    internal static long Until(long interval, decimal stock, decimal rate) =>
        rate > 0 && rate * interval > stock ? (long)decimal.Ceiling(stock / rate) : interval;

    public long LimitInterval(long intervalUs, double actualDriveWatts) => Apply(intervalUs, actualDriveWatts, false);
    public void Consume(long elapsedUs, double actualDriveWatts) => Apply(elapsedUs, actualDriveWatts, true);

    private long Apply(long us, double actualDriveWatts, bool commit)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(us);
        if (!double.IsFinite(actualDriveWatts) || actualDriveWatts < 0 || actualDriveWatts > DriveWatts)
            throw new ArgumentOutOfRangeException(nameof(actualDriveWatts));
        var rates = new Dictionary<string, decimal>(fixedWatts);
        if (drive != null) rates[drive.Source] += (decimal)actualDriveWatts / drive.Efficiency;
        // Sum shared work before multiplying by time, exactly as for the cutoff.
        var debit = commit ? rates.ToDictionary(p => p.Key, p => p.Value * us) : null;
        long limit = us;
        foreach (var (battery, generator, rate, efficiency) in charging)
        {
            decimal room = profiles[battery].CapacityUj - remaining[battery];
            decimal load = rates.GetValueOrDefault(battery);
            decimal charge = room == 0 ? Math.Min(load, rate) : rate;
            limit = Until(limit, room, charge - load);
            rates[battery] = load - charge;
            rates[generator] += charge / efficiency;
        }
        foreach (var (id, rate) in rates)
            limit = Until(limit, remaining[id], rate);
        if (debit == null) return limit;
        if (limit < us) throw new ArgumentOutOfRangeException(nameof(us), "Interval crosses a supply boundary.");

        // Settle actual transfers, including a fractional last µs. A charger may use
        // only fuel left after working loads and cannot overfill the destination.
        foreach (var (battery, generator, rate, efficiency) in charging)
        {
            decimal load = debit.GetValueOrDefault(battery);
            decimal room = profiles[battery].CapacityUj - remaining[battery] + load;
            decimal fuel = Math.Max(0, remaining[generator] - debit[generator]);
            decimal spent = Math.Min(fuel, Math.Min(room, rate * us) / efficiency);
            debit[generator] += spent;
            debit[battery] = load - spent * efficiency;
        }
        foreach (var (id, amount) in debit)
            remaining[id] = Math.Clamp(remaining[id] - amount, 0, profiles[id].InitialUj);
        return us;
    }
}
