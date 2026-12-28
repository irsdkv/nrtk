using System.Collections.Immutable;

namespace Nrtk;

internal sealed partial class Controls
{
    internal sealed record Knowledge(string Actor, ImmutableArray<FunctionAssignment> Controls,
        ImmutableArray<Permission> Permissions, ImmutableArray<PermissionKey> Administered);

    private readonly Dictionary<string, Knowledge> known = [];
    private static readonly ControlGrant Hidden = new(0, false);

    private Knowledge InitialKnowledge(string actor) => new(actor,
        [.. initial.Where(f => CanSee(actor, f.Vehicle, f.Function)).Select(f => Assignment(f.Vehicle, f.Function))],
        [.. rights.Values.Where(p => CanSee(actor, p.Key))],
        [.. scenario.PermissionAdmins.Where(a => a.Actor == actor).Select(a => a.Key)]);

    private bool CanSee(string actor, string vehicle, FunctionKind kind) =>
        Allowed(new(actor, PermissionKind.Candidate, vehicle, kind)) ||
        Allowed(new(actor, PermissionKind.ManageFunction, vehicle, kind));

    private bool CanSee(string actor, PermissionKey key) => key.Actor == actor ||
        key.Endpoint == actor && key.Kind is PermissionKind.AssignTask or PermissionKind.AmendOthers ||
        scenario.PermissionAdmins.Contains(new(actor, key)) ||
        key.Kind == PermissionKind.Candidate && Allowed(new(actor, PermissionKind.ManageFunction, key.Endpoint, key.Function));

    public ImmutableArray<Permission> KnownPermissions(string actor) => known[actor].Permissions;

    public ActorView Project(ActorView view)
    {
        var info = known[view.Actor];
        return view with { Controls = info.Controls, Permissions = info.Permissions, Administered = info.Administered };
    }

    public Assignments? Visible(string actor, string source, Assignments actual)
    {
        ControlGrant Filter(FunctionKind kind) => CanSee(actor, source, kind) ? actual.For(kind) : Hidden;
        var drive = Filter(FunctionKind.Drive);
        var payload = Filter(FunctionKind.Payload);
        var nodes = Filter(FunctionKind.Controller);
        var camera = Filter(FunctionKind.Camera);
        var mechanics = Filter(FunctionKind.Mechanics);
        if (drive.Number == 0 && payload.Number == 0 && nodes.Number == 0 && camera.Number == 0 && mechanics.Number == 0)
            return null;
        return drive == actual.Drive && payload == actual.Payload && nodes == actual.Nodes &&
            camera == actual.Camera && mechanics == actual.Mechanics
            ? actual : new(drive, payload, nodes) { Camera = camera, Mechanics = mechanics };
    }

    public void Observe(string actor, Telemetry state)
    {
        if (state.Control == null) return;
        foreach (var kind in FunctionProfile.Kinds)
        {
            var grant = state.Control.For(kind);
            if (grant.Number > 0) Learn(actor, state.Vehicle, kind, grant.Actor, grant.Number);
        }
    }

    private void Learn(string actor, string vehicle, FunctionKind kind, string? holder, long number)
    {
        var info = known[actor];
        FunctionAssignment? old = null;
        foreach (var item in info.Controls)
            if (item.Vehicle == vehicle && item.Function == kind)
            {
                if (item.Number >= number) return;
                old = item;
                break;
            }
        var f = new FunctionAssignment(vehicle, kind, holder, number);
        known[actor] = info with { Controls = old == null ? info.Controls.Add(f) : info.Controls.Replace(old, f) };
        journal.Add(now(), "assignment-notice", f.Vehicle, Describe(f), audience: actor);
    }

    private void Notify(FunctionAssignment f)
    {
        foreach (var actor in actors.Keys)
            if (CanSee(actor, f.Vehicle, f.Function)) SendNotice(f.Vehicle, actor, new(f));
    }

    private void Notify(Permission p)
    {
        foreach (var actor in actors.Keys)
            if (CanSee(actor, p.Key)) SendNotice(p.Key.Endpoint, actor, new(Permission: p));
    }

    private void SendNotice(string endpoint, string actor, ControlNotice notice)
    {
        var mail = scenario.Mail;
        delivery.Send(endpoint, actor, new() { ControlNotice = notice }, mail.MessageBytes, mail.LifetimeUs,
            local: actor == endpoint || local(actor, endpoint));
    }

    // The reply names only the sender's own request. Readiness, competing
    // changes and the actual controller remain private to the endpoint.
    private void Refuse(string endpoint, string actor, long number, string problem)
    {
        string reason = problem switch
        {
            "Редакция разрешения изменилась" or "Номер назначения изменился" or
                "Нет права менять назначение" => problem,
            _ => "Распоряжение не выполнено"
        };
        SendNotice(endpoint, actor, new(Refusal: new(number, false, reason, now())));
    }

    private void Inform(string from, string actor, ControlNotice notice)
    {
        if (notice.Refusal is { } refusal)
            journal.Add(now(), "control-answer", from, $"№{refusal.CommandId} · {refusal.Reason}", refusal.CommandId, actor);
        if (notice.Assignment is { } f && from == f.Vehicle && CanSee(actor, f.Vehicle, f.Function))
            Learn(actor, f.Vehicle, f.Function, f.Actor, f.Number);
        if (notice.Permission is not { } p || from != p.Key.Endpoint || !CanSee(actor, p.Key)) return;
        var info = known[actor];
        var old = info.Permissions.FirstOrDefault(a => a.Key == p.Key);
        if (old != null && old.Revision >= p.Revision) return;
        known[actor] = info with { Permissions = old == null ? info.Permissions.Add(p) : info.Permissions.Replace(old, p) };
        journal.Add(now(), "permission-notice", from, Describe(p), audience: actor);
    }
}
