using System.Collections.Immutable;

namespace Nrtk;

// Rendering information only: no resources, resistance, ranges, service links or world pose.
public sealed record MapPart(string Id, string Name, PartKind Kind,
    double LengthM, double WidthM, double HeightM, string Skin,
    ImmutableArray<FunctionKind> Functions, bool Suppression,
    string? Parent, string? Mount, bool Cargo, bool Installed, bool Towed,
    Transform3 Pose, Transform3? MountAt, bool SideDeck);

public sealed record MapDrawing(string Id, int Version, FieldAppearance? Appearance,
    bool Hover, bool Wing, ImmutableArray<SensorChannel> Channels, bool Light, int Slots,
    ImmutableArray<string> RemoteParts, ImmutableArray<MapPart> Parts);

public sealed partial class Episode
{
    private readonly Dictionary<string, MapDrawing> initialDrawings = [];
    private readonly Dictionary<string, (AssemblyDesign Design, MapDrawing Drawing)> currentDrawings = [];

    // An initial mission silhouette is available only after this source's telemetry arrived.
    // It deliberately does not claim to show later assembly changes or disclose their timing.
    public MapDrawing? KnownMapDrawing(string actor, string vehicle)
    {
        if (PlayerSide != null && Actor(actor).Side != PlayerSide)
            throw new InvalidOperationException("Представление другой стороны недоступно игроку.");
        if (KnowledgeOf(actor).Latest(vehicle).Sample == null) return null;
        if (initialDrawings.TryGetValue(vehicle, out var drawing)) return drawing;
        var build = Unit(vehicle).Build;
        return initialDrawings[vehicle] = DrawModel(build, build.Design);
    }

    public MapDrawing ResearchMapDrawing(string vehicle)
    {
        if (PlayerSide != null)
            throw new InvalidOperationException("Расчётная модель доступна исследователю.");
        var unit = Unit(vehicle);
        if (currentDrawings.TryGetValue(vehicle, out var cached) && ReferenceEquals(cached.Design, unit.Design))
            return cached.Drawing;
        var drawing = DrawModel(unit.Build, unit.Design);
        currentDrawings[vehicle] = (unit.Design, drawing);
        return drawing;
    }

    private static MapDrawing DrawModel(Build build, AssemblyDesign design)
    {
        MapPart PartDrawing(Part part)
        {
            var p = part.Profile;
            var mount = part.Parent is { } parent ? design.PortOf(parent, part.Mount!) : null;
            bool sideDeck = mount != null && design.Get(part.Parent!).Profile.Kind == PartKind.Platform &&
                mount.Id == "deck" && mount.Mode == "deck" && mount.Services.Contains(Service.Mount) &&
                mount.Direction != PortDirection.In && Math.Abs(mount.At.Y) > design.Get(part.Parent!).Profile.WidthM / 2;
            return new(part.Id, p.Name, p.Kind, p.LengthM, p.WidthM, p.HeightM, p.Skin,
                [.. p.Functions], p.Suppression != null, part.Parent, part.Mount, part.Cargo,
                design.Installed(part.Id), design.Towed(part.Id), design.PoseOf(part.Id), mount?.At, sideDeck);
        }
        return new(build.Id, build.Version, build.Appearance, build.Flight?.Hover != null, build.Flight?.Wing != null,
            [.. build.Sensors.Select(s => s.Channel)], build.Effect.Impact.Zone?.Light > 0,
            Math.Clamp(build.Assembly.Charges, 0, 8), [.. build.RemoteNodes?.Parts ?? []],
            [.. design.Parts.Select(PartDrawing)]);
    }
}
