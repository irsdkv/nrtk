using System.Collections.Immutable;
using System.Text.Json.Serialization;

namespace Nrtk;

public sealed record PayloadProfile(string Part, EffectProfile Effect, int Charges, long? ShotUj = null)
{
    internal void Validate()
    {
        if (Charges < 0 || ShotUj <= 0)
            throw new ArgumentException("Проверьте число зарядов и расход энергии нагрузки.");
        Effect.Validate();
        if (Effect.Delivery.Mode == DeliveryMode.Drop && Charges == 0)
            throw new ArgumentException("Для сброса нужен хотя бы один переносимый предмет.");
        if (Effect.Delivery.Mode == DeliveryMode.SingleUse && Charges != 1)
            throw new ArgumentException("Для нагрузки на одноразовом носителе нужен один заряд.");
    }
}

public sealed record PayloadStock(string Part, string Load, int Charges);
public sealed record ConditionalUse(DeliveryMode Mode, long DelayUs, long ShotUj, double ReachM);
public sealed record DeviceStatus(string Part, FunctionKind Function, string? Load, int Charges,
    long BusyUntilUs, string? Problem, double WorkReachM = 0, bool Enabled = true,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] ConditionalUse? Use = null);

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
        var options = PayloadOptions();
        var keys = new HashSet<(string Part, string Load)>();
        var assigned = new HashSet<string>();
        long capacity = 0;
        foreach (var entry in options)
        {
            if (entry == null || !providers.Contains(entry.Part))
                throw new ArgumentException("Проверьте устройство применения нагрузки.");
            entry.Validate();
            if (entry.Effect.Delivery.Mode == DeliveryMode.Drop)
            {
                var loads = DropParts(entry).ToArray();
                if (loads.Length != entry.Charges || loads.Any(p => !assigned.Add(p.Id) || !p.Cargo ||
                    p.Profile.Kind != PartKind.Cargo || !Design.OnBoard(p.Id) ||
                    !Design.PortOf(p.Parent!, p.Mount!).Releasable || Design.Parts.Any(c => c.Parent == p.Id)))
                    throw new ArgumentException("Каждому заряду для сброса нужен свой съёмный груз без вложенных частей.");
            }
            capacity += entry.Charges;
            if (!keys.Add((entry.Part, entry.Effect.Load.Name)) || capacity > int.MaxValue)
                throw new ArgumentException("Проверьте уникальность нагрузок устройства и суммарный запас.");
        }
        if (!providers.SetEquals(options.Select(p => p.Part)))
            throw new ArgumentException("Укажите нагрузки для каждого устройства.");
    }
}
