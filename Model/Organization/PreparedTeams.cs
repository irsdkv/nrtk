namespace Nrtk;

public sealed record PreparedMachine(ActorProfile Operator, Build Build, Pose Start,
    bool ScoresObjective = true, string? ReliefActor = null);

// Compose a prepared roster before adding scenario-specific networks and stock.
// Named leads receive allied status; observations still need a live feed or a report.
public static class PreparedTeams
{
    public static Scenario Compose(Scenario basis, PreparedMachine[] machines, params string[] leads)
    {
        var members = machines.ToDictionary(m => m.Operator.Actor);
        var leaders = leads.ToDictionary(name => members[name].Operator.Side, name => name);
        string Lead(string side) => leaders.Single(p => p.Key == side).Value;
        List<FunctionProfile> functions = [];
        List<Permission> permissions = [];

        foreach (var machine in machines)
        {
            var actor = machine.Operator;
            string lead = Lead(actor.Side);
            if (machine.ReliefActor is { } relief && members[relief].Operator.Side != actor.Side)
                throw new InvalidDataException("Сменный оператор должен принадлежать той же стороне.");

            foreach (var kind in FunctionProfile.Kinds)
            {
                bool installed = machine.Build.Design.Providers(kind).Any();
                bool assigned = installed && (kind switch
                {
                    FunctionKind.Drive => actor.CanDrive,
                    FunctionKind.Payload => actor.CanUsePayload,
                    FunctionKind.Controller => actor.CanManageNodes,
                    _ => true
                });
                functions.Add(new(actor.Vehicle, kind, assigned ? actor.Actor : null));
                if (!installed) continue;
                permissions.Add(new(new(lead, PermissionKind.ManageFunction, actor.Vehicle, kind)));
                if (assigned) permissions.Add(new(new(actor.Actor, PermissionKind.Candidate, actor.Vehicle, kind)));
                if (machine.ReliefActor is { } candidate && candidate != actor.Actor)
                    permissions.Add(new(new(candidate, PermissionKind.Candidate, actor.Vehicle, kind)));
            }
        }

        var actors = machines.Select(machine =>
        {
            var actor = machine.Operator;
            bool lead = Lead(actor.Side) == actor.Actor;
            var visible = machines.Where(m => m.Operator.Side == actor.Side &&
                (lead || m.Operator.Actor == actor.Actor || m.ReliefActor == actor.Actor));
            return actor with
            {
                Feeds = [.. visible.Select(m => new Feed(m.Operator.Vehicle, Live: m.Operator.Actor == actor.Actor)
                {
                    LeadOverviewOnly = lead && m.Operator.Actor != actor.Actor && m.ReliefActor != actor.Actor
                })],
                Addresses = [.. machines.Where(m => m.Operator.Side == actor.Side && m.Operator.Actor != actor.Actor)
                    .Select(m => new MailAddress(m.Operator.Actor))]
            };
        }).ToArray();

        var plan = basis with
        {
            Actors = actors,
            Vehicles = [.. machines.Select(m => new Placement(m.Operator.Vehicle, m.Build.Id, m.Build.Version, m.Start)
                { Side = m.Operator.Side })],
            Functions = [.. functions], Permissions = [.. permissions], PermissionAdmins = [],
            Goals = [.. basis.Goals.Select(g => g with
            {
                Vehicles = [.. machines.Where(m => m.Operator.Side == g.Side && m.ScoresObjective &&
                    m.Build.Flight == null).Select(m => m.Operator.Vehicle)]
            })]
        };
        var network = plan.ExplicitNetwork([.. machines.Select(m => m.Build)]);
        var nodes = network.Terminals.Select(n => n with { Relay = true }).ToArray();
        var links = network.Links.ToList();
        var resources = network.Resources.ToList();
        foreach (var machine in machines)
        {
            string lead = Lead(machine.Operator.Side);
            string hub = nodes.Single(n => n.Addresses?.Contains(lead) == true).Id;
            foreach (var node in nodes.Where(n => n.Vehicle == machine.Operator.Vehicle &&
                !Terminals.RequiresWire(machine.Build.Design.Get(n.Part).Profile)))
            {
                Connect(node.Id, hub);
                Connect(hub, node.Id);
            }

            void Connect(string from, string to)
            {
                if (from == to || links.Any(l => l.From == from && l.To == to)) return;
                string id = $"командная связь {links.Count + 1}";
                var radio = machine.Build.Radio;
                links.Add(new(id, from, to, [id], radio.BytesPerSecond, radio.LatencyUs));
                resources.Add(new(id, radio.BytesPerSecond));
            }
        }
        return network with { Terminals = nodes, Links = [.. links], Resources = [.. resources] };
    }
}
