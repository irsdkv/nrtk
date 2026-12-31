namespace Nrtk;

public sealed partial class ReferenceProgram
{
    private const string SupplyRequest = "Заявка на снабжение";

    private static bool CanSend(ActorView view, string address) =>
        view.Addresses.Any(a => a.Address == address && a.CanSend);

    private static bool Allowed(ActorView view, PermissionKey key) =>
        view.Permissions.Any(p => p.Key == key && p.Allowed);

    private static string? Delegate(ActorView view, ReferenceIntent intent, List<ActorAction> actions, ref Memory memory)
    {
        bool CanAssign(string actor) => view.Addresses.Any(a => a.Address == actor && a.CanSend && !a.Group) &&
            Allowed(view, new(view.Actor, PermissionKind.AssignTask, actor));
        var previous = memory.Delegated;
        bool withdrawn = previous?.Origin != null && view.Brief.Tasks.Any(t =>
            t.Id == previous.Origin && t.State != TaskState.Active);
        if (intent.Wait && !withdrawn) return null;

        string? to = intent.DelegateTo;
        if (to == null && view.Brief.Role is ActorRole.Commander or ActorRole.Leader)
            to = view.Addresses.FirstOrDefault(a => a.CanSend && !a.Group &&
                Allowed(view, new(view.Actor, PermissionKind.AssignTask, a.Address)))?.Address;
        if (intent.Cancel || intent.Wait) to = null;

        if (to != null && !CanAssign(to)) return "Нет адреса или права поручить задачу";
        if (previous != null && (to != previous.Recipient || withdrawn))
        {
            if (CanAssign(previous.Recipient))
                actions.Add(new() { Task = new(previous.Recipient, previous.Id, Operation: TaskOperation.Cancel) });
            else if (to == null)
                return "Нет права отменить поручение";
            memory = memory with { Delegated = null };
        }
        if (to == null)
            return previous == null ? null : "Отмена поручения";
        var prior = memory.Delegated;
        if (prior?.Destination == intent.Destination && prior.Origin == intent.Task?.Id) return null;

        string id = prior?.Id ?? $"{view.Actor} · {view.NowUs}";
        var action = prior == null ? TaskOperation.Assign : TaskOperation.Amend;
        actions.Add(new() { Task = new(to, id, "Занять точку", action, intent.Destination) });
        memory = memory with { Delegated = new(to, id, intent.Destination, intent.Task?.Id) };
        return prior == null ? $"Поручение · {to}" : $"Изменение задачи · {to}";
    }

    private static string Transfer(ActorView view, ReferenceIntent intent, List<ActorAction> actions, ref Memory memory)
    {
        var (kind, vehicle, next) = intent.Change!.Value;
        var known = view.Controls.FirstOrDefault(c => c.Vehicle == vehicle && c.Function == kind);
        if (known == null || !Allowed(view, new(view.Actor, PermissionKind.ManageFunction, vehicle, kind)) ||
            !Allowed(view, new(next, PermissionKind.Candidate, vehicle, kind)))
            return "Нет сведений о назначении или разрешении на смену";
        if (known.Actor == next) return "Назначение уже действует";
        var request = new Handover(vehicle, kind, known.Number, next);
        if (memory.Change == request) return "Ожидание сведений о смене";
        actions.Add(new() { Handover = request });
        memory = memory with { Change = request };
        return $"Запрос смены управляющего · {next}";
    }

    private static string? Observe(ActorView view, ReferenceIntent intent, List<ActorAction> actions, ref Memory memory)
    {
        string? to = intent.ReportTo ?? view.Brief.Superior;
        if (to == null || !CanSend(view, to)) return "Недоступен адрес доклада";
        Contact? latest = null;
        void Consider(Contact? contact, long? received)
        {
            if (contact is { Environmental: false } && (intent.Vehicle == null || contact.Source == intent.Vehicle) &&
                contact.SampleUs <= received && received <= view.NowUs &&
                view.NowUs - contact.SampleUs < view.Assignment!.MaxAgeUs &&
                (latest == null || contact.SampleUs > latest.SampleUs)) latest = contact;
        }
        Consider(view.Contact, view.ContactReceivedUs);
        foreach (var item in view.Streams) Consider(item.LastContact, item.ContactReceivedUs);
        if (latest == null) return null;
        if (memory.Sent is { } sent && sent.Address == to &&
            (intent.Position != PositionRole.None
                ? latest.SampleUs <= sent.Contact.SampleUs ||
                    latest.SampleUs - sent.Contact.SampleUs < view.Assignment!.MaxAgeUs / 2
                : latest.SampleUs - sent.Contact.SampleUs < view.Assignment!.MaxAgeUs ||
                latest.Source == sent.Contact.Source &&
                latest.Estimate.DistanceTo(sent.Contact.Estimate) <= latest.ErrorM + sent.Contact.ErrorM)) return null;
        actions.Add(new() { Send = new(to, "Отметка наблюдателя", latest) });
        memory = memory with { Sent = new(to, latest) };
        return $"Доклад · {to}";
    }

    private static string Respond(ActorView view, List<ActorAction> actions, ref Memory memory)
    {
        for (int i = memory.Read; i < view.Inbox.Count; i++)
        {
            var item = view.Inbox[i];
            if (item.Text != SupplyRequest || !CanSend(view, item.Sender)) continue;
            var grants = view.Permissions.Where(p => p.Allowed && p.Key.Actor == view.Actor &&
                p.Key.Kind == PermissionKind.IssueStock && p.Key.Scope != null).ToArray();
            long? asked = i == memory.Read ? memory.QueryUs : null;
            string? answer = grants.Length == 0 ? "Нет права на выдачу запасов" : null;
            // A general request selects the first available item and destination
            // in this actor's ledger. Only the warehouse can confirm the order.
            foreach (var balance in view.Stock.Balances)
            {
                var stock = balance.Item;
                if (balance.Free <= 0 || balance.ObservedUs < asked || !Allowed(view,
                    new(view.Actor, PermissionKind.IssueStock, stock.Warehouse, Scope: stock.Scope))) continue;
                if (stock.Spare is { } spare && (spare.Durability == 0 || spare.OutageUntilUs > view.NowUs)) continue;
                var route = view.Stock.Destinations.FirstOrDefault(d => d.Item == stock.Id && d.RepairSlot == null);
                if (route == null) continue;
                var order = new StockOrder($"{view.Actor} · {item.Id}", stock.Warehouse, stock.Id, route.Recipient)
                    { WorkId = route.WorkId };
                actions.Add(new() { Stock = order });
                answer = "Запрос выдачи подготовлен. Ожидается подтверждение склада.";
                break;
            }
            if (answer == null)
            {
                // Keep this letter until a report arrives or both message lifetimes elapse.
                if (asked == null)
                {
                    foreach (var grant in grants)
                        actions.Add(new() { StockQuery = new(grant.Key.Endpoint, grant.Key.Scope!) });
                    // Actions leave at the end of the decision interval.
                    memory = memory with { Read = i, QueryUs = checked(view.NowUs + view.DecisionIntervalUs) };
                    return "Запрос остатков на складе";
                }
                if ((view.NowUs - asked.Value) / 2 < view.MailLifetimeUs)
                    return "Ожидание сведений со склада";
                answer = "Нет подтверждённого свободного запаса с маршрутом доставки";
            }
            actions.Add(new() { Send = new(item.Sender, answer, Confirm: true) });
            memory = memory with { Read = i + 1, QueryUs = null };
            return $"Ответ по заявке · {item.Sender}";
        }
        if (memory.Read != view.Inbox.Count) memory = memory with { Read = view.Inbox.Count };
        return "Ожидание заявок";
    }
}
