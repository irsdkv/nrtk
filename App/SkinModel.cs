namespace Nrtk;

// Geometry reads these visual selectors from either an editor build or an
// authorized map drawing. A map drawing is never made into a simulation build.
internal readonly struct SkinModel
{
    private readonly Build? build;
    private readonly MapDrawing? drawing;
    public SkinModel(Build build) => (this.build, drawing) = (build, null);
    public SkinModel(MapDrawing drawing) => (build, this.drawing) = (null, drawing);

    public string Id => build?.Id ?? drawing!.Id;
    public int Version => build?.Version ?? drawing!.Version;
    public FieldAppearance? Appearance => build?.Appearance ?? drawing?.Appearance;
    public bool Flying => build != null ? build.Flight != null : drawing!.Hover || drawing.Wing;
    public bool Hover => build != null ? build.Flight?.Hover != null : drawing!.Hover;
    public bool Wing => build != null ? build.Flight?.Wing != null : drawing!.Wing;
    public bool Light => build != null ? build.Effect.Impact.Zone?.Light > 0 : drawing!.Light;
    public int Slots => build != null ? Math.Clamp(build.Assembly.Charges, 0, 8) : drawing!.Slots;
    public bool Remote(string id) => build != null ? build.RemoteNodes?.Parts.Contains(id) == true : drawing!.RemoteParts.Contains(id);
    public bool Channel(SensorChannel channel) => build != null
        ? build.Sensors.Any(s => s.Channel == channel) : drawing!.Channels.Contains(channel);
    public bool OnlyChannel(SensorChannel channel) => build != null
        ? build.Sensors is [{ } sensor] && sensor.Channel == channel
        : drawing!.Channels is [{ } knownChannel] && knownChannel == channel;

    public IEnumerable<SkinPart> Parts => build != null
        ? build.Design.Parts.Select(p => new SkinPart(p)) : drawing!.Parts.Select(p => new SkinPart(p));
    public SkinPart Root => build != null ? new(build.Design.Root) : new(drawing!.Parts.First(p => p.Kind == PartKind.Platform));
    public SkinPart Get(string id) => build != null ? new(build.Design.Get(id)) : new(drawing!.Parts.First(p => p.Id == id));
    public SkinPart? Owner(FunctionKind function)
    {
        foreach (var part in Parts) if (part.Functions.Contains(function)) return part;
        return null;
    }
    public Transform3 Pose(string id) => build != null ? build.Design.PoseOf(id) : drawing!.Parts.First(p => p.Id == id).Pose;
    public bool Installed(string id) => build != null ? build.Design.Installed(id) : drawing!.Parts.First(p => p.Id == id).Installed;
    public bool Body(string id)
    {
        if (build != null) return build.Design.OnBoard(id) || build.Design.Towed(id);
        var part = drawing!.Parts.First(p => p.Id == id);
        if (part.Towed) return true;
        while (part.Parent is { } parent) part = drawing.Parts.First(p => p.Id == parent);
        return part.Kind == PartKind.Platform;
    }
    public Transform3 MountAt(SkinPart part) => build != null
        ? build.Design.PortOf(part.Parent!, part.Mount!).At : drawing!.Parts.First(p => p.Id == part.Id).MountAt!.Value;
    public bool SideDeck(SkinPart part) => build != null
        ? PartSkin.SideDeck(build.Design.Get(part.Parent!), build.Design.PortOf(part.Parent!, part.Mount!))
        : drawing!.Parts.First(p => p.Id == part.Id).SideDeck;
}

internal readonly struct SkinPart
{
    private readonly Part? part;
    private readonly MapPart? drawing;
    public SkinPart(Part part) => (this.part, drawing) = (part, null);
    public SkinPart(MapPart drawing) => (part, this.drawing) = (null, drawing);
    public string Id => part?.Id ?? drawing!.Id;
    public PartKind Kind => part?.Profile.Kind ?? drawing!.Kind;
    public double LengthM => part?.Profile.LengthM ?? drawing!.LengthM;
    public double WidthM => part?.Profile.WidthM ?? drawing!.WidthM;
    public double HeightM => part?.Profile.HeightM ?? drawing!.HeightM;
    public string Skin => part?.Profile.Skin ?? drawing!.Skin;
    public IReadOnlyList<FunctionKind> Functions => part != null ? part.Profile.Functions : drawing!.Functions;
    public bool Suppression => part != null ? part.Profile.Suppression != null : drawing!.Suppression;
    public string? Parent => part != null ? part.Parent : drawing!.Parent;
    public string? Mount => part != null ? part.Mount : drawing!.Mount;
    public bool Cargo => part != null ? part.Cargo : drawing!.Cargo;
}
