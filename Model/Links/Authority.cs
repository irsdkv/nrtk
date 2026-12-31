namespace Nrtk;

public sealed record ControlGrant(long Number = 1, bool Active = true, string? Actor = null);

public sealed record Assignments(ControlGrant Drive, ControlGrant Payload, ControlGrant Nodes)
{
    public ControlGrant Camera { get; init; } = new(1, false);
    public ControlGrant Mechanics { get; init; } = new(1, false);
    public static readonly Assignments Initial = new(new(1, false), new(1, false), new(1, false));

    public ControlGrant For(FunctionKind function) => function switch
    {
        FunctionKind.Drive => Drive,
        FunctionKind.Payload => Payload,
        FunctionKind.Controller => Nodes,
        FunctionKind.Camera => Camera,
        FunctionKind.Mechanics => Mechanics,
        _ => throw new ArgumentException("Для этой функции нет команд оператора.")
    };

    internal Assignments With(FunctionKind function, ControlGrant grant) => function switch
    {
        FunctionKind.Drive => this with { Drive = grant },
        FunctionKind.Payload => this with { Payload = grant },
        FunctionKind.Controller => this with { Nodes = grant },
        FunctionKind.Camera => this with { Camera = grant },
        FunctionKind.Mechanics => this with { Mechanics = grant },
        _ => throw new ArgumentException("Для этой функции нет команд оператора.")
    };
}

public sealed partial record Command { public long Assignment { get; init; } = 1; }
public sealed partial record Telemetry
{
    public Assignments? Control { get; init; }

    internal Telemetry ForPeer() => Control == null && LastResult == null && LastResultFunction == null && LastResultOperatorExecution == null && !LastResultExpired && Guidance == null &&
        Mechanisms.IsEmpty && !CarryingFlag
        ? this : this with { Control = null, LastResult = null, LastResultFunction = null, LastResultOperatorExecution = null, LastResultExpired = false, Guidance = null, Mechanisms = [], CarryingFlag = false };
}

internal sealed partial class BattleUnit { public Assignments Control = Assignments.Initial; }
public sealed partial record ActorProfile
{
    public bool CanManageNodes { get; init; }
    public bool ConfirmCommands { get; init; }
}

public sealed partial class Episode
{
    public Assignments AssignmentsFor(string vehicle) => Unit(vehicle).Control;
    public IEnumerable<Permission> Permissions => controls.Permissions;
    public IReadOnlyList<Preparation> Preparations => controls.Preparations;
    internal bool Allowed(PermissionKey key) => controls.Allowed(key) && CommandActorActive(key.Actor) &&
        (!(key.Kind is PermissionKind.AssignTask or PermissionKind.AmendOthers) || CommandActorActive(key.Endpoint));

    public void SetControl(string vehicle, FunctionKind function, bool active)
    {
        EnsureBoundary();
        controls.SetControl(vehicle, function, active);
    }

    public void SetReceiveMail(string actor, bool allowed)
    {
        EnsureBoundary();
        delivery.SetReceiveMail(actor, allowed);
        journal.Add(NowUs, "intervention", actor, allowed ? "Приём сообщений разрешён" : "Приём сообщений запрещён");
    }

    public void SetGrant(BoardGrant grant)
    {
        EnsureBoundary();
        controls.EnsureUnmanaged(grant.Actor, grant.Scope,
            PermissionKind.BoardRead, PermissionKind.BoardPublish, PermissionKind.BoardEdit);
        board.SetGrant(grant);
        journal.Add(NowUs, "intervention", grant.Actor, $"Изменены права на раздел «{grant.Scope}»");
    }

    private Command Issue(ActorProfile actor, ActorView input, Request request, string vehicle)
    {
        // The stamp belongs to the frozen input. Re-reading the current holder at
        // issue time would silently refresh an old decision after a handover.
        var known = input.Controls.FirstOrDefault(f => f.Vehicle == vehicle && f.Function == request.Function);
        return new(delivery.NextId(actor.Actor), actor.Actor, vehicle, request.Function,
            request.Target, NowUs, NowUs + Scenario.CommandLifetimeUs)
        {
            Assignment = known?.Number ?? 0,
            Part = request.Part, Load = request.Load, Sensor = request.Sensor, Mechanical = request.Mechanical,
            Ground = request.Ground, Flight = request.Flight, TargetZ = request.TargetZ, Remote = request.Remote
        };
    }

    private long? SendCommand(BattleUnit u, Command command) => delivery.Send(command.Actor, command.Vehicle,
        new(Command: command), u.Build.Radio.CommandBytes, u.Build.Radio.LifetimeUs,
        Actor(command.Actor).ConfirmCommands, local: Local(command.Actor, command.Vehicle));

    public long? RequestNode(string actor, RemoteCommand order)
    {
        EnsureBoundary();
        var profile = Actor(actor);
        if (!Ready(profile)) return null;
        var view = View(actor);
        if (!view.Controls.Any(f => f.Vehicle == profile.Vehicle && f.Function == FunctionKind.Controller &&
            f.Actor == actor)) return null;
        var command = Issue(profile, view, new(FunctionKind.Controller, default) { Remote = order }, profile.Vehicle);
        var id = SendCommand(Unit(profile.Vehicle), command);
        SettleManualAction(actor, id != null);
        return id == null ? null : Message.Number(id.Value);
    }
}
