using System.Collections.Immutable;
using System.Text.Json.Serialization;

namespace Nrtk;

internal sealed class Delivery(Scenario scenario, Transport transport, Journal journal,
    Func<long> nowUs, Func<string, string?> node, Func<Message, string, DeliveryResult?> apply,
    Action<Message, string, DeliveryResult> respond, Func<string, string, TerminalState?>? station = null)
{
    // Only live sender waits participate in scheduling. Endpoint outcomes survive the whole episode.
    internal sealed record Pending(Message Message, int Attempt, Dictionary<string, long> RetryAt);
    internal sealed record Receipt(Message Message, string Recipient, long ReceivedUs,
        DeliveryResult Result, long? ConfirmedUs = null, bool ReplyDelivered = false);
    internal sealed record State(uint[] Sequences, Pending[] Waiting, Receipt[] Received, string[] Blocked,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] Dictionary<string, long>? LatestStock = null);

    private readonly MailProfile profile = scenario.Mail;
    private readonly Dictionary<string, ActorProfile> actors = scenario.Actors.ToDictionary(a => a.Actor);
    private readonly Dictionary<string, MailGroup> groups = scenario.Groups.ToDictionary(g => g.Name);
    private readonly HashSet<string> blocked = [.. scenario.Actors.Where(a => !a.ReceiveMail).Select(a => a.Actor)];
    private readonly SortedDictionary<long, Pending> waiting = [];
    private readonly Dictionary<long, Receipt[]> received = [];
    private readonly Dictionary<string, long> latestStock = [];
    // Slot zero is reserved for automatic confirmations, which must not advance any actor's counter.
    private readonly Dictionary<string, int> slots = scenario.Actors.Select(a => a.Actor)
        .Concat(scenario.Vehicles.Select(a => a.Vehicle)).Concat(scenario.Boards.Select(b => b.Address))
        .Select((name, index) => (name, slot: index + 1)).ToDictionary(p => p.name, p => p.slot);
    private readonly uint[] sequences = new uint[1 + scenario.Actors.Length + scenario.Vehicles.Length + scenario.Boards.Length];
    private long reserved;

    public static void Validate(Scenario scenario)
    {
        var p = scenario.Mail;
        long limit = long.MaxValue - scenario.DurationUs;
        if (p.MessageBytes <= 0 || p.AckBytes <= 0 || p.MaxPending <= 0 ||
            p.LifetimeUs <= 0 || p.AckLifetimeUs <= 0 || p.RetryUs <= 0 ||
            p.LifetimeUs > limit || p.AckLifetimeUs > limit || p.RetryUs > limit)
            throw new InvalidDataException("Проверьте объёмы, сроки, повторы и предел ожиданий подтверждения.");
        var names = scenario.Actors.Select(a => a.Actor).ToHashSet();
        var addresses = new HashSet<string>(names);
        foreach (var group in scenario.Groups)
            if (group == null || string.IsNullOrWhiteSpace(group.Name) || !addresses.Add(group.Name) ||
                scenario.Vehicles.Any(a => a.Vehicle == group.Name) || group.Members.Length == 0 ||
                group.Members.Any(m => !names.Contains(m)) || group.Members.Distinct().Count() != group.Members.Length)
                throw new InvalidDataException("Проверьте имена групп и состав адресатов.");
        foreach (var actor in scenario.Actors)
            if (actor.Addresses.Any(a => a == null || !addresses.Contains(a.Address)) ||
                actor.Addresses.DistinctBy(a => a.Address).Count() != actor.Addresses.Length)
                throw new InvalidDataException($"Проверьте адресную книгу актора «{actor.Actor}».");
    }

    private readonly Dictionary<string, ImmutableArray<MailAddress>> addresses = scenario.Actors.ToDictionary(
        a => a.Actor, a => a.Addresses.Select(d => d with { Group = scenario.Groups.Any(g => g.Name == d.Address) }).ToImmutableArray());

    public ImmutableArray<MailAddress> Addresses(string actor) => addresses[actor];

    public FunctionKind? CommandFunction(string actor, string vehicle, ActionResult result) =>
        received.GetValueOrDefault(result.CommandId) is [{ Message.Body.Command: { } command } receipt] &&
        command.Actor == actor && command.Vehicle == vehicle && receipt.Result.Action == result
            ? command.Function : null;

    public OperatorExecutionRef? CommandExecution(string actor,string vehicle,ActionResult result) =>
        received.GetValueOrDefault(result.CommandId) is [{ Message.Body.Command: { } command } receipt] &&
        command.Actor == actor && command.Vehicle == vehicle && receipt.Result.Action == result
            ? command.OperatorExecution : null;

    public void SetReceiveMail(string actor, bool permitted)
    {
        if (!actors.ContainsKey(actor)) throw new ArgumentException("Неизвестный адресат.");
        if (permitted) blocked.Remove(actor);
        else blocked.Add(actor);
    }

    private long Allocate(int slot) => ((long)slot << 32) | checked(++sequences[slot]);

    public long NextId(string sender) => reserved = Allocate(slots[sender]);

    public bool IsLatestStock(string actor, long operationId) =>
        latestStock.TryGetValue(actor, out long latest) && latest == operationId;

    public IEnumerable<OperatorOrderReport> OperatorConfirmations(string actor)
    {
        foreach (var receipt in received.Values.SelectMany(rows => rows))
            if (receipt.Message.Sender == actor && receipt.ConfirmedUs is long confirmed &&
                receipt.Message.Body.OperatorOrder is { } packet)
                yield return new(actor,packet.Order.Recipient,packet.Order.Id,packet.Order.Revision,packet.Sequence,
                    OperatorOrderStage.Delivered,confirmed,null,"Получено транспортное подтверждение доставки",confirmed);
    }

    public long? SendMail(string sender, string address, string text, Contact? forwarded = null, bool confirm = false)
        => SubmitMail(sender, address, text, forwarded, confirm).Number;

    public MailSubmission SubmitMail(string sender, string address, string text, Contact? forwarded = null, bool confirm = false)
    {
        if (!actors.TryGetValue(sender, out var actor) ||
            !actor.Addresses.Any(a => a.Address == address && a.CanSend) ||
            string.IsNullOrWhiteSpace(text) && forwarded == null)
            return new(null);
        ImmutableArray<string> recipients = groups.TryGetValue(address, out var group) ? [.. group.Members] : [address];
        return Submit(sender, recipients, new(Text: text, Forwarded: forwarded), profile.MessageBytes,
            profile.LifetimeUs, confirm, null, false);
    }

    public long? Send(string sender, string recipient, MessageContent body, int bytes, long lifetimeUs,
        bool confirm = false, string? replaceKey = null, bool local = false) =>
        Submit(sender, [recipient], body, bytes, lifetimeUs, confirm, replaceKey, local).Number;

    private bool OnSameVehicle(string sender, string recipient) =>
        actors.TryGetValue(sender, out var a) && a.Local &&
        actors.TryGetValue(recipient, out var b) && b.Local && a.Vehicle == b.Vehicle;

    internal bool Remote(string sender, string recipient) =>
        !OnSameVehicle(sender, recipient) && station?.Invoke(sender, recipient) == null;

    private bool NeedsAck(Message message, string recipient) =>
        message.RetryUs != null && Remote(message.Sender, recipient);

    private MailSubmission Submit(string sender, ImmutableArray<string> recipients, MessageContent body,
        int bytes, long lifetimeUs, bool confirm, string? replaceKey, bool local)
    {
        long now = nowUs();
        if (bytes <= 0 || lifetimeUs <= 0 || confirm && (replaceKey != null || body.Reading != null || body.Ack != null))
            throw new ArgumentException("Недопустимые объём, срок или подтверждение сообщения.");
        if (body.Command is { } command && (command.Actor != sender || command.Vehicle != recipients.Single() ||
            command.Id != reserved || command.Id >> 32 != slots[sender]))
        {
            journal.Add(now, "conflict", sender, "Неверный номер или адрес команды", command.Id, sender);
            return new(null);
        }
        long id = body.Command?.Id ?? Allocate(body.Ack == null ? slots[sender] : 0);
        reserved = 0;
        // Local replies can arrive inside Send. Even a rejected send supersedes older replies.
        if (body.Stock != null || body.StockQuery != null) latestStock[sender] = id;
        // Freeze the whole group in one operation. Only off-board copies compete for the sender's queue.
        var remote = local ? ImmutableArray<string>.Empty : recipients.RemoveAll(a => !Remote(sender, a));
        var message = new Message(id, sender, recipients, now, checked(now + lifetimeUs), bytes,
            body, confirm && !remote.IsEmpty ? profile.RetryUs : null, replaceKey);
        if (body.Task is { } task)
            journal.Add(now, "task-request", sender,
                $"Запрос №{Message.Number(id)} · задача «{task.Id}» → {task.Recipient}", id, sender);
        else if (body.Handover != null || body.PermissionChange != null)
            journal.Add(now, "control-request", sender,
                $"Распоряжение №{Message.Number(id)} → {recipients.Single()}", id, sender);
        int localAdmitted = 0;
        if (remote.Length < recipients.Length)
        {
            if (body.Command != null)
                journal.Add(now, "local", sender, $"Команда №{Message.Number(id)} передана на борту {recipients.Single()}", id);
            foreach (string address in recipients)
                if (local || OnSameVehicle(sender, address) || station?.Invoke(sender, address) == TerminalState.Ready)
                {
                    localAdmitted++;
                    Receive(message, address);
                }
            if (remote.IsEmpty) return new(localAdmitted > 0 ? id : null, localAdmitted > 0 && localAdmitted < recipients.Length);
        }
        if (confirm && waiting.Values.Count(w => w.Message.Sender == sender && w.Message.DeadlineUs > now) >= profile.MaxPending)
        {
            journal.Add(now, "overflow", sender, "Достигнут предел ожиданий подтверждения", body.Command?.Id, sender);
            return new(localAdmitted > 0 ? id : null, localAdmitted > 0);
        }
        // A source waiting for a route owns queue space. An overflow owns neither space nor a retry.
        var accepted = Transmit(message, 1, remote);
        if (accepted.Length == 0) return new(localAdmitted > 0 ? id : null, localAdmitted > 0);
        if (confirm)
            waiting.Add(id, new(message, 1, accepted.ToDictionary(a => a, _ => long.MaxValue)));
        return new(id, accepted.Length + localAdmitted < recipients.Length);
    }

    public MailEvidence SenderMailEvidence(string sender, long number)
    {
        if (!slots.TryGetValue(sender, out int slot) || number <= 0 || number > uint.MaxValue)
            return new(false, false, false, false);
        long id = ((long)slot << 32) | number;
        var local = transport.SenderMailState(sender, id);
        var receipts = received.GetValueOrDefault(id) ?? [];
        bool mail = receipts.Length > 0 && receipts[0].Message.Sender == sender &&
            (receipts[0].Message.Body.Text != null || receipts[0].Message.Body.Forwarded != null);
        return new(local.Queued, local.Sending,
            mail && receipts.Any(r => !Remote(sender, r.Recipient)),
            mail && receipts.Any(r => r.ConfirmedUs != null));
    }

    private string[] Transmit(Message message, int attempt, IEnumerable<string> addresses)
    {
        if (node(message.Sender) is not { } origin) return [];
        // A known recipient without a bound terminal waits in the same queue as any other missing route.
        return transport.TrySend(message, attempt, origin, [.. addresses.Select(a => new Endpoint(a, node(a)))]);
    }

    // A queued or active first hop has no timer. Transport releases it on completion or interruption.
    private void Retry(Pending pending, long now)
    {
        var message = pending.Message;
        var due = pending.RetryAt.Where(p => p.Value <= now).Select(p => p.Key).ToArray();
        if (due.Length == 0) return;
        int attempt = checked(pending.Attempt + 1);
        waiting[message.Id] = pending with { Attempt = attempt };
        foreach (string address in due) pending.RetryAt[address] = checked(now + message.RetryUs!.Value);
        foreach (string address in Transmit(message, attempt, due)) pending.RetryAt[address] = long.MaxValue;
    }

    public void Completed(Message message, string address)
    {
        if (waiting.TryGetValue(message.Id, out var pending) && pending.RetryAt.ContainsKey(address))
            pending.RetryAt[address] = checked(nowUs() + message.RetryUs!.Value);
    }

    public long NextUs
    {
        get
        {
            if (waiting.Count == 0) return long.MaxValue;
            long next = long.MaxValue;
            foreach (var pending in waiting.Values)
            {
                next = Math.Min(next, pending.Message.DeadlineUs);
                foreach (long at in pending.RetryAt.Values) next = Math.Min(next, at);
            }
            return next;
        }
    }

    public void Advance()
    {
        long now = nowUs();
        if (NextUs > now) return;
        foreach (var pending in waiting.Values.ToArray())
        {
            var message = pending.Message;
            if (now < message.DeadlineUs) Retry(pending, now);
            else
            {
                waiting.Remove(message.Id);
                journal.Add(now, "unconfirmed", message.Sender, $"№{Message.Number(message.Id)} · ожидание подтверждения истекло",
                    message.Body.Command?.Id, message.Sender);
            }
        }
    }

    public void Receive(Message message, string address)
    {
        long now = nowUs();
        if (now >= message.DeadlineUs || !message.Recipients.Contains(address)) return;
        if (received.TryGetValue(message.Id, out var receipts) && receipts[0].Message != message ||
            waiting.TryGetValue(message.Id, out var pending) && pending.Message != message)
        {
            journal.Add(now, "conflict", address, $"№{Message.Number(message.Id)} · изменённое содержание", message.Body.Command?.Id);
            return;
        }
        if (message.Body.Ack is long original)
        {
            Confirm(original, message.Sender, address, now);
            return;
        }
        if ((message.Body.Text != null || message.Body.Forwarded != null || message.Body.Task != null ||
            message.Body.OperatorOrder != null || message.Body.OperatorReport != null || message.Body.CommandReport != null ||
            message.Body.ReportRequest != null || message.Body.ReportResponse != null ||
            message.Body.CommandReparent != null || message.Body.CommandVehicleTransfer != null || message.Body.CommandOrganizationNotice != null ||
            message.Body.CommandReserveAllocationChange != null || message.Body.CommandReserveAllocationResult != null || message.Body.CommandDetachmentClose != null ||
            message.Body.ReinforcementRequest != null || message.Body.ReinforcementDecision != null || message.Body.ReinforcementReport != null) && blocked.Contains(address)) return;
        var result = receipts == null ? null : Array.Find(receipts, r => r.Recipient == address)?.Result;
        if (result == null)
        {
            result = apply(message, address);
            if (result == null) return;
            // Streams, reads and service responses do not retain an episode's worth of snapshots.
            if (message.RetryUs != null || message.Body.Stock != null || message.Body.Edit != null ||
                message.Body.Command != null || message.Body.Text != null || message.Body.Forwarded != null || message.Body.Task != null ||
                message.Body.Handover != null || message.Body.PermissionChange != null || message.Body.OperatorOrder != null ||
                message.Body.OperatorReport != null || message.Body.CommandReparent != null || message.Body.CommandVehicleTransfer != null ||
                message.Body.ReinforcementRequest != null || message.Body.ReinforcementDecision != null)
            {
                var receipt = new Receipt(message, address, now, result);
                received[message.Id] = receipts == null ? [receipt] : [.. receipts, receipt];
            }
        }
        if (NeedsAck(message, address))
            Send(address, message.Sender, new(Ack: message.Id), profile.AckBytes, profile.AckLifetimeUs);
        respond(message, address, result);
    }

    // The ACK and the edit result travel independently. Repeated results have
    // different message IDs but refer to the same single-recipient operation.
    public bool AcceptReply(string service, string actor, BoardReply reply)
    {
        if (!received.TryGetValue(reply.OperationId, out var receipts) || receipts.Length != 1) return false;
        var receipt = receipts[0];
        if (receipt.ReplyDelivered || receipt.Recipient != service || receipt.Message.Sender != actor ||
            receipt.Result.Reply != reply) return false;
        receipts[0] = receipt with { ReplyDelivered = true };
        return true;
    }

    private void Confirm(long id, string sender, string recipient, long now)
    {
        // A late receipt can still be reported. It never restarts a wait or admits an expired command.
        if (!received.TryGetValue(id, out var receipts)) return;
        int index = Array.FindIndex(receipts, r => r.Recipient == sender);
        if (index < 0 || receipts[index] is not { ConfirmedUs: null } receipt ||
            receipt.Message.Sender != recipient || !NeedsAck(receipt.Message, sender)) return;
        receipts[index] = receipt with { ConfirmedUs = now };
        if (waiting.TryGetValue(id, out var pending))
        {
            pending.RetryAt.Remove(sender);
            if (pending.RetryAt.Count == 0) waiting.Remove(id);
            transport.CancelWaiting(id, sender);
        }
        string from = actors.TryGetValue(recipient, out var actor) && actor.Addresses.Any(a => a.Address == sender)
            ? $" · {sender}" : "";
        journal.Add(now, "ack", recipient, $"№{Message.Number(id)} · получено адресатом{from}", receipt.Message.Body.Command?.Id, recipient);
    }

    public IEnumerable<Pending> PendingAcks => waiting.Values;

    public State Capture() => new([.. sequences],
        [.. waiting.Values.Select(p => p with { RetryAt = new(p.RetryAt) })],
        [.. received.Values.SelectMany(r => r)], [.. blocked.Order(StringComparer.Ordinal)],
        latestStock.Count == 0 ? null : new(latestStock));

    public void Restore(State state)
    {
        long now = nowUs();
        if (state.Sequences.Length != sequences.Length)
            throw new InvalidDataException("Число счётчиков не соответствует составу отправителей.");
        state.Sequences.CopyTo(sequences, 0);
        reserved = 0;
        blocked.Clear();
        received.Clear();
        waiting.Clear();
        if (state.Blocked.Any(a => !actors.ContainsKey(a) || !blocked.Add(a)))
            throw new InvalidDataException("Повреждены адреса или номер сообщения.");
        bool ValidId(string sender, long id) => slots.TryGetValue(sender, out int slot) && id >> 32 == slot &&
            Message.Number(id) > 0 && Message.Number(id) <= sequences[slot];
        bool Valid(Message m) => ValidId(m.Sender, m.Id) &&
            m.CreatedUs >= 0 && m.CreatedUs <= now &&
            m.CreatedUs < m.DeadlineUs && m.Bytes > 0 && (m.RetryUs == null || m.RetryUs == profile.RetryUs) && !m.Recipients.IsDefaultOrEmpty &&
            (m.Body.Command is not { } c || c.Id == m.Id && c.Actor == m.Sender &&
                m.Recipients.Length == 1 && m.Recipients[0] == c.Vehicle);
        foreach (var p in state.Waiting)
        {
            if (!Valid(p.Message) || p.Message.DeadlineUs <= now ||
                p.Attempt < 1 || p.RetryAt.Count == 0 ||
                p.RetryAt.Any(a => a.Value <= now || !p.Message.Recipients.Contains(a.Key) || !NeedsAck(p.Message, a.Key)) ||
                !waiting.TryAdd(p.Message.Id, p with { RetryAt = new(p.RetryAt) }))
                throw new InvalidDataException("Повреждены ожидания подтверждений.");
        }
        if (waiting.Values.GroupBy(w => w.Message.Sender).Any(g => g.Count() > profile.MaxPending))
            throw new InvalidDataException("Превышен предел ожиданий подтверждения.");
        foreach (var receipt in state.Received)
        {
            var m = receipt.Message;
            bool needsAck = NeedsAck(m, receipt.Recipient);
            if (!Valid(m) || !m.Recipients.Contains(receipt.Recipient) || receipt.ReceivedUs < m.CreatedUs ||
                receipt.ReceivedUs > now || receipt.ReceivedUs >= m.DeadlineUs ||
                !needsAck && receipt.ConfirmedUs != null ||
                receipt.ConfirmedUs < receipt.ReceivedUs || receipt.ConfirmedUs > now ||
                receipt.Result.Action is { } action && action.CommandId != m.Id ||
                receipt.Result.Reply is { } reply && reply.OperationId != m.Id ||
                receipt.ReplyDelivered && receipt.Result.Reply == null ||
                waiting.TryGetValue(m.Id, out var p) && (p.Message != m ||
                    p.RetryAt.ContainsKey(receipt.Recipient) != (needsAck && receipt.ConfirmedUs == null)) ||
                received.TryGetValue(m.Id, out var previous) &&
                    (previous[0].Message != m || previous.Any(r => r.Recipient == receipt.Recipient)))
                throw new InvalidDataException("Повреждён результат получения сообщения.");
            received[m.Id] = previous == null ? [receipt] : [.. previous, receipt];
        }
        latestStock.Clear();
        if (state.LatestStock == null)
        {
            // Earlier saves can prove the latest stock request only back to the first gap.
            // An absent message could be a failed send that superseded the earlier one.
            foreach (string actor in actors.Keys)
            {
                int slot = slots[actor];
                long id = ((long)slot << 32) | sequences[slot];
                while ((received.GetValueOrDefault(id)?[0].Message ?? waiting.GetValueOrDefault(id)?.Message) is { } m)
                {
                    if (m.Body.Stock != null || m.Body.StockQuery != null)
                    {
                        latestStock.Add(actor, id);
                        break;
                    }
                    id--;
                }
            }
            return;
        }
        foreach (var (actor, id) in state.LatestStock)
        {
            if (!actors.ContainsKey(actor) || !ValidId(actor, id))
                throw new InvalidDataException("Повреждён номер последнего обращения на склад.");
            latestStock.Add(actor, id);
        }
        foreach (var m in state.Waiting.Select(p => p.Message).Concat(state.Received.Select(r => r.Message)))
        {
            bool stock = m.Body.Stock != null || m.Body.StockQuery != null;
            if (latestStock.TryGetValue(m.Sender, out long last) && (stock ? last < m.Id : last == m.Id))
                throw new InvalidDataException("Последнее обращение на склад не соответствует сообщениям.");
        }
    }
}
