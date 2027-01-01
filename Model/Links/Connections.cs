using System.Collections.Immutable;

namespace Nrtk;

public sealed record LinkOutage(string Link, long FromUs, long UntilUs);
public sealed record PendingConfirmation(long Number, string? Recipient, int Attempt, long CreatedUs, long DeadlineUs);
public sealed record CommandCommunications(long AtUs, string? Terminal, TerminalState? State, int QueueBytes,
    int QueuedBytes, bool Sending, PendingConfirmation[] AwaitingAck);

public sealed partial record Scenario
{
    public TransportLink[] Links { get; init; } = [];
    public TransportResource[] Resources { get; init; } = [];
    public LinkOutage[] Outages { get; init; } = [];

    // Freeze both sides together. Explicit stations stay at their starting positions
    // even when the player subsequently moves a vehicle or reassigns an operator.
    public Scenario ExplicitNetwork(Build[] ready)
    {
        if (Terminals.Length != 0) return this;
        var terrain = new Terrain(Map);
        var roster = Vehicles.Select(v => new BattleUnit(SideOf(v.Vehicle), v,
            ready.FirstOrDefault(b => b.Id == v.BuildId && b.Version == v.Version)
                ?? throw new InvalidDataException($"Выберите версию сборки для «{v.Vehicle}»."), terrain)).ToArray();
        foreach (var unit in roster)
            if (unit.Launch.Mount is { } mount)
            {
                var carrier = roster.FirstOrDefault(u => u.Vehicle == mount.Carrier)
                    ?? throw new InvalidDataException($"Не найден носитель аппарата {unit.Vehicle}.");
                unit.Position = carrier.Position.Then(mount.Offset);
            }
        var nodes = Nrtk.Terminals.Defaults(roster, Actors);
        var (links, resources) = NetworkLinks(roster, nodes);
        Transport.Validate(nodes, links, resources);
        return this with { Terminals = nodes, Links = links, Resources = resources };
    }

    // An implicit point-to-point assignment expands into ordinary directed links.
    // A kit replaces its built-in radio with separate controller cables and relays.
    internal (TransportLink[] Links, TransportResource[] Resources) NetworkLinks(BattleUnit[] roster, TerminalProfile[] nodes)
    {
        var links = Links;
        var resources = Resources;
        if (Terminals.Length == 0 && links.Length == 0 && resources.Length == 0)
        {
            var direct = new List<TransportLink>();
            foreach (var u in roster)
            {
                var operators = Actors.Where(a => !a.Local && a.Vehicle == u.Vehicle).ToArray();
                if (operators.Length == 0 || !nodes.Any(t => t.Addresses?.Contains(u.Vehicle) == true)) continue;
                var radio = u.Build.Radio;
                void Connect(string from, string to, string? line = null)
                {
                    string id = $"канал {direct.Count + 1}";
                    direct.Add(new(id, from, to, [id], radio.BytesPerSecond, line == null ? radio.LatencyUs : 0, Line: line));
                }
                if (u.Build.RemoteNodes is { } kit)
                {
                    foreach (string part in kit.Parts)
                    {
                        string remote = $"{u.Vehicle}/{part}";
                        foreach (var c in u.Design.Connections.Where(c => c.Service == Service.Data &&
                            c.Line != null && (c.From == part || c.To == part)))
                            Connect(c.From == part ? remote : u.Vehicle, c.To == part ? remote : u.Vehicle, c.Line);
                        foreach (var actor in operators)
                        {
                            Connect(actor.Actor, remote);
                            Connect(remote, actor.Actor);
                        }
                    }
                }
                else foreach (var actor in operators)
                {
                    Connect(actor.Actor, u.Vehicle);
                    Connect(u.Vehicle, actor.Actor);
                }
            }
            links = [.. direct];
            resources = [.. links.Select(l => new TransportResource(l.Id, l.BytesPerSecond))];
        }
        return (links, resources);
    }
}

public sealed partial class Episode
{
    private readonly TerminalProfile[] nodes;
    private readonly Terminals terminals;
    private readonly Transport transport;
    private readonly Delivery delivery;
    private readonly Board board;
    private readonly Controls controls;

    private Transport CreateTransport()
    {
        var (links, resources) = Scenario.NetworkLinks(roster, nodes);
        var network = new Transport(nodes, links, resources, terminals.State, Condition, random, journal,
            terminals.Start, terminals.Stop, (id, outgoing) => terminals.DataRate(id, outgoing) > 0,
            commandModel: Scenario.CommandModel);
        terminals.ValidateLinks(links);
        foreach (var outage in Scenario.Outages)
            if (outage == null || outage.FromUs < 0 || outage.FromUs >= outage.UntilUs ||
                !links.Any(l => l.Id == outage.Link))
                throw new InvalidDataException("Проверьте соединение и время перерыва связи.");
        foreach (var node in nodes)
            foreach (string address in node.Addresses ?? [])
            {
                string? side = actors.GetValueOrDefault(address)?.Side ?? machines.GetValueOrDefault(address)?.Side ??
                    Scenario.Boards.FirstOrDefault(b => b.Address == address)?.Side;
                if (side != terminals.Endpoint(node.Id).Side)
                    throw new InvalidDataException($"Проверьте сторону и адрес «{address}» на терминале «{node.Id}».");
                if (machines.GetValueOrDefault(address) is { } owner &&
                    (node.Vehicle != address || node.Part != owner.Design.Owner(FunctionKind.Radio)?.Id &&
                     node.Part != owner.Design.Owner(FunctionKind.Controller)?.Id))
                    throw new InvalidDataException($"Назначьте адрес «{address}» собственной радиостанции или контроллеру.");
            }
        foreach (var service in Scenario.Boards)
            if (terminals.Resolve(service.Address) == null)
                throw new InvalidDataException($"Назначьте терминал своей стороны для сервиса «{service.Address}».");
        return network;
    }

    private LinkCondition Condition(TransportLink link)
    {
        if (!NetworkOpen(link.Id) || NowUs >= cutUs && terminals.Resolve(roster[0].Vehicle) == link.From ||
            Scenario.Outages.Any(o => o.Link == link.Id && NowUs >= o.FromUs && NowUs < o.UntilUs))
            return default;
        var ports = new List<DataPort>();
        if (link.Line != null) return new(terminals.WiredRate(link, ports), link.Success, Ports: ports);
        double factor = RadioFactor(terminals.Endpoint(link.From), terminals.Endpoint(link.To));
        if (factor <= 0) return default;
        double receive = terminals.DataRate(link.To, false, ports);
        double rate = terminals.DataRate(link.From, true, ports);
        return new(Math.Min(rate, receive), link.Success * factor, rate, ports);
    }

    // Delayed arrival must not reroll reception. A completed span sees the
    // final geometry and the power granted through that span, before new events.
    private double ReceptionChance(TransportLink link) => link.Line != null ? link.Success :
        link.Success * RadioFactor(terminals.Endpoint(link.From), terminals.Endpoint(link.To), completing: true);

    private long NextLinkEvent()
    {
        long next = Math.Min(Math.Min(transport.NextUs, controls.NextUs), Math.Min(delivery.NextUs, board.NextUs));
        foreach (var outage in Scenario.Outages)
        {
            if (outage.FromUs > NowUs) next = Math.Min(next, outage.FromUs);
            else if (outage.UntilUs > NowUs) next = Math.Min(next, outage.UntilUs);
        }
        return next;
    }

    private void AdvanceLinks(bool startQueued)
    {
        terminals.Refresh(NowUs);
        // Rights change at the destination. Process all arrivals at this instant
        // before acting on the commands they can invalidate.
        transport.Settle(delivery.Completed, ReceiveAtBoundary);
        if (arrivals.Count > 0)
        {
            foreach (var (message, address) in arrivals)
                if (message.Body.PermissionChange != null || message.Body.CommandReparent != null) delivery.Receive(message, address);
        }
        AdvanceSupply();
        controls.Advance();
        if (arrivals.Count > 0)
        {
            foreach (var (message, address) in arrivals)
                if (message.Body.Handover != null) delivery.Receive(message, address);
            foreach (var (message, address) in arrivals)
                if (message.Body.PermissionChange == null && message.Body.CommandReparent == null && message.Body.Handover == null)
                    delivery.Receive(message, address);
            arrivals.Clear();
            AdvanceSupply();
        }
        if (startQueued)
        {
            transport.Start();
            // Reserving a transmitter can change the availability of a shared bus.
            transport.Settle(delivery.Completed, delivery.Receive);
            // Boundary operations can occupy the final power grant of an
            // ongoing job even if transmission ends before the next step.
            CheckWork();
            bool disconnect = terminals.ReleasingWire;
            ResolveSupport();
            // A direct release can open a cable after the transmitter was granted
            // power. Settle the unfinished transfer before moving either end.
            if (disconnect) transport.Settle(delivery.Completed, delivery.Receive);
            // Manual interventions also settle here. Capture must reflect a
            // changed supply or control path before the next save or decision.
            if (Scenario.Contest != null && (NowUs < Scenario.DurationUs || !Cycle.Opened))
            {
                UpdateContest();
                EndOnGoal();
            }
        }
        else
        {
            delivery.Advance();
            board.RunDue(NowUs, staff.Absent);
        }
    }

    private readonly List<(Message Message, string Address)> arrivals = [];
    private void ReceiveAtBoundary(Message message, string address) => arrivals.Add((message, address));

    private DeliveryResult? Deliver(Message message, string recipient)
    {
        var body = message.Body;
        if (body.Handover != null || body.PermissionChange != null || body.ControlNotice != null)
        {
            if (body.ControlNotice == null)
                journal.Add(NowUs, "control-received", recipient,
                    $"Получено распоряжение №{Message.Number(message.Id)} · {message.Sender}", message.Id);
            var result = controls.Apply(message, recipient);
            if (body.PermissionChange?.Key.Kind == PermissionKind.IssueStock) stock.Refresh(body.PermissionChange.Key);
            return result;
        }
        // An operator reply may carry the same typed status for the command chain.
        if (body.OperatorReport != null) return ReceiveOperatorReport(message, recipient);
        // A named inbox can still receive mail. Do not feed a vacant post in-flight readings or reports.
        if (staff.Absent(recipient) && (body.Reading != null || body.Live != null ||
            body.Revision != null || body.StockReport != null || body.CommandReport != null ||
            body.ReportRequest != null || body.ReportResponse != null || body.OperatorEscort != null)) return null;
        if (body.ReportRequest != null) return ReceiveCommandReportRequest(message, recipient);
        if (body.ReportResponse != null) return ReceiveCommandReportResponse(message, recipient);
        if (body.CommandReport != null) return ReceiveCommandReport(message, recipient);
        if (body.CommandOrganizationNotice != null) return ReceiveCommandOrganizationNotice(message, recipient);
        if (body.CommandReserveAllocationChange != null || body.CommandReserveAllocationResult != null)
            return ReceiveCommandReserveAllocation(message, recipient);
        if (body.CommandDetachmentClose != null) return ReceiveCommandDetachmentClose(message, recipient);
        if (body.CommandReparent != null) return ReceiveReparent(message, recipient);
        if (body.CommandVehicleTransfer != null) return ReceiveCommandVehicleTransfer(message, recipient);
        if (body.ReinforcementRequest != null || body.ReinforcementDecision != null || body.ReinforcementReport != null)
            return ReceiveReinforcement(message, recipient);
        if (body.OperatorEscort != null) return ReceiveOperatorEscort(message, recipient);
        if (body.OperatorOrder != null) return ReceiveOperatorOrder(message, recipient);
        if (body.Stock != null || body.StockQuery != null || body.StockReport != null) return ReceiveStock(message, recipient);
        if (body.Task != null) return ReceiveTask(message, recipient);
        if (body.Command is { } command)
        {
            var receiver = Unit(recipient);
            Admit(receiver, command);
            return new(receiver.Result);
        }
        if (body.Edit != null || body.Revision != null || body.Read != null || body.Reply != null)
            return board.Receive(message, recipient, NowUs);

        if (body.Reading is { } reading) Receive(recipient, reading);
        else if (body.Live is { } live)
        {
            var owner = Actor(recipient);
            var interpretation = owner.Human && !staff.CanAct(recipient) ? null : owner.Interpretation;
            if (KnowledgeOf(recipient).ReceiveLive(live, NowUs, body.Signals, interpretation, random,
                    (signal, report) => RecordResearchDetection(live.Source, signal, report)) is { } slice)
            {
                if (!slice.Observations.IsEmpty) staff.Attend(recipient);
                journal.Add(NowUs, "live", slice.Source,
                    $"Наблюдение №{slice.Sequence} · отметок {slice.Observations.Length}", audience: recipient, live: slice);
                PublishCommandObservation(recipient, slice);
            }
        }
        else
        {
            KnowledgeOf(recipient).ReceiveMail(message, NowUs);
            staff.Attend(recipient);
            journal.Add(NowUs, "mail", message.Sender, body.Text ?? "Переслана отметка", audience: recipient);
            return new();
        }
        return null;
    }

    public ActorView View(string actor) => ProjectCommandIntelligence(ProjectCommandOrganization(ProjectOperatorOrders(board.Project(controls.Project(KnowledgeOf(actor)
        .View(NowUs) with { Map = mapBrief, Objective = ObjectiveAt(actor),
            Addresses = delivery.Addresses(actor),
            Stock = stock.View(actor), MailLifetimeUs = Scenario.Mail.LifetimeUs,
            DecisionIntervalUs = Scenario.IntervalUs, TravelProfiles = KnownTravel(actor) })))));

    // A shared device remains local while offline. Only a ready path can
    // deliver, but losing power must not turn earlier receipts into remote ones.
    private TerminalState? SharedStation(string from, string to)
    {
        if (terminals.Resolve(from) is not { } id || terminals.Resolve(to) != id) return null;
        var node = terminals[id];
        if (node.Station != null) return terminals.State(id);
        if (Scenario.CommandModel && actors.ContainsKey(from) && actors.ContainsKey(to))
        {
            var shared = terminals.State(id);
            return shared == TerminalState.Ready &&
                (terminals.ControllerRate(node, true) <= 0 || terminals.ControllerRate(node, false) <= 0)
                ? TerminalState.Offline : shared;
        }

        bool outgoing = actors.ContainsKey(from);
        string service = outgoing ? to : from;
        if (!actors.TryGetValue(outgoing ? from : to, out var actor) || !actor.Local ||
            actor.Vehicle != node.Vehicle || !Scenario.Boards.Any(b => b.Address == service)) return null;
        var state = terminals.State(id);
        return state == TerminalState.Ready && terminals.ControllerRate(node, outgoing) <= 0
            ? TerminalState.Offline : state;
    }

    private bool SameStation(string from, string to) => SharedStation(from, to) == TerminalState.Ready;

    // The terminal can measure its shared buffer. Only the sender may see
    // its acknowledgment waits. No remote status or route probe is involved.
    public CommandCommunications CommunicationsOf(string actor)
    {
        Actor(actor);
        string? id = terminals.Resolve(actor);
        // Mail groups have already been expanded internally. Never expose
        // their names, member counts or partial ACKs via a transport view.
        string? Recipient(Message m) => m.Body.Text == null && m.Body.Forwarded == null &&
            m.Recipients is [var address] && delivery.Addresses(actor).Any(a => !a.Group && a.Address == address)
                ? address : null;
        var pending = delivery.PendingAcks.Where(p => p.Message.Sender == actor && p.Message.DeadlineUs > NowUs)
            .Select(p => new PendingConfirmation(Message.Number(p.Message.Id), Recipient(p.Message),
                p.Attempt, p.Message.CreatedUs, p.Message.DeadlineUs));
        return new(NowUs, id, id == null ? null : terminals.State(id), id == null ? 0 : terminals[id].QueueBytes,
            id == null ? 0 : transport.QueuedBytes(id), id != null && transport.Sending(id), [.. pending]);
    }

    public bool Connection(string from, string to) => SameStation(from, to) ||
        terminals.Resolve(from) is { } source &&
        terminals.Resolve(to) is { } target && transport.CanReach(source, target);
    public ImmutableArray<RemoteStatus> Nodes(string vehicle) => terminals.Inspect(vehicle);
    public IEnumerable<BoardRevision> Publications(string side) => board.Publications(side);

    // Programs already account for their reply. Only direct actor submissions enter here.
    private void SettleManualAction(string actor, bool submitted)
    {
        if (submitted) staff.Attend(actor, action: true);
        AdvanceLinks(startQueued: true);
    }

    public long? SendMail(string sender, string address, string text, Contact? forwarded = null, bool confirm = false)
        => SubmitManualMail(sender, address, text, forwarded, confirm).Number;

    public bool EditMark(string actor, BoardEdit edit)
    {
        EnsureBoundary();
        if (!actors.TryGetValue(actor, out var source) || !Ready(source)) return false;
        bool accepted = board.Edit(actor, edit, NowUs);
        SettleManualAction(actor, accepted);
        return accepted;
    }

    public bool ReadMarks(string actor, string scope)
    {
        EnsureBoundary();
        if (!actors.TryGetValue(actor, out var source) || !Ready(source)) return false;
        bool accepted = board.Read(actor, scope);
        SettleManualAction(actor, accepted);
        return accepted;
    }
}
