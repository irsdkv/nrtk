using System.Collections.Immutable;

namespace Nrtk;

public sealed record CommandMember(string Actor, string? Superior, string Division, long Revision, bool Active = true);
public sealed record CommandReparent(string Recipient, long ExpectedRevision, string Superior, string? Division = null);
public sealed record CommandVehicleTransfer(string Vehicle, long ExpectedRevision, string Commander);
public sealed record CommandReserveBalance(string Item, string Commander, int Allocated, int Available, long ObservedUs = 0, long Revision = 1);
public sealed record CommandOrganizationNotice(CommandMember? Member = null, VehicleAffiliation? Vehicle = null,
    CommandReserveBalance? Reserve = null);
public sealed record CommandOrganizationKnowledge(string Actor, CommandMember[] Members, VehicleAffiliation[] Vehicles,
    CommandReserveBalance[] Reserves);
public sealed record CommandOrganizationView(ImmutableArray<CommandMember> Members,
    ImmutableArray<VehicleAffiliation> Vehicles, ImmutableArray<CommandReserveBalance> Reserves,
    ImmutableArray<ReinforcementStatus> Requests)
{
    public static readonly CommandOrganizationView Empty = new([], [], [], []);
    public bool Equals(CommandOrganizationView? other) => other != null && Members.SequenceEqual(other.Members) &&
        Vehicles.SequenceEqual(other.Vehicles) && Reserves.SequenceEqual(other.Reserves) && Requests.SequenceEqual(other.Requests);
    public override int GetHashCode() => HashCode.Combine(Members.Length, Vehicles.Length, Reserves.Length, Requests.Length);
}

public sealed partial record ActorBrief
{
    public long CommandRevision { get; init; } = 1;
    public bool CommandActive { get; init; } = true;
}
public sealed partial record ActorView
{
    public CommandOrganizationView CommandOrganization { get; init; } = CommandOrganizationView.Empty;
}
public sealed partial record ActorAction
{
    public CommandReparent? Reparent { get; init; }
    public CommandVehicleTransfer? TransferVehicle { get; init; }
}
public sealed partial record MessageContent
{
    public CommandReparent? CommandReparent { get; init; }
    public CommandVehicleTransfer? CommandVehicleTransfer { get; init; }
    public CommandOrganizationNotice? CommandOrganizationNotice { get; init; }
}

public sealed partial class Knowledge
{
    private bool mutableCommandHierarchy;
    internal void EnableCommandHierarchy() => mutableCommandHierarchy = true;
    internal ActorBrief CommandBrief => brief;
    internal void ChangeCommandSuperior(string superior, string? division)
    {
        brief = brief with { Superior = superior, Division = division ?? brief.Division,
            CommandRevision = checked(brief.CommandRevision + 1) };
    }
    internal void CloseCommandDetachment() => brief = brief with
        { CommandActive = false, CommandRevision = checked(brief.CommandRevision + 1) };
}

public sealed partial class Episode
{
    private readonly Dictionary<string, VehicleAffiliation> commandVehicles = [];
    private readonly Dictionary<string, Dictionary<string, CommandMember>> commandKnownMembers = [];
    private readonly Dictionary<string, Dictionary<string, VehicleAffiliation>> commandKnownVehicles = [];
    private readonly Dictionary<(string Item, string Commander), ReserveAllocation> commandReserves = [];
    private readonly Dictionary<string, Dictionary<(string Item, string Commander), CommandReserveBalance>> commandKnownReserves = [];

    public bool CommandActorActive(string actor) => !Scenario.CommandModel || KnowledgeOf(actor).CommandBrief.CommandActive;

    public string? CommandParent(string actor) => KnowledgeOf(actor).CommandBrief.Superior;

    public IEnumerable<string> CommandAncestors(string actor)
    {
        HashSet<string> seen = [actor];
        for (string? id = CommandParent(actor); id != null && seen.Add(id); id = CommandParent(id)) yield return id;
    }

    private bool CommandHeadquarters(string actor, string side) =>
        actors.TryGetValue(actor, out var profile) && profile.Side == side && profile.Role == ActorRole.Commander;

    private bool CommandLeader(string actor, string side) => actors.TryGetValue(actor, out var profile) &&
        profile.Side == side && profile.Role is ActorRole.Commander or ActorRole.Leader;

    private void InitializeCommandOrganization()
    {
        if (!Scenario.CommandModel) return;
        foreach (var a in knowledge.Values) a.EnableCommandHierarchy();
        foreach (var owned in Scenario.CommandVehicles)
        {
            if (owned == null || owned.Revision != 1 || !machines.TryGetValue(owned.Vehicle, out var u) ||
                !CommandLeader(owned.Commander, u.Side) || !commandVehicles.TryAdd(owned.Vehicle, owned))
                throw new InvalidDataException("Проверьте единственное закрепление каждой машины за своим штабом или отрядом.");
        }
        // A draft may precede headquarters organization; no machine has two owners.
        foreach (var u in roster)
            if (!commandVehicles.ContainsKey(u.Vehicle) && actors.Values.FirstOrDefault(a =>
                    a.Side == u.Side && a.Role == ActorRole.Commander) is { } hq)
                commandVehicles.Add(u.Vehicle, new(u.Vehicle, hq.Actor));
        foreach (var group in Scenario.CommandReserves.GroupBy(a => a.Item))
        {
            var item = Scenario.Stock.SingleOrDefault(i => i.Id == group.Key);
            var side = Scenario.Boards.FirstOrDefault(b => b.Address == item?.Warehouse)?.Side;
            if (item == null || side == null || group.Sum(a => (long)a.Quantity) > item.Quantity ||
                group.Any(a => a.Quantity <= 0 || !CommandLeader(a.Commander, side)) ||
                group.DistinctBy(a => a.Commander).Count() != group.Count())
                throw new InvalidDataException("Проверьте остаток и владельцев закреплённого резерва.");
            foreach (var allocation in group) commandReserves.Add((allocation.Item, allocation.Commander), allocation);
        }
        foreach (var actor in actors.Values)
        {
            bool hq = actor.Role == ActorRole.Commander;
            commandKnownMembers[actor.Actor] = actors.Values.Where(a => a.Side == actor.Side &&
                (hq || a.Actor == actor.Actor || a.Superior == actor.Actor)).ToDictionary(a => a.Actor,
                a => new CommandMember(a.Actor, a.Superior, a.Division, 1));
            commandKnownVehicles[actor.Actor] = commandVehicles.Values.Where(v => Unit(v.Vehicle).Side == actor.Side &&
                (hq || v.Commander == actor.Actor || v.Vehicle == actor.Vehicle)).ToDictionary(v => v.Vehicle);
            commandKnownReserves[actor.Actor] = commandReserves.Values.Where(r => Actor(r.Commander).Side == actor.Side &&
                (hq || r.Commander == actor.Actor)).ToDictionary(r => (r.Item, r.Commander),
                    r => new CommandReserveBalance(r.Item, r.Commander, r.Quantity, r.Quantity));
        }
    }

    private string? SendReparent(string actor, CommandReparent order)
    {
        if (!Scenario.CommandModel || string.IsNullOrWhiteSpace(order.Recipient) || string.IsNullOrWhiteSpace(order.Superior) ||
            !actors.TryGetValue(order.Recipient, out var recipient) ||
            !CommandHeadquarters(actor, recipient.Side) || !CommandLeader(order.Superior, recipient.Side) ||
            !CommandActorActive(order.Superior) ||
            recipient.Role == ActorRole.Commander || recipient.Role == ActorRole.Leader && Actor(order.Superior).Role != ActorRole.Commander ||
            order.ExpectedRevision <= 0)
            return "Нет права менять указанное подчинение";
        return SendCommandOrganization(actor, order.Recipient, new() { CommandReparent = order });
    }

    private string? SendCommandOrganization(string actor, string recipient, MessageContent body)
    {
        if (!delivery.Addresses(actor).Any(a => a.Address == recipient && a.CanSend && !a.Group))
            return "Нет доступного личного адреса";
        var mail = Scenario.Mail;
        return delivery.Send(actor, recipient, body, mail.MessageBytes, mail.LifetimeUs, confirm: true) != null
            ? null : "Распоряжение не отправлено";
    }

    private DeliveryResult ReceiveReparent(Message message, string recipient)
    {
        var order = message.Body.CommandReparent!;
        var brief = KnowledgeOf(recipient).CommandBrief;
        string? reason = order.Recipient != recipient || !CommandHeadquarters(message.Sender, Actor(recipient).Side) ||
            Actor(recipient).Role == ActorRole.Commander || !CommandLeader(order.Superior, Actor(recipient).Side)
            ? "Нет права менять указанное подчинение"
            : !CommandActorActive(order.Superior) ? "Отряд нового командира расформирован"
            : Actor(recipient).Role == ActorRole.Leader && Actor(order.Superior).Role != ActorRole.Commander
                ? "Лейтенант подчиняется только штабу стороны"
            : brief.CommandRevision != order.ExpectedRevision ? "Редакция подчинения изменилась"
            : order.Superior == recipient || CommandAncestors(order.Superior).Contains(recipient) ? "Цепочка подчинения образует цикл"
            : null;
        if (reason == null)
        {
            string? oldSuperior = brief.Superior;
            KnowledgeOf(recipient).ChangeCommandSuperior(order.Superior, order.Division);
            controls.ChangeCommandSuperior(recipient, order.Superior);
            var current = KnowledgeOf(recipient).CommandBrief;
            var member = new CommandMember(recipient, current.Superior, current.Division, current.CommandRevision, current.CommandActive);
            commandKnownMembers[recipient][recipient] = member;
            foreach (string receiver in new[] { message.Sender, oldSuperior, order.Superior }.OfType<string>().Distinct())
                SendCommandOrganizationNotice(recipient, receiver, new(Member: member));
        }
        journal.Add(NowUs, "command-parent", message.Sender,
            $"{recipient} → {order.Superior} · {reason ?? "подчинение принято"}", message.Id, recipient);
        return new(new(message.Id, reason == null, reason ?? "Подчинение принято", NowUs));
    }

    private string? SendCommandVehicleTransfer(string actor, CommandVehicleTransfer order)
    {
        if (!Scenario.CommandModel || string.IsNullOrWhiteSpace(order.Vehicle) || string.IsNullOrWhiteSpace(order.Commander) ||
            !machines.TryGetValue(order.Vehicle, out var u) ||
            !CommandHeadquarters(actor, u.Side) || !CommandLeader(order.Commander, u.Side) || order.ExpectedRevision <= 0)
            return "Нет права передавать машину этому отряду";
        var mail = Scenario.Mail;
        return delivery.Send(actor, order.Vehicle, new() { CommandVehicleTransfer = order },
            mail.MessageBytes, mail.LifetimeUs, confirm: true) != null ? null : "Передача не отправлена";
    }

    private DeliveryResult ReceiveCommandVehicleTransfer(Message message, string recipient)
    {
        var order = message.Body.CommandVehicleTransfer!;
        var old = commandVehicles.GetValueOrDefault(recipient);
        string? reason = recipient != order.Vehicle || old == null ||
            !CommandHeadquarters(message.Sender, Unit(recipient).Side) || !CommandLeader(order.Commander, Unit(recipient).Side)
            ? "Нет права передавать машину этому отряду"
            : !CommandActorActive(order.Commander) ? "Отряд получателя расформирован"
            : old.Revision != order.ExpectedRevision ? "Редакция принадлежности машины изменилась" : null;
        if (reason == null)
        {
            commandVehicles[recipient] = old! with { Commander = order.Commander, Revision = checked(old.Revision + 1) };
            controls.ChangeCommandVehicleOwner(recipient, order.Commander);
            foreach (string receiver in new[] { message.Sender, old!.Commander, order.Commander }.Distinct())
                SendCommandOrganizationNotice(recipient, receiver, new(Vehicle: commandVehicles[recipient]));
        }
        journal.Add(NowUs, "command-vehicle", message.Sender,
            $"{recipient} → {order.Commander} · {reason ?? "принадлежность принята; назначения функций сохранены"}", message.Id);
        return new(new(message.Id, reason == null, reason ?? "Принадлежность принята", NowUs));
    }

    private ActorView ProjectCommandOrganization(ActorView view)
    {
        if (!Scenario.CommandModel) return view;
        var profile = Actor(view.Actor);
        bool hq = profile.Role == ActorRole.Commander;
        return view with { CommandOrganization = new(
            [.. commandKnownMembers[view.Actor].Values.Where(a => hq || a.Actor == view.Actor || a.Superior == view.Actor)],
            [.. commandKnownVehicles[view.Actor].Values.Where(v => hq || v.Commander == view.Actor || v.Vehicle == profile.Vehicle)],
            [.. commandKnownReserves[view.Actor].Values.Where(a => hq || a.Commander == view.Actor)
                .Select(a => KnownCommandReserve(view, a))],
            [.. reinforcementKnown.TryGetValue(view.Actor, out var requests) ? requests.Values : Enumerable.Empty<ReinforcementStatus>()]) };
    }

    private CommandReserveBalance KnownCommandReserve(ActorView view, CommandReserveBalance allocation)
    {
        var balance = view.Stock.Balances.FirstOrDefault(b => b.Item.Id == allocation.Item);
        int used = view.Stock.Requests.Where(r => r.Order.Item == allocation.Item &&
                (r.Order.CommandOwner ?? r.Author) == allocation.Commander && r.Stage != StockStage.Cancelled)
            .Sum(r => r.Order.Quantity - (r.Stage == StockStage.Returned ? r.Remaining : 0));
        return balance == null || balance.ObservedUs < allocation.ObservedUs ? allocation : allocation with
            { Available = Math.Max(0, allocation.Allocated - used), ObservedUs = balance.ObservedUs };
    }

    private void SendCommandOrganizationNotice(string sender, string recipient, CommandOrganizationNotice notice)
    {
        var mail = Scenario.Mail;
        delivery.Send(sender, recipient, new() { CommandOrganizationNotice = notice }, mail.MessageBytes, mail.LifetimeUs);
    }

    private DeliveryResult ReceiveCommandOrganizationNotice(Message message, string recipient)
    {
        if (!Scenario.CommandModel || !actors.TryGetValue(recipient, out var actor)) return new();
        var notice = message.Body.CommandOrganizationNotice!;
        if (notice.Member is { } member && message.Sender == member.Actor && actors.TryGetValue(member.Actor, out var source) &&
            source.Side == actor.Side && (!commandKnownMembers[recipient].TryGetValue(member.Actor, out var old) || old.Revision < member.Revision))
            commandKnownMembers[recipient][member.Actor] = member;
        if (notice.Vehicle is { } vehicle && (message.Sender == vehicle.Vehicle ||
                Scenario.Stock.Any(i => i.Id == vehicle.Vehicle && i.Warehouse == message.Sender && i.Kind == StockKind.Equipment)) &&
            Unit(vehicle.Vehicle).Side == actor.Side &&
            (!commandKnownVehicles[recipient].TryGetValue(vehicle.Vehicle, out var prior) || prior.Revision < vehicle.Revision))
            commandKnownVehicles[recipient][vehicle.Vehicle] = vehicle;
        if (notice.Reserve is { } reserve && Scenario.Stock.Any(i => i.Id == reserve.Item && i.Warehouse == message.Sender) &&
            CommandLeader(reserve.Commander, actor.Side) &&
            (!commandKnownReserves[recipient].TryGetValue((reserve.Item, reserve.Commander), out var previous) ||
                previous.Revision < reserve.Revision || previous.Revision == reserve.Revision && previous.ObservedUs <= reserve.ObservedUs))
            commandKnownReserves[recipient][(reserve.Item, reserve.Commander)] = reserve;
        journal.Add(NowUs, "command-organization-notice", message.Sender,
            notice.Member is { } m ? $"{m.Actor} → {m.Superior} · редакция {m.Revision} · {(m.Active ? "действует" : "расформирован")}" :
                notice.Vehicle is { } v ? $"{v.Vehicle} → {v.Commander} · редакция {v.Revision}" :
                    $"{notice.Reserve!.Item} → {notice.Reserve.Commander} · свободно {notice.Reserve.Available}", message.Id, recipient);
        return new();
    }

    private void RefreshCommandVehicleAuthority(string vehicle)
    {
        if (Scenario.CommandModel) controls.RefreshCommandVehicle(vehicle);
    }
}

internal sealed partial class Controls
{
    private void SetCommandPermission(Permission current, bool allow)
    {
        if (current.Allowed == allow) return;
        var next = current with { Allowed = allow, Revision = checked(current.Revision + 1) };
        if (IsData(current.Key)) applyData(next);
        rights[current.Key] = next;
        Notify(next);
        if (!allow && current.Key.Function is { } kind)
        {
            Cancel(p => p.Request.Vehicle == current.Key.Endpoint && p.Request.Function == kind &&
                (current.Key.Kind == PermissionKind.ManageFunction ? p.Manager : p.Request.Candidate) == current.Key.Actor,
                "Отозвано полномочие");
            if (current.Key.Kind == PermissionKind.Candidate && unit(current.Key.Endpoint).Control.For(kind).Actor == current.Key.Actor)
                Assign(current.Key.Endpoint, kind, null);
        }
    }

    internal void ChangeCommandSuperior(string recipient, string superior)
    {
        foreach (var p in rights.Values.Where(p => p.Key.Endpoint == recipient &&
                     p.Key.Kind is PermissionKind.AssignTask or PermissionKind.AmendOthers).ToArray())
            SetCommandPermission(p, p.Key.Actor == superior);
    }

    internal void ChangeCommandVehicleOwner(string vehicle, string commander)
    {
        foreach (var p in rights.Values.Where(p => p.Key.Endpoint == vehicle &&
                     p.Key.Kind == PermissionKind.ManageFunction && actors[p.Key.Actor].Role is ActorRole.Commander or ActorRole.Leader).ToArray())
            SetCommandPermission(p, p.Key.Actor == commander);
    }

    internal void RefreshCommandVehicle(string vehicle)
    {
        foreach (var p in rights.Values.Where(p => p.Key.Endpoint == vehicle &&
                     p.Key.Kind is PermissionKind.Candidate or PermissionKind.ManageFunction)) Notify(p);
        foreach (var kind in FunctionProfile.Kinds) Notify(Assignment(vehicle, kind));
    }

    internal void CloseCommandActor(string actor)
    {
        foreach (var permission in rights.Values.Where(p => p.Key.Actor == actor).ToArray()) SetCommandPermission(permission, false);
    }
}
