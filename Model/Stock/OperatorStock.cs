using System.Text.Json.Serialization;

namespace Nrtk;

public sealed partial record StockReport
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public StockRequest? Request { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public OperatorStockAuthority? OperatorAuthority { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? Accepted { get; init; }
}

internal sealed partial class Stock
{
    private bool ValidRequestOrigin(StockRequest request, StockItem item)
    {
        string authorizer = request.OperatorAuthority?.Commander ?? request.Author;
        return scenario.Permissions.Any(p => p.Key == new PermissionKey(authorizer, PermissionKind.IssueStock,
                item.Warehouse, Scope: item.Scope)) &&
            (request.OperatorAuthority == null || operatorStockAuthority != null &&
                operatorStockAuthority(request.Author, request.Order, request.OperatorAuthority, false) == null);
    }

    public StockRequest? OperatorReportFor(string actor, StockOrder order) =>
        Find(order.Key) is { OperatorAuthority: not null } request && request.Author == actor && request.Order == order
            ? request : null;

    public bool AcceptOperatorReport(string actor, string warehouse, StockRequest report)
    {
        if (report.OperatorAuthority == null || report.Author != actor || report.Order.Warehouse != warehouse ||
            Find(report.Order.Key) is not { } actual || actual.Author != actor || actual.Order != report.Order ||
            actual.OperatorAuthority != report.OperatorAuthority || report.ChangedUs < 0 || report.ChangedUs > actual.ChangedUs ||
            !items.TryGetValue(report.Order.Item, out var item) || !ValidRequestOrigin(report, item)) return false;
        var view = View(actor);
        var previous = view.Requests.FirstOrDefault(r => r.Order.Key == report.Order.Key);
        // A delayed stage remains a received fact but cannot replace newer work or custody.
        if (previous != null && (previous.ChangedUs > report.ChangedUs || previous.ReturnRevision > report.ReturnRevision ||
            (previous.Service?.Revision ?? 0) > (report.Service?.Revision ?? 0) || previous.ChangedUs == report.ChangedUs &&
            previous.ReturnRevision == report.ReturnRevision && (previous.Service?.Revision ?? 0) == (report.Service?.Revision ?? 0) &&
            ((int)previous.Stage > (int)report.Stage || previous.Remaining < report.Remaining))) return true;
        knowledge[actor] = view with { Requests = previous == null ? view.Requests.Add(report) : view.Requests.Replace(previous, report) };
        return true;
    }

    public void AnswerOperatorReport(string actor, string warehouse, StockRequest request, string result)
    {
        var view = View(actor);
        if (!view.Requests.Contains(request)) return;
        if (view.Last is { } last && last.Warehouse == warehouse && last.Id == request.Order.Id)
            knowledge[actor] = view with { Last = last with { Answer = result, ReceivedUs = now() } };
    }
}

public sealed partial class Episode
{
    private void NotifyOperatorStock(StockRequest request)
    {
        string result = request.StageLabel(Scenario.Stock.Single(i => i.Id == request.Order.Item).Kind);
        if (request.Reason != null) result += " · " + request.Reason;
        var report = new StockReport(0, NowUs, request.Order.Id, result, null)
            { Request = request, OperatorAuthority = request.OperatorAuthority, Accepted = true };
        var mail = Scenario.Mail;
        delivery.Send(request.Order.Warehouse, request.Author, new() { StockReport = report },
            mail.MessageBytes, mail.LifetimeUs, confirm: true);
    }
}
