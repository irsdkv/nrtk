using System.Collections.Immutable;

namespace Nrtk;

// Evidence for one selected escort; controls and equipment are never included.
public sealed record OperatorEscortFix(string Source,long Sequence,long SampleUs,Point Position,double ErrorM,
    long? PositionUs,bool Carrying,ImmutableArray<ReportReceipt> Receipts)
{
    public bool Equals(OperatorEscortFix? other) => other != null && Source == other.Source && Sequence == other.Sequence &&
        SampleUs == other.SampleUs && Position == other.Position && ErrorM == other.ErrorM && PositionUs == other.PositionUs &&
        Carrying == other.Carrying && Receipts.SequenceEqual(other.Receipts);
    public override int GetHashCode() => HashCode.Combine(Source,Sequence,SampleUs,Position,PositionUs,Carrying);
}
public sealed record OperatorEscortKnowledge(string Actor,string Id,long Revision,OperatorEscortFix Fix);
public sealed record OperatorEscortReport(string Id,long Revision,OperatorEscortFix Fix);
public sealed partial record MessageContent { public OperatorEscortReport? OperatorEscort { get; init; } }
public sealed partial record ActorView { public ImmutableArray<OperatorEscortKnowledge> OperatorEscorts { get; init; } = []; }

public sealed partial class Episode
{
    private readonly Dictionary<(string Actor,string Id,long Revision),OperatorEscortKnowledge> operatorEscorts = [];

    private static OperatorEscortFix? EscortFix(CommandReport report) => report is
        { CarryingFlag: { } carrying,Telemetry: { } state } && report.Source == state.Vehicle
        ? new(report.Source,report.Sequence,report.SampleUs,state.Pose.Position,state.ErrorM,
            state.NavigationUs ?? (state.NavigationAvailable ? state.SampleUs : null),carrying,report.Receipts) : null;

    private OperatorEscortFix? KnownEscortFix(string actor,string target) =>
        View(actor).CommandReports.Where(r => r.Source == target && r.CarryingFlag != null && r.Telemetry != null)
            .MaxBy(r => r.Sequence) is { } report ? EscortFix(report) : null;

    private bool ValidEscortFix(OperatorEscortFix? fix,string sender,string target,long receivedUs) => fix != null &&
        fix.Source == target && fix.Sequence > 0 && fix.SampleUs >= 0 && fix.SampleUs <= receivedUs &&
        (fix.PositionUs == null || fix.PositionUs >= 0 && fix.PositionUs <= fix.SampleUs) &&
        double.IsFinite(fix.Position.X) && double.IsFinite(fix.Position.Y) && double.IsFinite(fix.ErrorM) && fix.ErrorM >= 0 &&
        !fix.Receipts.IsDefaultOrEmpty && fix.Receipts[^1].Actor == sender && fix.Receipts[0].ReceivedUs >= fix.SampleUs &&
        fix.Receipts[^1].ReceivedUs <= receivedUs && fix.Receipts.All(r => actors.ContainsKey(r.Actor) &&
            Actor(r.Actor).Side == Actor(sender).Side) && fix.Receipts.Zip(fix.Receipts.Skip(1)).All(p => p.First.ReceivedUs <= p.Second.ReceivedUs);

    private void RestoreOperatorEscorts(OperatorEscortKnowledge[]? saved,long at)
    {
        foreach (var known in saved ?? [])
        {
            var record = operatorOrders.FirstOrDefault(o => o.Order.Recipient == known.Actor && o.Order.Id == known.Id &&
                o.Order.Revision == known.Revision && !OperatorPrograms.Terminal(o.Stage));
            if (record?.Order.Program is not { Kind: OperatorProgramKind.EscortFlag,TargetVehicle: { } target } ||
                !ValidEscortFix(known.Fix,known.Actor,target,at) || known.Fix.Receipts.Length < 2 ||
                known.Fix.Receipts[^2].Actor != record.Sender || !operatorEscorts.TryAdd((known.Actor,known.Id,known.Revision),known))
                throw new InvalidDataException("Повреждены сведения выбранного сопровождения.");
        }
    }

    private void AcceptEscortFix(OperatorOrderRecord record,OperatorEscortFix fix)
    {
        var key = (record.Order.Recipient,record.Order.Id,record.Order.Revision);
        if (operatorEscorts.TryGetValue(key,out var previous) && previous.Fix.Sequence >= fix.Sequence) return;
        var delivered = fix with { Receipts = fix.Receipts.Add(new(record.Order.Recipient,NowUs)) };
        operatorEscorts[key] = new(record.Order.Recipient,record.Order.Id,record.Order.Revision,delivered);
        journal.Add(NowUs,"operator-escort-report",record.Order.Recipient,
            $"{record.Order.Id} · {fix.Source} · измерение {fix.SampleUs} мкс · " +
            (fix.Carrying ? "подбор подтверждён своей машиной" : "машина не подтверждает наличие флага"),
            audience:record.Order.Recipient,input:View(record.Order.Recipient));
    }

    // The sender uses its received report and sent intents, never the remote operator's live state.
    private void ForwardOperatorEscortReport(string sender,CommandReport report)
    {
        if (EscortFix(report) is not { } fix || !ValidEscortFix(fix,sender,fix.Source,NowUs)) return;
        foreach (var sent in operatorSent.Where(s => s.Sender == sender && s.MessageId != null)
            .GroupBy(s => (s.Packet.Order.Recipient,s.Packet.Order.Id)).Select(g => g.MaxBy(s => s.Packet.Order.Revision)!))
        {
            var order = sent.Packet.Order;
            if (order.Operation != OperatorOrderOperation.Issue || order.Program is not
                { Kind: OperatorProgramKind.EscortFlag,TargetVehicle: { } target } || target != fix.Source) continue;
            var last = operatorReports.Where(r => r.Sender == sender && r.Recipient == order.Recipient && r.Id == order.Id &&
                r.Revision == order.Revision && r.Stage is not (OperatorOrderStage.Sent or OperatorOrderStage.Delivered))
                .MaxBy(r => r.StatusVersion);
            if (last?.Stage is not (OperatorOrderStage.Accepted or OperatorOrderStage.Running)) continue;
            delivery.Send(sender,order.Recipient,new() { OperatorEscort = new(order.Id,order.Revision,fix) },
                Scenario.Live.Bytes,Scenario.Mail.LifetimeUs);
        }
    }

    private DeliveryResult? ReceiveOperatorEscort(Message message,string recipient)
    {
        var update = message.Body.OperatorEscort!;
        var record = operatorOrders.FirstOrDefault(o => o.Sender == message.Sender && o.Order.Recipient == recipient &&
            o.Order.Id == update.Id && o.Order.Revision == update.Revision && !OperatorPrograms.Terminal(o.Stage));
        if (record?.Order.Program is not { Kind: OperatorProgramKind.EscortFlag,TargetVehicle: { } target } ||
            !Allowed(new(message.Sender,PermissionKind.AssignTask,recipient)) ||
            !ValidEscortFix(update.Fix,message.Sender,target,message.CreatedUs)) return null;
        AcceptEscortFix(record,update.Fix);
        return new();
    }
}
