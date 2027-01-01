using System.Collections.Immutable;

namespace Nrtk;

public sealed record ReportReceipt(string Actor, long ReceivedUs);
public sealed record CommandFact(string Kind, string Detail, long? CommandId = null, TaskOrder? Task = null,
    OperatorOrderRecord? OperatorOrder = null, OperatorOrderReport? OperatorStatus = null);

// The identity belongs to the measurement, not its transport copies. A hop
// appends a receipt; it never changes the time or accuracy of the source.
public sealed record CommandReport(string Id, string Kind, string Source, long Sequence, long SampleUs,
    ImmutableArray<ReportReceipt> Receipts, Telemetry? Telemetry = null,
    ObservationSlice? Observation = null, CommandFact? Fact = null,
    Contact? LastContact = null, long? LastContactReceivedUs = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    bool? CarryingFlag = null)
{
    public bool Equals(CommandReport? other) => other != null && Id == other.Id && Kind == other.Kind &&
        Source == other.Source && Sequence == other.Sequence && SampleUs == other.SampleUs &&
        Telemetry == other.Telemetry && Observation == other.Observation && Fact == other.Fact &&
        LastContact == other.LastContact && LastContactReceivedUs == other.LastContactReceivedUs && CarryingFlag == other.CarryingFlag &&
        Receipts.SequenceEqual(other.Receipts);
    public override int GetHashCode() => HashCode.Combine(Id, Kind, Source, Sequence, SampleUs);
}

public sealed partial record MessageContent { public CommandReport? CommandReport { get; init; } }

public sealed partial class Episode
{
    private void PublishCommandTelemetry(string recipient, Telemetry state)
    {
        if (!Scenario.CommandModel) return;
        if (state.LastResult is { } result) state = state with { LastResult = result with { CommandId = Message.Number(result.CommandId) } };
        // Preserve only the receiver's sampled own-machine cue.
        bool ownCue = Scenario.Contest?.Kind == BattleKind.Flag && OwnFlagCueAllowed(recipient, state.Vehicle);
        PublishCommandReport(recipient, new($"telemetry:{state.Vehicle}:{state.Sequence}", "telemetry",
            state.Vehicle, state.Sequence, state.SampleUs, [new(recipient, NowUs)], state,
            CarryingFlag: ownCue ? state.CarryingFlag : null));
    }

    private void PublishCommandObservation(string recipient, ObservationSlice slice)
    {
        if (!Scenario.CommandModel) return;
        var known = KnowledgeOf(recipient).View(NowUs).Streams.FirstOrDefault(s => s.Slice.Source == slice.Source);
        PublishCommandReport(recipient, new($"observation:{slice.Source}:{slice.Sequence}", "observation",
            slice.Source, slice.Sequence, slice.SampleUs, [new(recipient, NowUs)], Observation: slice,
            LastContact: known?.LastContact, LastContactReceivedUs: known?.ContactReceivedUs));
    }

    private void PublishCommandReport(string recipient, CommandReport report)
    {
        journal.Add(NowUs, "command-report", report.Source,
            $"{report.Kind} · №{report.Sequence} · измерено {report.SampleUs} мкс" +
            (report.CarryingFlag is bool carrying ? $" · свой статус флага: {(carrying ? "несёт" : "не несёт")}" : ""),
            audience: recipient, report: report);
    }

    private void PublishCommandOperatorOrder(OperatorOrderRecord record)
    {
        if (!Scenario.CommandModel) return;
        string actor = record.Order.Recipient;
        int position = journal.For(actor).Count;
        var visible = record with { MessageId = Message.Number(record.MessageId) };
        PublishCommandReport(actor, new($"order:{actor}:{position}", "operator-order-status", actor, position,
            record.UpdatedUs, [new(actor, NowUs)], Fact: new("operator-order-status",
                $"{record.Order.Id} · редакция {record.Order.Revision} · {record.Stage} · {record.Reason}",
                visible.MessageId, OperatorOrder: visible)));
    }

    private void PublishCommandOperatorStatus(string actor, OperatorOrderReport report)
    {
        if (!Scenario.CommandModel) return;
        int position = journal.For(actor).Count;
        PublishCommandReport(actor, new($"order-report:{actor}:{position}", "operator-order-report", report.Recipient, position,
            report.AtUs, [new(actor, NowUs)], Fact: new("operator-order-report",
                $"{report.Id} · редакция {report.Revision} · {report.Stage} · {report.Reason}", OperatorStatus: report)));
    }

    private static bool FlagChanged(CommandReport? previous, CommandReport current) =>
        current.CarryingFlag is bool carrying && previous?.CarryingFlag != carrying &&
        (carrying || previous?.CarryingFlag == true);

    private static bool RedundantTelemetry(CommandIntel state, CommandReport report) =>
        report.Telemetry != null && report.CarryingFlag == null && OtherTelemetry(state, report)?.Sequence >= report.Sequence;

    // When the issuer is the immediate superior, the confirmed operator
    // reply already travels over this edge. Attach only the matching update.
    private CommandReport? OperatorReceipt(OperatorOrderReport reply)
    {
        if (!Scenario.CommandModel || CommandParent(reply.Recipient) != reply.Sender) return null;
        var update = Intelligence(reply.Recipient).Latest.GetValueOrDefault(OrderKey(reply.Recipient, reply.Id));
        return update?.Fact?.OperatorOrder is { } order && order.Sender == reply.Sender &&
            order.Order.Revision == reply.Revision && order.Sequence == reply.Sequence &&
            order.StatusVersion == reply.StatusVersion && order.Stage == reply.Stage ? update : null;
    }

    private void ObserveCommandEntry(Entry entry)
    {
        if (!Scenario.CommandModel || entry.Audience is not { } recipient || !actors.ContainsKey(recipient)) return;
        entry = journal.For(recipient)[^1];
        if (entry.Report is { } report)
        {
            var state = Intelligence(recipient);
            string key = ReportKey(report);
            var previous = state.Latest.GetValueOrDefault(key);
            // A duplicate route is not independent confirmation. Older reports
            // remain in the journal but cannot overwrite the current picture.
            bool changed = previous == null || report.Sequence > previous.Sequence;
            if (changed) state.Latest[key] = report;
            bool snapshot = report.Telemetry != null || report.Observation != null;
            if (previous?.Id == report.Id || snapshot && !changed) return;
            if (changed)
            {
                ReportTransitions(recipient, previous, report);
                ForwardOperatorEscortReport(recipient, report);
            }
            if (CommandParent(recipient) is { } parent && !report.Receipts.Any(r => r.Actor == parent))
            {
                if (report.Fact?.OperatorOrder is { } order && order.Order.Recipient == recipient && order.Sender == parent)
                    return; // Sent with the confirmed reply, including its original measurement time.
                if (RedundantTelemetry(state, report)) return;
                // Preserve a pickup/drop as an individual event. Ordinary updates
                // share a waiting slot per authorized stream at each hop.
                delivery.Send(recipient, parent, new() { CommandReport = report with { Telemetry = report.Telemetry?.ForPeer() } },
                    CommandReportBytes(report), Scenario.Mail.LifetimeUs,
                    replaceKey: snapshot && !FlagChanged(previous, report) ? "report:" + key : null);
            }
            return;
        }
        if (entry.Kind is "decision" or "command-knowledge" or "command-notifications" ||
            entry.Kind.StartsWith("event:", StringComparison.Ordinal)) return;
        QueueCommandEntry(recipient, entry);
        if (StructuralKnowledge(entry.Kind))
            journal.Add(NowUs, "command-knowledge", recipient, "Получено изменение личных вводных", audience: recipient, input: View(recipient));
        if (!Reportable(entry.Kind)) return;
        int position = journal.For(recipient).Count;
        PublishCommandReport(recipient, new($"fact:{recipient}:{position}", entry.Kind,
            entry.Source, position, entry.TimeUs, [new(recipient, NowUs)],
            Fact: new(entry.Kind, entry.Detail, entry.CommandId, entry.Task)));
    }

    private int CommandReportBytes(CommandReport report) => report switch
    {
        { Telemetry: not null } when machines.TryGetValue(report.Source, out var source) => source.Build.Radio.ReadingBytes,
        { Observation: not null } => Scenario.Live.Bytes,
        // These are short references to a numbered transmission, not its payload.
        { Kind: "ack" or "unconfirmed" or "operator-order-sent" } => Scenario.Mail.AckBytes,
        _ => Scenario.Mail.MessageBytes
    };

    private static bool StructuralKnowledge(string kind) => kind is "task" or "intervention" or "command-parent" or
        "assignment-notice" or "permission-notice" or "control-answer" or "stock-reply" or "board-reply" or
        "operator-order-sent" or "operator-order-admitted" or "operator-order-status" or "operator-order-report" or "operator-escort-report" or "reinforcement-report" or "mail" or "objective" or "command-organization-notice" or
        "command-reserve-result" or "command-detachment-close";

    private static bool Reportable(string kind) => kind is
        "task" or "task-received" or "control-answer" or "assignment-notice" or "permission-notice" or
        "stock-reply" or "mail" or "ack" or "unconfirmed" or "action-refused" or
        "operator-order-sent" or
        "command-request" or "command-allocation" or "command-resource" or "command-mission" or
        "command-parent" or "command-organization-notice" or "reinforcement-request" or "reinforcement-received" or "reinforcement-report" or
        "command-reserve-result" or "command-detachment-close";

    private DeliveryResult? ReceiveCommandReport(Message message, string recipient)
    {
        var report = message.Body.CommandReport!;
        // Check every actual edge at receipt. Reparenting in flight cannot
        // reveal a subordinate's report to its former commander.
        if (!Scenario.CommandModel || !actors.ContainsKey(message.Sender) ||
            !actors.ContainsKey(recipient) || CommandParent(message.Sender) != recipient ||
            actors[message.Sender].Side != actors[recipient].Side || report.Receipts.IsDefaultOrEmpty ||
            report.Receipts[^1].Actor != message.Sender || report.Receipts.Any(r => r.Actor == recipient) ||
            report.SampleUs < 0 || report.SampleUs > report.Receipts[0].ReceivedUs ||
            report.Receipts[^1].ReceivedUs > NowUs) return null;
        PublishCommandReport(recipient, report with { Receipts = report.Receipts.Add(new(recipient, NowUs)) });
        return new();
    }
}
