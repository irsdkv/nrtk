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

// Only the shipped template follows a moved example. Player plans already pin the right keys.
public sealed record ExampleRename(Build Original, Build Replacement)
{
    public Scenario Apply(Scenario preset)
    {
        var spares = Original.Design.Parts.ToDictionary(
            part => WorkOrder.Model(Original, part.Id), part => WorkOrder.Model(Replacement, part.Id));
        return preset with
        {
            Vehicles = [.. preset.Vehicles.Select(v => v.BuildId == Original.Id && v.Version == Original.Version
                ? v with { BuildId = Replacement.Id } : v)],
            Stock = [.. preset.Stock.Select(i => i.Spare is { } spare && spares.TryGetValue(spare.Model, out var key)
                ? i with { Spare = spare with { Model = key } } : i)]
        };
    }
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

    private static string Reserve(HashSet<(string, int)> reserved, string name, int version)
    {
        string id = name;
        for (int i = 2; !reserved.Add((id, version)); i++) id = $"{name} (образец {i})";
        return id;
    }

    // This example arrived after players could already publish the same name and version.
    // Reserve it before legacy series migration and before expanding the field collection.
    public static (Catalog Examples, ExampleRename? Rename) ProjectCampaign(Catalog supplied, Catalog versions)
    {
        var original = supplied.Builds.SingleOrDefault(b => b is { Id: "Гранит Смена", Version: 1 });
        if (original == null || !versions.Builds.Any(b => b.Id == original.Id && b.Version == original.Version))
            return (supplied, null);
        var reserved = supplied.Builds.Concat(versions.Builds).Select(b => (b.Id, b.Version)).ToHashSet();
        var replacement = original with { Id = Reserve(reserved, original.Id, original.Version) };
        return (supplied with { Builds = [.. supplied.Builds.Select(b => b == original ? replacement : b)] },
            new(original, replacement));
    }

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
            string id = Reserve(reserved, preset.BuildId, preset.Version);
            builds.Add(Create(preset) with { Id = id });
        }
        return supplied with { Builds = [.. builds] };
    }
}
