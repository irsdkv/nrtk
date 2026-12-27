namespace Nrtk;

// A controller checks the assignment in force on arrival. An operator can
// cite only the initially supplied version or one received in telemetry.
public sealed record ControlGrant(long Number = 1, bool Active = true);

public sealed record Assignments(ControlGrant Drive, ControlGrant Payload, ControlGrant Nodes)
{
    public static readonly Assignments Initial = new(new(), new(), new());

    public ControlGrant For(FunctionKind function) => function switch
    {
        FunctionKind.Drive => Drive,
        FunctionKind.Payload => Payload,
        FunctionKind.Controller => Nodes,
        _ => throw new ArgumentException("Для этой функции нет команд оператора.")
    };
}

public sealed partial record Command { public long Assignment { get; init; } = 1; }
public sealed partial record Telemetry
{
    public Assignments? Control { get; init; }

    internal Telemetry ForPeer() => Control == null && LastResult == null
        ? this : this with { Control = null, LastResult = null };
}

internal sealed partial class BattleUnit { public Assignments Control = Assignments.Initial; }
public sealed partial record ActorProfile
{
    public bool CanManageNodes { get; init; }
    public bool ConfirmCommands { get; init; }
}

public sealed partial class Episode
{
    public void SetControl(string vehicle, FunctionKind function, bool active)
    {
        var u = InterventionTarget(vehicle);
        var current = u.Control.For(function);
        if (current.Active == active) return;
        var next = new ControlGrant(checked(current.Number + 1), active);
        u.Control = function switch
        {
            FunctionKind.Drive => u.Control with { Drive = next },
            FunctionKind.Payload => u.Control with { Payload = next },
            _ => u.Control with { Nodes = next }
        };
        journal.Add(NowUs, "intervention", vehicle,
            $"Назначение №{next.Number} · управление {(active ? "разрешено" : "приостановлено")}");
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
        board.SetGrant(grant);
        journal.Add(NowUs, "intervention", grant.Actor, $"Изменены права на раздел «{grant.Scope}»");
    }

    private Command Issue(ActorProfile actor, ActorView input, Request request)
    {
        var grants = input.Self?.Control ?? Assignments.Initial;
        return new(delivery.NextId(actor.Actor), actor.Actor, actor.Vehicle, request.Function,
            request.Target, NowUs, NowUs + Scenario.CommandLifetimeUs)
        {
            Assignment = grants.For(request.Function).Number,
            Flight = request.Flight, TargetZ = request.TargetZ, Remote = request.Remote
        };
    }

    private long? SendCommand(BattleUnit u, Command command) => delivery.Send(command.Actor, command.Vehicle,
        new(Command: command), u.Build.Radio.CommandBytes, u.Build.Radio.LifetimeUs,
        Actor(command.Actor).ConfirmCommands, local: Local(command.Actor, command.Vehicle));

    public long? RequestNode(string actor, RemoteCommand order)
    {
        EnsureBoundary();
        var profile = Actor(actor);
        if (!profile.CanManageNodes || profile.Vehicle.Length == 0) return null;
        var u = Unit(profile.Vehicle);
        var command = Issue(profile, View(actor), new(FunctionKind.Controller, default) { Remote = order });
        var id = SendCommand(u, command);
        AdvanceLinks(startQueued: true);
        return id == null ? null : Message.Number(id.Value);
    }
}
