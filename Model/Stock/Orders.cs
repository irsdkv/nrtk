namespace Nrtk;

public sealed record StockQuery(string Warehouse, string Scope);
public sealed partial record ActorAction
{
    public StockOrder? Stock { get; init; }
    public StockQuery? StockQuery { get; init; }
}
public sealed partial record ActorView
{
    public StockView Stock { get; init; } = StockView.Empty;
    public long MailLifetimeUs { get; init; }
    public long DecisionIntervalUs { get; init; }
}

public sealed partial record StockReport(long OperationId, long SentUs, string Id, string Result, StockView? Ledger);
public sealed partial record MessageContent
{
    public StockOrder? Stock { get; init; }
    public string? StockQuery { get; init; }
    public string? StockAfter { get; init; }
    public StockReport? StockReport { get; init; }
}

internal sealed partial class Stock
{
    public void Sent(string actor, string warehouse, string id) =>
        knowledge[actor] = View(actor) with { Last = new(warehouse, id, now()) };

    public void Answer(string actor, string warehouse, string id, long sentUs, string result)
    {
        var view = View(actor);
        if (view.Last is { } last && last.Warehouse == warehouse && last.Id == id && last.SentUs == sentUs)
            knowledge[actor] = view with { Last = last with { Answer = result, ReceivedUs = now() } };
    }

    public IEnumerable<StockView> Reports(string actor, string warehouse, string scope, string? after)
    {
        var rows = items.Values.Where(i => i.Warehouse == warehouse && i.Scope == scope && MayIssue(actor, i)).ToArray();
        int first = Array.FindIndex(rows, i => i.Id == after) + 1;
        for (int i = 0; i < rows.Length; i++) yield return Report(rows[(first + i) % rows.Length]);
    }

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

    // A manual intervention leaves the open cycle's frozen actor input unchanged.
    public string? RequestStock(string actor, StockOrder order) =>
        ReserveIntervention(actor, order.Warehouse, order.Id, new() { Stock = order });

    public string? ReadStock(string actor, string warehouse, string scope) =>
        ReserveIntervention(actor, warehouse, scope, Query(stock.View(actor), warehouse, scope));

    // A narrow return queue may fit only the first report. Begin the next
    // explicitly requested pass after the latest item this actor actually saw.
    private static MessageContent Query(StockView view, string warehouse, string scope) => new()
    {
        StockQuery = scope,
        StockAfter = view.Balances.Where(b => b.Item.Warehouse == warehouse && b.Item.Scope == scope)
            .MaxBy(b => b.ObservedUs)?.Item.Id
    };

    private string? ReserveIntervention(string actor, string warehouse, string id, MessageContent body)
    {
        if (Finished || TechnicallyStopped || !actors.TryGetValue(actor, out var profile) ||
            PlayerSide != null && PlayerSide != profile.Side || !Ready(profile))
            return "Актор недоступен для работы со складом";
        if (!controls.KnownPermissions(actor).Any(p => p.Allowed && p.Key.Kind == PermissionKind.IssueStock &&
            p.Key.Actor == actor && p.Key.Endpoint == warehouse && (body.StockQuery == null || body.StockQuery == p.Key.Scope)))
            return "Нет известного разрешения на работу со складом";
        LogEdit(actor, PlayerSide == null ? TextAuthor.Researcher : TextAuthor.Player, $"Склад · {warehouse} · {id}");
        var problem = SubmitStock(actor, warehouse, id, body);
        if (problem == null) SettleManualAction(actor, submitted: true);
        return problem;
    }

    private string? SendStock(string actor, StockOrder order, OperatorExecutionRef? execution = null)
    {
        if (execution != null)
        {
            var authority = OperatorStockAuthorityFor(actor, order, execution);
            if (authority == null) return "Нет действующего точного поручения на складскую операцию";
            var actual = order with { CommandOwner = authority.Commander };
            var problem = ValidateOperatorStockAuthority(actor, actual, authority);
            if (problem != null) return problem;
            return SubmitStock(actor, actual.Warehouse, actual.Id, new()
                { Stock = actual, OperatorStockAuthority = authority });
        }
        // The actor can address a known warehouse, but its current rights and
        // balances are checked only after the message reaches the warehouse.
        if (!controls.KnownPermissions(actor).Any(p => p.Key.Kind == PermissionKind.IssueStock &&
            p.Key.Actor == actor && p.Key.Endpoint == order.Warehouse))
            return "Неизвестный адрес склада";
        return SubmitStock(actor, order.Warehouse, order.Id, new() { Stock = order });
    }

    private string? SubmitStock(string actor, string warehouse, string id, MessageContent body)
    {
        string detail = body.Stock?.Change is { } change
            ? $"Обслуживание · {warehouse} · {id} · {change.WorkId} · {change.Worker ?? "первый свободный"}"
            : body.Stock?.Disconnect != null ? $"Отключить и вернуть · {warehouse} · {id}"
            : body.Stock?.WithdrawReturn != null ? $"Оставить на месте · {warehouse} · {id}"
            : body.Stock is { } o
            ? $"{(o.Cancel ? "Отмена" : "Заявка")} · {warehouse} · {id} · {o.Item} × {o.Quantity} → {o.Recipient}"
            : $"Запрос учёта · {warehouse} · {id}";
        journal.Add(NowUs, "stock-request", actor, detail, audience: actor);
        stock.Sent(actor, warehouse, id);
        var mail = Scenario.Mail;
        if (delivery.Send(actor, warehouse, body, mail.MessageBytes, mail.LifetimeUs, confirm: true) != null) return null;
        stock.Answer(actor, warehouse, id, NowUs, "Запрос не отправлен");
        return "Запрос не отправлен";
    }

    private DeliveryResult? ReceiveStock(Message message, string recipient)
    {
        if (message.Body.StockReport is { } report)
        {
            if (report.OperatorAuthority is { } authority)
            {
                if (authority.Operator != recipient || authority.Request == null ||
                    message.Sender != authority.Request.Warehouse || report.Ledger != null)
                    return null;
                ApplyOperatorStockResult(recipient, report);
            }
            if (report.Request is { } own)
            {
                if (report.Ledger != null || !stock.AcceptOperatorReport(recipient, message.Sender, own)) return null;
                stock.AnswerOperatorReport(recipient, message.Sender, own, report.Result);
                journal.Add(NowUs, "stock-reply", message.Sender, $"{report.Id} · {report.Result}",
                    report.OperationId == 0 ? message.Id : report.OperationId, recipient);
                return new();
            }
            if (report.Ledger != null && !stock.AcceptReport(recipient, message.Sender, report.Ledger))
            {
                journal.Add(NowUs, "stock-withheld", message.Sender,
                    $"{recipient} · {report.Id} · нет права получить сведения о запасе", report.OperationId);
                return null;
            }
            if (delivery.IsLatestStock(recipient, report.OperationId))
                stock.Answer(recipient, message.Sender, report.Id, report.SentUs, report.Result);
            journal.Add(NowUs, "stock-reply", message.Sender, $"{report.Id} · {report.Result}", report.OperationId, recipient);
            return null;
        }

        void Reply(string id, string result, StockView? ledger, StockRequest? own = null, bool? accepted = null)
        {
            var reply = new StockReport(message.Id, message.CreatedUs, id, result, ledger)
                { Request = own, OperatorAuthority = message.Body.OperatorStockAuthority,
                    Accepted = message.Body.OperatorStockAuthority == null ? null : accepted };
            var mail = Scenario.Mail;
            delivery.Send(recipient, message.Sender, new() { StockReport = reply }, mail.MessageBytes, mail.LifetimeUs,
                confirm: own != null || message.Body.OperatorStockAuthority != null);
        }

        if (message.Body.StockQuery is { } scope)
        {
            bool any = false;
            foreach (var reportItem in stock.Reports(message.Sender, recipient, scope, message.Body.StockAfter))
            {
                Reply(scope, $"Получены сведения · {reportItem.Balances[0].Item.Id}", reportItem);
                any = true;
            }
            if (!any) Reply(scope, "Нет доступных сведений", null);
            return new();
        }

        var order = message.Body.Stock!;
        if (order.Warehouse != recipient) return null;
        string? reason = stock.Apply(message.Sender, order, works.Reassign, supply.DisconnectAndReturn,
            operatorAuthority: message.Body.OperatorStockAuthority);
        string response = reason ?? (order.Disconnect != null ? "Провода отключены. Машина отправлена на склад" :
            order.WithdrawReturn != null ? "Возврат отменён. Машина остаётся на месте" :
            order.Change != null ? "Изменение работы принято" :
            order.Cancel ? "Отмена принята" : "Заявка принята");
        journal.Add(NowUs, "stock-received", recipient, $"{message.Sender} · {order.Id} · {response}", message.Id);
        Reply(order.Id, response, message.Body.OperatorStockAuthority == null ? stock.ReportFor(message.Sender, order) : null,
            message.Body.OperatorStockAuthority == null ? null : stock.OperatorReportFor(message.Sender, order), reason == null);
        return new(new(message.Id, reason == null, response, NowUs));
    }
}
