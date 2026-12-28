namespace Nrtk;

// A part carries its own hardware and device settings, without a position, wires or
// a link to a live assembly. Radio, propulsion, navigation and sampling costs stay
// with the receiving machine.
public sealed record PartSnapshot(PartProfile Profile, SensorProfile[] Sensors, PayloadProfile[] Loads)
{
    public static PartSnapshot Capture(Build build, string id)
    {
        var profile = build.Design.Get(id).Profile;
        var part = new PartSnapshot(profile with
        {
            Power = profile.Power ?? PowerProfile.Standard(profile.Kind, build.Assembly)
        }, profile.Functions.Contains(FunctionKind.Camera)
            ? [.. BoundSensors(build).Where(s => s.Part == id).Select(s => CaptureSensor(s, build.Camera))] : [],
            profile.Functions.Contains(FunctionKind.Payload)
            ? [.. BoundLoads(build).Where(p => p.Part == id).Select(p => p with
            {
                Part = "", ShotUj = p.ShotUj ?? build.Assembly.ShotUj
            })] : []);
        part.Validate();
        return part.Copy();
    }

    internal static SensorProfile CaptureSensor(SensorProfile sensor, CameraProfile defaults) => sensor with
    {
        Part = null, RangeM = sensor.RangeM ?? defaults.RangeMeters,
        Quality = sensor.Quality ?? defaults.Quality, ErrorM = sensor.ErrorM ?? defaults.ErrorMeters
    };

    public PartSnapshot Copy() => Scenario.Read<PartSnapshot>(Scenario.Write(this));

    // Bindings must be resolved against the old design, before the new provider
    // makes a formerly implicit, single-device assignment ambiguous.
    public Build Bind(Build original, Build candidate, string id)
    {
        if (Sensors.Length > 0)
            candidate = candidate with { Sensors = [.. BoundSensors(original), .. Sensors.Select(s => s with { Part = id })] };
        if (Loads.Length > 0)
            candidate = candidate with { Payloads = [.. BoundLoads(original), .. Loads.Select(p => p with { Part = id })] };
        return candidate;
    }

    private static IEnumerable<SensorProfile> BoundSensors(Build build)
    {
        var cameras = build.Design.Providers(FunctionKind.Camera).Select(p => p.Id).ToArray();
        if (build.Sensors.Any(s => s == null || (s.Part == null ? cameras.Length > 1 : !cameras.Contains(s.Part))))
            throw new ArgumentException("Уточните привязку каналов к датчикам.");
        // Builds without a camera carry an unused default channel, not a device to import.
        return cameras.Length == 0 ? [] : build.Sensors.Select(s => s with { Part = s.Part ?? cameras[0] });
    }

    private static PayloadProfile[] BoundLoads(Build build)
    {
        var providers = build.Design.Providers(FunctionKind.Payload).Select(p => p.Id).ToArray();
        if (build.Payloads.Length == 0 && providers.Length > 1 ||
            build.Payloads.Any(p => p == null || !providers.Contains(p.Part)))
            throw new ArgumentException("Уточните привязку нагрузок к устройствам.");
        return build.PayloadOptions();
    }

    internal void Validate()
    {
        if (Profile.Kind == PartKind.Platform || Profile.Power == null)
            throw new ArgumentException("Выберите отдельную часть с заданным профилем питания.");
        var part = new Part(Profile.Name, Profile, null, null, default);
        AssemblyDesign.CheckProfile(part);
        Profile.Power.Validate(part);
        Profile.Resistance.Validate();

        if (Profile.Functions.Contains(FunctionKind.Camera) != (Sensors.Length > 0) ||
            Sensors.Any(s => s == null || s.Part != null || !Enum.IsDefined(s.Channel) || s.Band <= 0) ||
            Sensors.DistinctBy(s => s.Channel).Count() != Sensors.Length)
            throw new ArgumentException("Проверьте каналы комплектующего и их диапазоны.");
        foreach (var sensor in Sensors) sensor.Validate(null);

        if (Profile.Functions.Contains(FunctionKind.Payload) != (Loads.Length > 0) ||
            Loads.Any(p => p == null || p.Part != "" || p.ShotUj == null) ||
            Loads.Sum(p => (long)p.Charges) > int.MaxValue ||
            Loads.DistinctBy(p => p.Effect.Load.Name).Count() != Loads.Length)
            throw new ArgumentException("Проверьте нагрузки комплектующего, их запас и расход энергии.");
        foreach (var load in Loads) load.Validate();
    }
}

public sealed record PartCatalog(PartSnapshot[] Parts)
{
    public static PartCatalog Read(string json)
    {
        var catalog = Scenario.Read<PartCatalog>(json);
        if (catalog.Parts.Any(p => p == null) ||
            catalog.Parts.DistinctBy(p => (p.Profile.Kind, p.Profile.Name, p.Profile.Version)).Count() != catalog.Parts.Length)
            throw new InvalidDataException("Проверьте состав и номера версий комплектующих.");
        foreach (var part in catalog.Parts) part.Validate();
        return catalog;
    }

    public PartCatalog Publish(Build source, string id, string name)
    {
        name = name.Trim();
        if (name.Length == 0) throw new ArgumentException("Задайте имя комплектующего.");
        var snapshot = PartSnapshot.Capture(source, id);
        int last = Parts.Select(p => p.Profile).Where(p => p.Kind == snapshot.Profile.Kind && p.Name == name)
            .Select(p => p.Version).DefaultIfEmpty().Max();
        var next = snapshot with { Profile = snapshot.Profile with { Name = name, Version = checked(last + 1) } };
        return new([.. Parts, next]);
    }
}
