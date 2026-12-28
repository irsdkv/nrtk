using System.Text.Json.Serialization;

namespace Nrtk;

public enum FieldDomain { Ground, Air, Device }
public enum FrameKind { Wheels, Tracks, Legs, Copter, Helicopter, Wing, Vtol, Handheld, Tripod, Mast, Array, Trailer }
public enum KitKind { Scout, Cargo, Rescue, Tow, Engineer, Direct, Area, Drop, Carrier, Relay, Detector, Jammer, Combined }
public enum BodyStyle { Standard, Open, Enclosed, Coaxial, FlyingWing, TwinBoom, Panel, Dome }
public enum RadioFix { None, Bearing, Area }

// A player's copy retains its basis, even when renamed. Origin does not assign a side.
public record FieldOrigin(string SourceId, string Original, string Country, string Name, string Role,
    string Basis, int Version, string? Variant)
{
    [JsonIgnore] public FieldDomain Domain => SourceId.StartsWith("air-", StringComparison.Ordinal) ? FieldDomain.Air :
        SourceId.StartsWith("sensor-", StringComparison.Ordinal) ? FieldDomain.Device : FieldDomain.Ground;
    [JsonIgnore] public string BuildId => $"Парк · {Name}";
    [JsonIgnore] public string[] Countries => Country.Split(" / ");
    [JsonIgnore] public string Caption => Variant == null ? $"{Original} · {Name}" : $"{Original} · {Variant} · {Name}";
}

// Game quantities describe the equipped, unloaded platform and its extra carrying capacity.
// A variant has its own Name. Version identifies a revision within one series.
public sealed record FieldPreset(string SourceId, string Original, string Country, string Name, string Role,
    string Basis, FrameKind Frame, KitKind Kit, double LengthM, double WidthM, double MassKg, double CapacityKg,
    double SpeedMps, int Minutes, int RangeM, SensorChannel[] Channels, int Count = 0, int Charges = 0,
    string Skin = "#506963", int Version = 1, string? Variant = null, RadioFix RadioFix = RadioFix.None,
    BodyStyle Style = BodyStyle.Standard, bool SingleUse = false)
    : FieldOrigin(SourceId, Original, Country, Name, Role, Basis, Version, Variant);

public sealed record FieldAppearance(FrameKind Frame, KitKind Kit, int Count, BodyStyle Style = BodyStyle.Standard);

public sealed partial record Build
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public FieldOrigin? Origin { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public FieldAppearance? Appearance { get; init; }
}

public static partial class FieldCatalog
{
    public static IReadOnlyList<FieldPreset> All { get; } = Collect();

    private static IReadOnlyList<FieldPreset> Collect()
    {
        List<FieldPreset> items = [];
        AddGround(items);
        AddAir(items);
        AddDevices(items);
        return items.AsReadOnly();
    }

    static partial void AddGround(List<FieldPreset> items);
    static partial void AddAir(List<FieldPreset> items);
    static partial void AddDevices(List<FieldPreset> items);

    public static FieldPreset? Find(string id, int version) =>
        All.SingleOrDefault(p => p.BuildId == id && p.Version == version);

    // Expand at the workshop boundary. Scenarios and saves need only selected builds.
    public static Catalog Extend(Catalog supplied, Catalog? versions = null) =>
        Extend(supplied, versions, All);

    internal static Catalog Extend(Catalog supplied, Catalog? versions, IReadOnlyList<FieldPreset> presets)
    {
        // Old scenarios pin a published (name, version). Only the arriving field build may
        // move. A draft or a later revision of the same name must not shift this choice.
        var reserved = supplied.Builds.Concat(versions?.Builds ?? []).Select(b => (b.Id, b.Version)).ToHashSet();
        var builds = new List<Build>(supplied.Builds);
        foreach (var preset in presets)
        {
            string id = preset.BuildId;
            for (int i = 2; !reserved.Add((id, preset.Version)); i++)
                id = $"{preset.BuildId} (образец {i})";
            builds.Add(Create(preset) with { Id = id });
        }
        return supplied with { Builds = [.. builds] };
    }
}
