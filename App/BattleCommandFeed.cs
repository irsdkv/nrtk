namespace Nrtk;

public partial class Battle
{
    // Only the unrestricted researcher can read both commanders' public decision summaries.
    private BattleNotice? CommandNotice(Entry entry)
    {
        if (!ResearchBattleFeed || !episode.Scenario.CommandModel ||
            entry.Kind is not ("decision" or "command-prepared-start")) return null;
        var reply = entry.Decision?.Reply;
        bool prepared = entry.Kind == "command-prepared-start";
        if (!prepared && (reply == null || !reply.Actions.Any(a => a.CommandDecisionCompleted != null))) return null;
        var issuer = episode.Scenario.Actors.FirstOrDefault(a => a.Actor == entry.Source);
        if (issuer == null || !TerraGame.IsTerra(issuer.Program)) return null;

        string reason;
        ActorAction[] actions;
        if (prepared)
        {
            // Reconsidered plans still have a start event, but their orders were discarded.
            if (entry.Order > 1 && episode.Events[entry.Order - 2] is { Kind: "command-prepared-reconsider" } prior &&
                prior.Source == entry.Source) return null;
            actions = episode.Scenario.CommandPreparedActions.FirstOrDefault(p => p.Actor == entry.Source)?.Actions ?? [];
            var missions = episode.Scenario.Actors.Where(a => a.Role == ActorRole.Leader &&
                a.Superior == entry.Source && !string.IsNullOrWhiteSpace(a.InitialInfo))
                .Select(a => $"→ {a.Actor} · {a.InitialInfo}");
            var messages = episode.Scenario.CommandPreparationMessages.Where(m => m.Sender == entry.Source)
                .Select(m => $"→ {m.Recipient} · {m.Text}");
            reason = string.Join("\n", missions.Concat(messages));
        }
        else
        {
            actions = reply!.Actions;
            const string prefix = "Terra · ";
            reason = reply.Reason.StartsWith(prefix, StringComparison.Ordinal) ? reply.Reason[prefix.Length..] : reply.Reason;
        }

        var orders = actions.Select(CommandInstruction).OfType<string>().ToArray();
        if (orders.Length == 0 && string.IsNullOrWhiteSpace(reason)) return null;
        string heading = prepared ? "План на старт" : "Решение";
        string detail = string.Join("\n\n", new[] { reason, string.Join("\n", orders) }.Where(s => s.Length > 0));
        string preview = orders.Length == 0 ? reason :
            orders[0] + (orders.Length > 1 ? $"  (+{orders.Length - 1})" : "") + "\n" + reason;
        // Routine reviews must not push the last actual orders out of the short feed.
        var kind = orders.Length > 0 || prepared ? BattleNoticeKind.Event : BattleNoticeKind.Reply;
        return new($"decision/{entry.Order}", kind, entry.TimeUs, entry.Source,
            heading, preview.Trim(), Order: entry.Order, Detail: heading + "\n" + detail,
            Lane: BattleFeedTeams.For(episode.Scenario, entry));
    }

    private string? CommandInstruction(ActorAction action) => action switch
    {
        { OperatorOrder: { Operation: OperatorOrderOperation.Cancel } o } => $"→ {o.Recipient} · Отменить «{o.Id}»",
        { OperatorOrder: { Program: { } p } o } => $"→ {o.Recipient} · {DescribeProgram(p)}",
        { Task: { } task } => TaskOrderText(task, received: false),
        { Send: { } mail } => $"→ {mail.Address} · {mail.Text}",
        { CommandReportRequest: { } request } => $"→ {request.Recipient} · Запросить доклад",
        { Reparent: { } change } => $"{change.Recipient} переходит в подчинение {change.Superior}",
        { TransferVehicle: { } move } => $"Передать «{move.Vehicle}» → {move.Commander}",
        { CloseDetachment: { } close } => $"Расформировать отряд · {close.Recipient}",
        { ReserveRequest: { } req } => $"Запросить из резерва · {req.Item} × {req.Quantity} → {req.Recipient}",
        { ReserveDecision: { } d } => $"→ {d.Requester} · Выделить из резерва {d.Quantity} ед. · {d.Reason}",
        { ReserveAllocationChange: { } a } => $"Резерв → {a.Commander} · {a.Item} × {a.Quantity}",
        { Handover: { } h } when FunctionProfile.Kinds.Contains(h.Function) =>
            $"{h.Vehicle} · {FunctionProfile.Label(h.Function)} → {h.Candidate}",
        { PermissionChange: { Key: not null } p } when Enum.IsDefined(p.Key.Kind) =>
            $"{p.Key.Actor} · {Permission.Label(p.Key.Kind)} · {(p.Allow ? "разрешить" : "отозвать")}",
        { Stock: { Cancel: true } stock } => $"Отменить заявку «{stock.Id}»",
        { Stock: { } stock } => $"Склад → {stock.Recipient} · {stock.Item} × {stock.Quantity}",
        _ => null
    };
}
