namespace Nrtk;

// Quantity is the desired uncommitted remainder. Existing shipments retain their owner and route.
public sealed record CommandReserveAllocationChange(string Id, string Warehouse, string Item,
    string Commander, int Quantity, long ExpectedRevision);
public sealed record CommandReserveAllocationResult(string Author, CommandReserveAllocationChange Change,
    bool Accepted, string Reason, long AtUs, CommandReserveBalance? Balance = null);
public sealed record CommandDetachmentClose(string Recipient, long ExpectedRevision);

public sealed partial record ActorAction
{
    public CommandReserveAllocationChange? ReserveAllocationChange { get; init; }
    public CommandDetachmentClose? CloseDetachment { get; init; }
}
public sealed partial record MessageContent
{
    public CommandReserveAllocationChange? CommandReserveAllocationChange { get; init; }
    public CommandReserveAllocationResult? CommandReserveAllocationResult { get; init; }
    public CommandDetachmentClose? CommandDetachmentClose { get; init; }
}

public sealed partial class Episode
{
    private readonly Dictionary<(string Author, string Id), CommandReserveAllocationResult> commandReserveOperations = [];

    private string? SendCommandReserveAllocationChange(string author, CommandReserveAllocationChange change)
    {
        if (!Scenario.CommandModel || string.IsNullOrWhiteSpace(change.Id) || string.IsNullOrWhiteSpace(change.Warehouse) ||
            string.IsNullOrWhiteSpace(change.Item) || string.IsNullOrWhiteSpace(change.Commander) || change.Quantity < 0 ||
            change.ExpectedRevision < 1 || !CommandHeadquarters(author, Actor(author).Side) ||
            !CommandLeader(change.Commander, Actor(author).Side) || !CommandActorActive(change.Commander))
            return "Проверьте штаб, ресурс, получателя, количество и редакцию закрепления";
        var mail = Scenario.Mail;
        return delivery.Send(author, change.Warehouse, new() { CommandReserveAllocationChange = change },
            mail.MessageBytes, mail.LifetimeUs, confirm: true) != null ? null : "Изменение резерва не отправлено";
    }

    private DeliveryResult ReceiveCommandReserveAllocation(Message message, string recipient)
    {
        if (message.Body.CommandReserveAllocationResult is { } report)
        {
            if (recipient != report.Author && recipient != report.Change.Commander || message.Sender != report.Change.Warehouse)
                return new();
            if (report.Balance is { } balance && CommandLeader(balance.Commander, Actor(recipient).Side))
                LearnCommandReserve(recipient, balance);
            journal.Add(NowUs, "command-reserve-result", message.Sender,
                $"{report.Change.Id} · {report.Reason}", message.Id, recipient);
            return new();
        }
        var change = message.Body.CommandReserveAllocationChange!;
        var key = (message.Sender, change.Id);
        CommandReserveAllocationResult result;
        if (commandReserveOperations.TryGetValue(key, out var prior))
            result = prior.Change == change ? prior : new(message.Sender, change, false, "Номер изменения занят другим содержанием", NowUs);
        else
        {
            var item = Scenario.Stock.SingleOrDefault(i => i.Id == change.Item && i.Warehouse == recipient);
            string? side = Scenario.Boards.FirstOrDefault(b => b.Address == recipient)?.Side;
            var old = commandReserves.GetValueOrDefault((change.Item, change.Commander)) ?? new(change.Item, change.Commander, 0);
            string? problem = recipient != change.Warehouse || item == null || side == null ||
                !CommandHeadquarters(message.Sender, side) || !CommandLeader(change.Commander, side) ||
                !CommandActorActive(change.Commander) || change.Quantity < 0 || change.ExpectedRevision < 1
                ? "Нет права на такое закрепление резерва"
                : !Allowed(new(message.Sender, PermissionKind.IssueStock, recipient, Scope: item!.Scope))
                    ? "Нет действующего права распоряжаться этим складским запасом"
                : old.Revision != change.ExpectedRevision ? "Редакция закрепления резерва изменилась" : null;
            if (problem == null)
            {
                int free = stock.Inventory.Balances.Single(b => b.Item.Id == change.Item).Free;
                int others = commandReserves.Values.Where(a => a.Item == change.Item && a.Commander != change.Commander).Sum(AllocationFree);
                if (change.Quantity > free - others) problem = "Недостаточно свободного незакреплённого остатка";
            }
            CommandReserveBalance? balance = null;
            if (problem == null)
            {
                int committed = AllocationUsed(old);
                var next = old with { Quantity = checked(committed + change.Quantity), Revision = checked(old.Revision + 1) };
                commandReserves[(next.Item, next.Commander)] = next;
                balance = new(next.Item, next.Commander, next.Quantity, change.Quantity, NowUs, next.Revision);
            }
            result = new(message.Sender, change, problem == null,
                problem ?? "Незадействованный резерв закреплён; существующие поставки не изменены", NowUs, balance);
            commandReserveOperations.Add(key, result);
            journal.Add(NowUs, "command-reserve", recipient, $"{change.Id} · {change.Item} → {change.Commander} · {result.Reason}", message.Id);
        }
        var mail = Scenario.Mail;
        foreach (string receiver in new[] { message.Sender, change.Commander }.Distinct())
            delivery.Send(recipient, receiver, new() { CommandReserveAllocationResult = result }, mail.MessageBytes, mail.LifetimeUs);
        return new(new(message.Id, result.Accepted, result.Reason, NowUs));
    }

    private void LearnCommandReserve(string recipient, CommandReserveBalance balance)
    {
        var known = commandKnownReserves[recipient];
        var key = (balance.Item, balance.Commander);
        if (!known.TryGetValue(key, out var old) || balance.Revision > old.Revision ||
            balance.Revision == old.Revision && balance.ObservedUs >= old.ObservedUs) known[key] = balance;
    }

    private string? SendCommandDetachmentClose(string author, CommandDetachmentClose close)
    {
        if (!Scenario.CommandModel || string.IsNullOrWhiteSpace(close.Recipient) || !actors.TryGetValue(close.Recipient, out var actor) ||
            actor.Role != ActorRole.Leader || !CommandHeadquarters(author, actor.Side) || close.ExpectedRevision < 1)
            return "Выберите подчинённого лейтенанта и редакцию его организации";
        return SendCommandOrganization(author, close.Recipient, new() { CommandDetachmentClose = close });
    }

    private DeliveryResult ReceiveCommandDetachmentClose(Message message, string recipient)
    {
        var close = message.Body.CommandDetachmentClose!;
        var actor = Actor(recipient);
        var brief = KnowledgeOf(recipient).CommandBrief;
        string? reason = close.Recipient != recipient || actor.Role != ActorRole.Leader ||
            !CommandHeadquarters(message.Sender, actor.Side) || brief.Superior != message.Sender ? "Нет права расформировать этот отряд"
            : !brief.CommandActive ? null
            : brief.CommandRevision != close.ExpectedRevision ? "Редакция организации отряда изменилась"
            : actors.Keys.Any(a => CommandParent(a) == recipient) || commandVehicles.Values.Any(v => v.Commander == recipient)
                ? "У отряда остаются операторы или техника; дождитесь фактической передачи"
            : commandReserves.Values.Any(r => r.Commander == recipient && AllocationFree(r) > 0)
                ? "У отряда остаётся незадействованный резерв; дождитесь его освобождения на складе"
            : stock.Requests.Any(r => (r.Order.CommandOwner ?? r.Author) == recipient &&
                r.Stage is not (StockStage.Cancelled or StockStage.Returned or StockStage.Used) &&
                !(r.Stage == StockStage.Ready && Scenario.Stock.Single(i => i.Id == r.Order.Item).Kind == StockKind.Equipment &&
                    commandVehicles[r.Order.Item].Commander != recipient))
                ? "У отряда остаётся поставка или выданный груз; завершите передачу или возврат" : null;
        if (reason == null && brief.CommandActive)
        {
            KnowledgeOf(recipient).CloseCommandDetachment();
            controls.CloseCommandActor(recipient);
            var current = KnowledgeOf(recipient).CommandBrief;
            var member = new CommandMember(recipient, current.Superior, current.Division, current.CommandRevision, false);
            commandKnownMembers[recipient][recipient] = member;
            SendCommandOrganizationNotice(recipient, message.Sender, new(Member: member));
        }
        journal.Add(NowUs, "command-detachment-close", message.Sender,
            $"{recipient} · {reason ?? "отряд расформирован; новые решения и права отключены"}", message.Id, recipient);
        if (reason != null)
        {
            var mail = Scenario.Mail;
            delivery.Send(recipient, message.Sender, new(Text: "Расформирование не завершено: " + reason), mail.MessageBytes, mail.LifetimeUs);
        }
        return new(new(message.Id, reason == null, reason ?? "Отряд расформирован", NowUs));
    }
}
