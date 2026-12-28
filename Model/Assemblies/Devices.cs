using System.Collections.Immutable;

namespace Nrtk;

public sealed record PayloadProfile(string Part, EffectProfile Effect, int Charges, long? ShotUj = null);
public sealed record PayloadStock(string Part, string Load, int Charges);
public sealed record DeviceStatus(string Part, FunctionKind Function, string? Load, int Charges,
    long BusyUntilUs, string? Problem, double WorkReachM = 0, bool Enabled = true);

public sealed record SensorCommand(string Part, bool Enabled);

public sealed partial record Telemetry
{
    public ImmutableArray<DeviceStatus> Devices { get; init; } = [];
}

public sealed partial record Request
{
    public string? Part { get; init; }
    public string? Load { get; init; }
    public SensorCommand? Sensor { get; init; }
}

public sealed partial record Command
{
    public string? Part { get; init; }
    public string? Load { get; init; }
    public SensorCommand? Sensor { get; init; }
}

public sealed partial record Placement
{
    public PayloadStock[] PayloadCharges { get; init; } = [];
}

public sealed partial record Build
{
    public PayloadProfile[] Payloads { get; init; } = [];

    // The implicit suite and load belong to the sole physical provider in older catalogs.
    public string? SensorPart(SensorProfile sensor) =>
        sensor.Part ?? Design.Owner(FunctionKind.Camera)?.Id;

    public PayloadProfile[] PayloadOptions() => Payloads.Length > 0 ? Payloads :
        Design.Owner(FunctionKind.Payload) is { } part ? [new(part.Id, Effect, Assembly.Charges)] : [];

    internal void ValidatePayloads()
    {
        var providers = Design.Providers(FunctionKind.Payload).Select(p => p.Id).ToHashSet();
        if (Payloads.Length == 0 && providers.Count <= 1) return;
        var keys = new HashSet<(string Part, string Load)>();
        long capacity = 0;
        foreach (var entry in Payloads)
        {
            if (entry == null || !providers.Contains(entry.Part) || entry.Charges < 0 || entry.ShotUj <= 0)
                throw new ArgumentException("Проверьте устройство, число зарядов и расход энергии нагрузки.");
            entry.Effect.Validate();
            capacity += entry.Charges;
            if (!keys.Add((entry.Part, entry.Effect.Load.Name)) || capacity > int.MaxValue)
                throw new ArgumentException("Проверьте уникальность нагрузок устройства и суммарный запас.");
        }
        if (!providers.SetEquals(Payloads.Select(p => p.Part)))
            throw new ArgumentException("Укажите нагрузки для каждого устройства.");
    }
}
