namespace Nrtk;

// Fictional channels. The module operates continuously while installed and powered.
public sealed record SuppressionProfile(int Band, double RadiusM, double Strength,
    bool Link = true, bool Navigation = false, bool Scanner = false)
{
    internal void Validate(PartProfile profile)
    {
        if (profile.Kind != PartKind.Module || profile.Power is not { DemandWatts: > 0 } ||
            Band <= 0 || !double.IsFinite(RadiusM) || RadiusM <= 0 || Strength is not (> 0 and <= 1) ||
            !Link && !Navigation && !Scanner)
            throw new ArgumentException("Подавителю нужен модуль с расходом энергии, положительные диапазон и радиус, сила от 0 (исключая) до 1 и хотя бы одна функция.");
    }
}

public sealed partial record PartProfile
{
    public SuppressionProfile? Suppression { get; init; }
}

public sealed partial record Build
{
    public Build StandaloneSuppressor(SuppressionProfile? suppression = null)
    {
        var design = StationDesign(camera: false);
        var module = PartTemplates.Create(PartKind.Module) with
        {
            Name = "Подавитель", Power = new(DemandWatts: 8), Suppression = suppression ?? new(1, 45, .6)
        };
        return this with
        {
            Id = module.Name, Version = 1, Flight = null, Launch = null, RemoteNodes = null,
            Assembly = Assembly with { Charges = 0 }, Payloads = [], Sensors = [new(SensorChannel.Visual)],
            Design = design with
            {
                Parts = [.. design.Parts, new("suppressor", module, "hull", "deck", default)],
                Connections = [.. design.Connections, new("battery", "out", "suppressor", "in", Service.Power)]
            }
        };
    }
}

public sealed partial class Episode
{
    // Part identities and profiles are fixed. Position, damage and power come from the live assembly.
    private (BattleUnit Unit, Part Part)[]? suppressors;

    // A zero factor prevents reception. Transport applies any fractional loss
    // in its own single outcome for this recipient, independently of observation.
    private double RadioFactor(RadioEndpoint from, RadioEndpoint to, bool completing = false)
    {
        if (from.Signature.Band != to.Signature.Band ||
            from.Signature.RangeM is double range && Distance(from.Position, to.Position) > range)
            return 0;
        return Reception(to.Position, to.Signature.Band, to.Signature.Resistance, s => s.Link, completing);
    }

    private double Reception(Transform3 at, int band, double resistance, Func<SuppressionProfile, bool> affects,
        bool completing = false)
    {
        suppressors ??= [.. from u in roster from part in u.Build.Design.Parts
                            where part.Profile.Suppression != null select (u, part)];
        double strongest = 0;
        foreach (var (u, part) in suppressors)
        {
            var profile = part.Profile.Suppression!;
            if (!u.Ready || profile.Band != band || profile.Strength <= strongest || !affects(profile) ||
                !u.Design.Installed(part.Id) || !u.Payload.Operational(u.Design.Root.Id)) continue;
            if (Distance(at, u.World(part.Id)) > profile.RadiusM) continue;
            // The last paid interval still counts when it exhausts the source.
            var power = completing ? u.Power : u.Allocate();
            if (power.HasPower(part.Id)) strongest = profile.Strength;
        }
        return 1 - Math.Max(0, strongest - resistance);
    }

    private static double Distance(Transform3 a, Transform3 b) =>
        double.Hypot(double.Hypot(a.X - b.X, a.Y - b.Y), a.Z - b.Z);
}
