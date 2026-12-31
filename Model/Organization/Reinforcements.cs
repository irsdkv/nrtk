namespace Nrtk;

public sealed record ReinforcementRequest(string Id, string Warehouse, string Item, string Recipient,
    int Quantity, string Task, long? NeededByUs = null);
public sealed record ReinforcementDecision(string Requester, string Id, long ExpectedRevision, int Quantity,
    string Reason, string? Item = null, string? Recipient = null);
public enum ReinforcementStage { Requested, Pending, Reserved, Refused }
public sealed record ReinforcementStatus(ReinforcementRequest Request, string Requester, string Commander,
    long Revision, ReinforcementStage Stage, long ChangedUs, int Quantity = 0, string? Reason = null,
    StockRef? Stock = null);
public sealed record ReinforcementReport(ReinforcementStatus Status);

public sealed partial record ActorAction
{
    public ReinforcementRequest? ReserveRequest { get; init; }
    public ReinforcementDecision? ReserveDecision { get; init; }
}
public sealed partial record MessageContent
{
    public ReinforcementRequest? ReinforcementRequest { get; init; }
    public ReinforcementDecision? ReinforcementDecision { get; init; }
    public ReinforcementReport? ReinforcementReport { get; init; }
}
public sealed partial record StockOrder
{
    // An approval issues to the applicant's custody; it does not grant function control.
    public string? CommandOwner { get; init; }
}

public sealed partial class Episode
{
    private readonly Dictionary<(string Requester, string Id), ReinforcementStatus> reinforcements = [];
    private readonly Dictionary<string, Dictionary<(string Requester, string Id), ReinforcementStatus>> reinforcementKnown = [];

    private void KnowReinforcement(string actor, ReinforcementStatus status)
    {
        if (!reinforcementKnown.TryGetValue(actor, out var known)) reinforcementKnown[actor] = known = [];
        var key = (status.Requester, status.Request.Id);
        if (!known.TryGetValue(key, out var prior) || prior.Revision <= status.Revision) known[key] = status;
    }

    private string? SendReinforcementRequest(string actor, ReinforcementRequest request)
    {
        string? commander = CommandParent(actor);
        if (!Scenario.CommandModel || Actor(actor).Role != ActorRole.Leader || commander == null ||
            !CommandHeadquarters(commander, Actor(actor).Side) || !ValidReinforcement(request, Actor(actor).Side))
            return "Для заявки нужны штаб, ресурс, количество, получатель и задача";
        var key = (actor, request.Id);
        if (reinforcementKnown.GetValueOrDefault(actor)?.GetValueOrDefault(key) is { } prior && prior.Request != request)
            return "Номер заявки занят другим содержанием";
        var problem = SendCommandOrganization(actor, commander, new() { ReinforcementRequest = request });
        if (problem == null)
        {
            KnowReinforcement(actor, new(request, actor, commander, 1, ReinforcementStage.Requested, NowUs));
            journal.Add(NowUs, "reinforcement-request", actor,
                $"{request.Id} · {request.Item} × {request.Quantity} · {request.Task}", audience: actor);
        }
        return problem;
    }

    private bool ValidReinforcement(ReinforcementRequest request, string side) =>
        !string.IsNullOrWhiteSpace(request.Id) && !string.IsNullOrWhiteSpace(request.Task) && request.Quantity > 0 &&
        !string.IsNullOrWhiteSpace(request.Warehouse) && !string.IsNullOrWhiteSpace(request.Item) &&
        !string.IsNullOrWhiteSpace(request.Recipient) &&
        request.NeededByUs is null or >= 0 && Scenario.Stock.Any(i => i.Id == request.Item && i.Warehouse == request.Warehouse) &&
        Scenario.Boards.Any(b => b.Address == request.Warehouse && b.Side == side) &&
        (actors.TryGetValue(request.Recipient, out var person) && person.Side == side ||
            machines.TryGetValue(request.Recipient, out var machine) && machine.Side == side);

    private string? SendReinforcementDecision(string actor, ReinforcementDecision decision)
    {
        var known = reinforcementKnown.GetValueOrDefault(actor)?.GetValueOrDefault((decision.Requester, decision.Id));
        if (!Scenario.CommandModel || known == null || known.Commander != actor ||
            !CommandHeadquarters(actor, Actor(decision.Requester).Side) || decision.Quantity < 0 ||
            decision.Quantity > known.Request.Quantity || string.IsNullOrWhiteSpace(decision.Reason))
            return "Проверьте известную заявку, количество и объяснение решения";
        if (known.Revision != decision.ExpectedRevision || known.Stage != ReinforcementStage.Pending)
            return "Редакция или состояние заявки изменились";
        var mail = Scenario.Mail;
        if (delivery.Send(actor, known.Request.Warehouse, new() { ReinforcementDecision = decision },
                mail.MessageBytes, mail.LifetimeUs, confirm: true) == null) return "Решение не отправлено на склад";
        journal.Add(NowUs, "reinforcement-decision", actor,
            $"{decision.Id} · одобрено {decision.Quantity} · {decision.Reason}", audience: actor);
        return null;
    }

    private DeliveryResult ReceiveReinforcement(Message message, string recipient)
    {
        if (message.Body.ReinforcementReport is { Status: var reported })
        {
            if (recipient != reported.Requester && recipient != reported.Commander ||
                message.Sender != reported.Request.Warehouse && message.Sender != reported.Commander)
                return new();
            KnowReinforcement(recipient, reported);
            journal.Add(NowUs, "reinforcement-report", message.Sender,
                $"{reported.Request.Id} · {reported.Stage} · {reported.Reason}", message.Id, recipient);
            return new();
        }
        if (message.Body.ReinforcementRequest is { } request)
        {
            string? problem = !ValidReinforcement(request, Actor(message.Sender).Side) || CommandParent(message.Sender) != recipient ||
                !CommandHeadquarters(recipient, Actor(message.Sender).Side) ? "Нет права на заявку этому штабу" : null;
            var key = (message.Sender, request.Id);
            if (reinforcements.TryGetValue(key, out var prior))
                problem ??= prior.Request == request ? null : "Номер заявки занят другим содержанием";
            else if (problem == null)
            {
                prior = new(request, message.Sender, recipient, 2, ReinforcementStage.Pending, NowUs);
                reinforcements.Add(key, prior);
            }
            if (problem == null)
            {
                KnowReinforcement(recipient, prior!);
                SendReinforcementReport(recipient, message.Sender, prior!);
            }
            journal.Add(NowUs, "reinforcement-received", message.Sender,
                $"{request.Id} · {problem ?? "ожидает решения штаба"}", message.Id, recipient);
            return new(new(message.Id, problem == null, problem ?? "Заявка получена штабом", NowUs));
        }
        var decision = message.Body.ReinforcementDecision!;
        var demandKey = (decision.Requester, decision.Id);
        var demand = reinforcements.GetValueOrDefault(demandKey);
        string? reason = demand == null || demand.Request.Warehouse != recipient || demand.Commander != message.Sender ||
            !CommandHeadquarters(message.Sender, Actor(decision.Requester).Side) ||
            CommandParent(decision.Requester) != message.Sender ? "Нет права решать эту заявку"
            : demand.Revision != decision.ExpectedRevision || demand.Stage != ReinforcementStage.Pending
                ? "Редакция или состояние заявки изменились"
            : decision.Quantity < 0 || decision.Quantity > demand.Request.Quantity || string.IsNullOrWhiteSpace(decision.Reason)
                ? "Проверьте количество и объяснение" : null;
        StockRef? stockKey = null;
        if (reason == null && decision.Quantity > 0)
        {
            var r = demand!.Request;
            var order = new StockOrder($"reserve/{decision.Requester}/{decision.Id}", r.Warehouse,
                decision.Item ?? r.Item, decision.Recipient ?? r.Recipient, decision.Quantity)
                { CommandOwner = decision.Requester };
            journal.Add(NowUs, "reinforcement-approved", message.Sender,
                $"{decision.Id} · {order.Item} × {order.Quantity} · {decision.Reason}", message.Id);
            reason = stock.Apply(message.Sender, order);
            if (reason == null) stockKey = order.Key;
        }
        if (demand != null && demand.Stage == ReinforcementStage.Pending && demand.Revision == decision.ExpectedRevision &&
            demand.Commander == message.Sender)
        {
            var updated = demand with { Revision = checked(demand.Revision + 1), ChangedUs = NowUs,
                Stage = stockKey != null ? ReinforcementStage.Reserved : ReinforcementStage.Refused,
                Quantity = stockKey != null ? decision.Quantity : 0, Reason = reason ?? decision.Reason, Stock = stockKey };
            reinforcements[demandKey] = updated;
            SendReinforcementReport(recipient, demand.Requester, updated);
            SendReinforcementReport(recipient, demand.Commander, updated);
        }
        return new(new(message.Id, reason == null, reason ?? (decision.Quantity == 0 ? "Заявка отклонена штабом" : "Ресурс зарезервирован"), NowUs));
    }

    private void SendReinforcementReport(string sender, string recipient, ReinforcementStatus status)
    {
        var mail = Scenario.Mail;
        delivery.Send(sender, recipient, new() { ReinforcementReport = new(status) }, mail.MessageBytes, mail.LifetimeUs);
    }

    private int AllocationFree(ReserveAllocation allocation)
    {
        return Math.Max(0, allocation.Quantity - AllocationUsed(allocation));
    }

    private int AllocationUsed(ReserveAllocation allocation) => stock.Requests.Where(r => r.Order.Item == allocation.Item &&
        (r.Order.CommandOwner ?? r.Author) == allocation.Commander && r.Stage != StockStage.Cancelled)
        .Sum(r => r.Order.Quantity - (r.Stage == StockStage.Returned ? r.Remaining : 0));

    private string? CheckCommandStock(string author, StockOrder order)
    {
        if (!Scenario.CommandModel) return null;
        var item = Scenario.Stock.Single(i => i.Id == order.Item);
        string owner = order.CommandOwner ?? author;
        if (!CommandLeader(owner, Actor(author).Side) || !CommandActorActive(owner) ||
            owner != author && !CommandHeadquarters(author, Actor(owner).Side))
            return "Нет права выдавать ресурс этому отряду";
        if (machines.TryGetValue(order.Recipient, out var target) && commandVehicles.TryGetValue(target.Vehicle, out var owned) &&
            item.Kind != StockKind.Equipment && owned.Commander != owner)
            return "Ресурс предназначен машине другого отряда";
        var allocation = commandReserves.GetValueOrDefault((item.Id, owner));
        int ownFree = allocation == null ? 0 : AllocationFree(allocation);
        int physicalFree = stock.Inventory.Balances.Single(b => b.Item.Id == item.Id).Free;
        if (physicalFree < order.Quantity) return "Недостаточно свободного запаса";
        int allocatedFree = commandReserves.Values.Where(a => a.Item == item.Id).Sum(AllocationFree);
        int commonFree = physicalFree - allocatedFree;
        if (Actor(author).Role == ActorRole.Leader)
            return order.Quantity <= ownFree ? null : "Нужна заявка штабу на общий резерв";
        return order.Quantity <= ownFree + commonFree ? null : "Свободный остаток закреплён за другим отрядом";
    }

    private void AcceptedCommandStock(string author, StockOrder order)
    {
        if (!Scenario.CommandModel || order.Cancel || order.Change != null || order.WithdrawReturn != null || order.Disconnect != null ||
            Scenario.Stock.Single(i => i.Id == order.Item).Kind != StockKind.Equipment) return;
        string owner = order.CommandOwner ?? author;
        var old = commandVehicles[order.Item];
        if (old.Commander == owner) return;
        commandVehicles[order.Item] = old with { Commander = owner, Revision = checked(old.Revision + 1) };
        controls.ChangeCommandVehicleOwner(order.Item, owner);
        // Custody was approved at the warehouse; its report must return before a remote HQ learns it.
        foreach (string recipient in new[] { author, old.Commander, owner }.Distinct())
            SendCommandOrganizationNotice(order.Warehouse, recipient, new(Vehicle: commandVehicles[order.Item]));
        journal.Add(NowUs, "command-vehicle", order.Warehouse, $"{order.Item} закреплена за {owner}; ожидается фактическая доставка");
    }
}
