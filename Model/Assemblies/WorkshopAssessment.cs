namespace Nrtk;

// Local equipment facts. Workshop inspection uses the build's standard stock;
// placement inspection can reuse its unit with authored startup conditions.
// A valid draft may be incomplete. In that case show the validation reason, not a
// simulated readiness result for a different or partially repaired configuration.
public sealed record WorkshopAssessment(AssemblyDesign Design, DeviceStatus[] Functions,
    IReadOnlyList<SourceState> Sources, IReadOnlySet<string> Supplied, string? Problem)
{
    public double MassKg => Design.MassKg(Design.Root.Id);
    public double FreeKg => Design.CapacityKg - Design.LoadKg;

    public IEnumerable<Connection> LostFrom(AssemblyDesign original)
    {
        static (string, string, string, string, Service) Key(Connection c) =>
            (c.From, c.FromPort, c.To, c.ToPort, c.Service);
        return original.Connections.ExceptBy(Design.Connections.Select(Key), Key);
    }

    public static WorkshopAssessment Inspect(Build build)
    {
        try { build.Validate(); }
        catch (Exception error) when (error is ArgumentException or InvalidDataException)
        {
            return new(build.Design, [], [], new HashSet<string>(), error.Message);
        }

        var unit = new BattleUnit("", new("Сборка", build.Id, build.Version, default), build, new Terrain());
        var power = unit.Allocate();
        return Inspect(unit, power);
    }

    internal static WorkshopAssessment Inspect(BattleUnit unit, PowerPlan power)
    {
        var functions = unit.Devices(power).ToList();
        foreach (var part in unit.Design.Parts)
            foreach (var function in part.Profile.Functions)
                if (function is not (FunctionKind.Camera or FunctionKind.Payload))
                    functions.Add(new(part.Id, function, null, 0, 0, unit.Unavailable(function, power)));

        var supplied = unit.Design.Parts.Where(p => unit.Equipment.HasSupply(p.Id, power))
            .Select(p => p.Id).ToHashSet();
        return new(unit.Design, [.. functions], unit.Equipment.Sources, supplied, null);
    }

    // A shortcut proposes a single directed link. Keep the exact ports on the candidate
    // so the player can inspect them before applying, or choose others in the editor.
    public static Build ProposeLink(Build build, string source, string target, Service service)
    {
        var design = build.Design;
        var pairs = from output in design.Get(source).Profile.Ports
                    where output.Direction != PortDirection.In && output.Services.Contains(service)
                    from input in design.Get(target).Profile.Ports
                    where input.Direction != PortDirection.Out && input.Services.Contains(service)
                        && input.Mode == output.Mode
                    select new Connection(source, output.Id, target, input.Id, service);
        string? problem = null;
        foreach (var link in pairs)
        {
            var next = build with { Design = design with { Connections = [.. design.Connections, link] } };
            try
            {
                next.Design.Validate(false);
                if (service == Service.Power) Equipment.Validate(next);
                return next;
            }
            catch (ArgumentException error) { problem ??= error.Message; }
        }
        throw new ArgumentException(problem ?? $"Выходы «{source}» несовместимы со входами «{target}».");
    }
}
