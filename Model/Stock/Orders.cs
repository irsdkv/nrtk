namespace Nrtk;

public sealed partial record ActorAction { public StockOrder? Stock { get; init; } }
public sealed partial record ActorView { public StockView Stock { get; init; } = StockView.Empty; }

public sealed record StockReport(long OperationId, string Id, string Result, StockView? Ledger);
public sealed partial record MessageContent
{
    public StockOrder? Stock { get; init; }
    public StockReport? StockReport { get; init; }
}

internal sealed partial class Stock
{
    public StockView? ReportFor(string actor, StockOrder order) =>
        items.TryGetValue(order.Item, out var item) && order.Warehouse == item.Warehouse && MayIssue(actor, item)
            ? Report(item) : null;

    public bool AcceptReport(string actor, string warehouse, StockView report)
    {
        var item = report.Balances.Single().Item;
        if (warehouse != item.Warehouse || !MayIssue(actor, item)) return false;
        Learn(actor, report);
        return true;
    }
}

public sealed partial class Episode
{
    private readonly Stock stock;
    public StockView Inventory => stock.Inventory;

    private string? SendStock(string actor, StockOrder order)
    {
        // The actor can address a known warehouse, but its current rights and
        // balances are checked only after the message reaches the warehouse.
        if (!controls.KnownPermissions(actor).Any(p => p.Key.Kind == PermissionKind.IssueStock &&
            p.Key.Actor == actor && p.Key.Endpoint == order.Warehouse))
            return "Неизвестный адрес склада";
        var mail = Scenario.Mail;
        journal.Add(NowUs, "stock-request", actor,
            $"{(order.Cancel ? "Отмена" : "Заявка")} · {order.Warehouse} · {order.Id} · {order.Item} × {order.Quantity} → {order.Recipient}",
            audience: actor);
        return delivery.Send(actor, order.Warehouse, new() { Stock = order }, mail.MessageBytes,
            mail.LifetimeUs, confirm: true) == null ? "Заявка не отправлена" : null;
    }

    private DeliveryResult? ReceiveStock(Message message, string recipient)
    {
        if (message.Body.StockReport is { } report)
        {
            if (report.Ledger != null && !stock.AcceptReport(recipient, message.Sender, report.Ledger)) return null;
            journal.Add(NowUs, "stock-reply", message.Sender, $"{report.Id} · {report.Result}", report.OperationId, recipient);
            return null;
        }
        var order = message.Body.Stock!;
        if (order.Warehouse != recipient) return null;
        string? reason = stock.Apply(message.Sender, order);
        string response = reason ?? (order.Cancel ? "Отмена принята" : "Заявка принята");
        journal.Add(NowUs, "stock-received", recipient, $"{message.Sender} · {order.Id} · {response}", message.Id);
        var reply = new StockReport(message.Id, order.Id, response, stock.ReportFor(message.Sender, order));
        var mail = Scenario.Mail;
        delivery.Send(recipient, message.Sender, new() { StockReport = reply }, mail.MessageBytes, mail.LifetimeUs);
        return new(new(message.Id, reason == null, response, NowUs));
    }
}
