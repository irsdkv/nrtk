using System.Collections.Immutable;

namespace Nrtk;

public sealed record CommandReportRequest(string Recipient, string Id);
public sealed record CommandReportResponse(string Recipient, string Id, int Part, int Count, CommandReport? Report);
public sealed partial record ActorAction { public CommandReportRequest? CommandReportRequest { get; init; } }
public sealed partial record MessageContent
{
    public CommandReportRequest? ReportRequest { get; init; }
    public CommandReportResponse? ReportResponse { get; init; }
}
public sealed partial record DeliveryResult
{
    public ImmutableArray<CommandReportResponse> ReportResponses { get; init; } = [];
}

public sealed partial class Episode
{
    private string? SendCommandReportRequest(string actor, CommandReportRequest request)
    {
        if (!Scenario.CommandModel || string.IsNullOrWhiteSpace(request.Id) || request.Recipient == actor ||
            !actors.TryGetValue(request.Recipient, out var target) || target.Side != Actor(actor).Side ||
            !CommandAncestors(request.Recipient).Contains(actor) ||
            !delivery.Addresses(actor).Any(a => a.Address == request.Recipient && a.CanSend && !a.Group))
            return "Для запроса нужен номер и доступный личный адрес своей стороны";
        long? sent = delivery.Send(actor, request.Recipient, new() { ReportRequest = request },
            Scenario.Mail.MessageBytes, Scenario.Mail.LifetimeUs, confirm: true);
        journal.Add(NowUs, "report-request", actor,
            $"Запрос «{request.Id}» → {request.Recipient} · {(sent != null ? "отправлен" : "не отправлен")}",
            sent, actor);
        return sent == null ? "Запрос доклада не отправлен" : null;
    }

    private DeliveryResult? ReceiveCommandReportRequest(Message message, string recipient)
    {
        var request = message.Body.ReportRequest!;
        if (!Scenario.CommandModel || request.Recipient != recipient || string.IsNullOrWhiteSpace(request.Id) ||
            !actors.TryGetValue(message.Sender, out var sender) || sender.Side != Actor(recipient).Side ||
            !CommandAncestors(recipient).Contains(message.Sender)) return null;
        // This is a factual response from already received local knowledge.
        // It does not sample a vehicle, invoke a model or read the research world.
        var state = Intelligence(recipient);
        var reports = state.Latest.Values
            .Where(r => r.Telemetry != null || r.Observation != null || r.Fact != null)
            .Where(r => !RedundantTelemetry(state, r))
            .OrderBy(r => r.Kind, StringComparer.Ordinal).ThenBy(r => r.Source, StringComparer.Ordinal).ToArray();
        journal.Add(NowUs, "report-request-received", message.Sender,
            $"Получен запрос «{request.Id}» · известных сведений {reports.Length}", message.Id, recipient);
        int count = reports.Length;
        var responses = ImmutableArray.CreateBuilder<CommandReportResponse>();
        for (int i = 0; i < Math.Max(1, count); i++)
        {
            CommandReport? report = count == 0 ? null : reports[i] with { Telemetry = reports[i].Telemetry?.ForPeer() };
            responses.Add(new(message.Sender, request.Id, i, count, report));
        }
        return new() { ReportResponses = responses.ToImmutable() };
    }

    private void ReplyCommandReports(Message message, string recipient, DeliveryResult result)
    {
        if (message.Body.ReportRequest == null) return;
        // Delivery reuses this frozen result on a retry. Replaying it cannot
        // turn a transport repeat into a new measurement or a later snapshot.
        foreach (var response in result.ReportResponses)
        {
            // A repeated request packet can replace its own waiting copy only.
            // A separate request and its numbered parts remain independent.
            var sample = response.Report is { Telemetry: not null } or { Observation: not null };
            delivery.Send(recipient, message.Sender, new() { ReportResponse = response },
                sample ? CommandReportBytes(response.Report!) : Scenario.Mail.MessageBytes, Scenario.Mail.LifetimeUs,
                replaceKey: sample ? $"reply:{message.Id}:{response.Part}" : null);
        }
    }

    private DeliveryResult? ReceiveCommandReportResponse(Message message, string recipient)
    {
        var response = message.Body.ReportResponse!;
        if (!Scenario.CommandModel || response.Recipient != recipient || string.IsNullOrWhiteSpace(response.Id) ||
            !actors.TryGetValue(message.Sender, out var sender) || sender.Side != Actor(recipient).Side ||
            !CommandAncestors(message.Sender).Contains(recipient) ||
            response.Count < 0 || response.Part < 0 || response.Part >= Math.Max(1, response.Count) ||
            (response.Report == null) != (response.Count == 0)) return null;
        if (response.Report is { } report)
        {
            if (report.Receipts.IsDefaultOrEmpty || report.Receipts[^1].Actor != message.Sender ||
                report.SampleUs > report.Receipts[0].ReceivedUs || report.Receipts[^1].ReceivedUs > message.CreatedUs) return null;
            PublishCommandReport(recipient, report with { Receipts = report.Receipts.Add(new(recipient, NowUs)) });
        }
        journal.Add(NowUs, "report-response", message.Sender,
            $"Доклад «{response.Id}» · часть {response.Part + 1}/{Math.Max(1, response.Count)} · " +
            (response.Count == 0 ? "нет полученных сведений" : "получены последние известные сведения с исходным временем"),
            message.Id, recipient);
        return new();
    }
}
