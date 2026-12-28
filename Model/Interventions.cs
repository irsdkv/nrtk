namespace Nrtk;

// A configured input may receive no power, even when local power keeps the controller online.
public sealed record ControllerFeed(string Carrier, int Watts);

public sealed record MachineInfo(Build Build, AssemblyDesign Design, bool ExternalPower,
    IReadOnlyList<SourceState> Sources, MechanicalState Mechanics, PayloadState Damage,
    IReadOnlyDictionary<FunctionKind, string?> Unavailable, bool MechanicalWaiting)
{
    public double MountedKg { get; init; }
    public double OnBoardKg => Design.MassKg(Design.Root.Id) + MountedKg;
    public ControllerFeed? Feed { get; init; }
    public string[] ArmedDrops { get; init; } = [];
    public System.Collections.Immutable.ImmutableArray<DeviceStatus> Devices { get; init; } = [];
}

public sealed partial class Episode
{
    // Researcher inspection is detached from the mutable installation. Actors
    // receive only the measurements that have reached their own Knowledge.
    public MachineInfo Inspect(string vehicle)
    {
        var unit = units.Single(u => u.Vehicle == vehicle);
        var power = unit.Allocate();
        var reasons = Enum.GetValues<FunctionKind>().Where(f => f != FunctionKind.Mechanics)
            .ToDictionary(f => f, f => unit.Unavailable(f, power));
        return new(Scenario.Read<Build>(Scenario.Write(unit.Build)),
            Scenario.Read<AssemblyDesign>(Scenario.Write(unit.Design)) with { StockKg = unit.Design.StockKg },
            unit.Equipment.ExternalPower, unit.Equipment.Sources, unit.Mechanics.Capture(),
            unit.Payload.Capture(), reasons, unit.Mechanics.RequiresStop &&
                !unit.Mechanics.Requests.Keys.Any(power.HasPower)) {
                MountedKg = unit.MountedKg,
                Feed = unit.Launch.Mount is { Feed: not null } mount ? new(mount.Carrier,
                    power.FedController is { } id ? unit.Design.Get(id).Profile.Power!.DemandWatts : 0) : null,
                Devices = [.. unit.Devices(power)],
                ArmedDrops = [.. unit.Equipment.Options.SelectMany(unit.ArmedDrops).Select(p => p.Id)]
            };
    }

    private void EnsureBoundary()
    {
        if (!CanSave || Finished)
            throw new InvalidOperationException("Вмешательство возможно только между циклами незавершённого боя.");
    }

    private BattleUnit InterventionTarget(string vehicle)
    {
        EnsureBoundary();
        return units.Single(u => u.Vehicle == vehicle);
    }

    public void SetExternalPower(string vehicle, bool enabled)
    {
        var unit = InterventionTarget(vehicle);
        unit.Equipment.SetExternalPower(enabled);
        journal.Add(NowUs, "intervention", vehicle, enabled
            ? "Исследователь включил внешнее питание" : "Исследователь отключил внешнее питание");
        AdvanceLinks(startQueued: true);
    }

    public void CutLine(string vehicle, string line)
    {
        var unit = InterventionTarget(vehicle);
        if (string.IsNullOrWhiteSpace(line) || unit.Design.Connections.FirstOrDefault(c => c.Line == line) is not { } connection)
            throw new ArgumentException("На машине нет такого провода.");
        unit.Assembly.Design = unit.Design.Cut(connection);
        journal.Add(NowUs, "intervention", vehicle, $"Исследователь разорвал провод «{line}»");
        AdvanceLinks(startQueued: true);
    }

    private string? AdmitMechanical(BattleUnit unit, MechanicalCommand command)
    {
        if (unit.Build.RemoteNodes?.Parts.Contains(command.PartId) == true)
            return "Размещением выносного узла управляет контроллер.";
        if (command.Action is MechanicalAction.Release or MechanicalAction.Place &&
            unit.ReleaseProblem(command.PartId) is { } problem) return problem;
        if (command.Action is MechanicalAction.Release or MechanicalAction.Place &&
            unit.Drop?.DropPart != command.PartId && unit.CarriesDrop(command.PartId))
            return "Этим грузом управляет устройство сброса.";
        bool hover = command.Action == MechanicalAction.Release &&
            unit.Design.Parts.Any(p => p.Id == command.PartId && p.Cargo) &&
            unit.Flight is { Airborne: true, Mode: AirMode.Hover, Passive: false, Progress: null, Order.Climb: 0 } flight &&
            unit.Velocity == default && flight.Target.DistanceTo(unit.Pose.Position) < 1e-8 &&
            Flight.CanRecover(unit, AirMode.Hover, unit.Allocate());
        bool landed = unit.Flight is not ({ Airborne: true } or { Rolling: true }) && Contacts.OnGround(unit, Terrain);
        return unit.Mechanics.Request(command, unit.Pose, unit.Target == null &&
            !unit.Launch.Occupied && !unit.Contact.Falling && (landed || hover), OtherBodies(unit));
    }

    public string? RequestMechanical(string vehicle, MechanicalCommand command)
    {
        var unit = InterventionTarget(vehicle);
        string? problem = AdmitMechanical(unit, command);
        string action = command.Action switch
        {
            MechanicalAction.Move => FormattableString.Invariant($"переместить до {command.Target}"),
            MechanicalAction.Place => "установить",
            MechanicalAction.Release => "освободить",
            MechanicalAction.Cancel => "отменить операцию",
            _ => "неизвестная операция"
        };
        journal.Add(NowUs, "intervention", vehicle,
            $"Исследователь · {command.PartId} · {action} · {problem ?? "принято"}");
        if (problem == null)
        {
            AdvanceLinks(startQueued: true);
        }
        return problem;
    }
}
