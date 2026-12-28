using Godot;

namespace Nrtk;

public partial class Workshop
{
    private void RouteForm(string warehouse)
    {
        var routes = scenario.SupplyRoutes.Where(r => r.Warehouse == warehouse).ToArray();
        provisionRow = Math.Min(provisionRow, routes.Length);
        Labeled($"Из «{warehouse}»", Navigate("SupplyRoute", [.. routes.Select(r =>
            $"{r.Recipient} · мест {r.Slots} · путь {Seconds(r.TransportUs)} с"), "+ Новый маршрут"],
            provisionRow, i => provisionRow = i));
        var current = routes.ElementAtOrDefault(provisionRow);
        var available = Fleet.Union(People).Append(warehouse).Except(routes.Select(r => r.Recipient)).ToArray();
        if (current == null && available.Length == 0) { Note("Для всех получателей уже есть маршруты."); return; }
        var to = current == null ? SelectField("Получатель", available, 0) : null;
        var source = SelectField("Источник", ["На карте", "Вне карты"], current?.External == false ? 0 : 1);
        var slots = Entry("Одновременно, заявок", (current?.Slots ?? 1).ToString());
        var prep = Entry("Подготовка, с", Seconds(current?.PreparationUs ?? 1_000_000));
        var travel = Entry("Путь в одну сторону, с", Seconds(current?.TransportUs ?? 1_000_000));
        var open = Entry("Начало приёма, с", Seconds(current?.OpenUs ?? 0));
        var close = Entry("Конец приёма, с", current?.CloseUs is long end ? Seconds(end) : "");
        Note("Место занято с начала подготовки до прибытия или на время возврата. Конец приёма можно оставить пустым. Начатые поставки и возвраты продолжаются после закрытия.");
        if (current != null)
            form.AddChild(Act("Удалить маршрут", () =>
            {
                if (scenario.Deliveries.Any(d => d.Order.Warehouse == warehouse && d.Order.Recipient == current.Recipient))
                    throw new InvalidDataException("Сначала удалите запланированные поставки по этому маршруту.");
                UpdatePlan(scenario with { SupplyRoutes = scenario.SupplyRoutes.Where(r => r != current).ToArray() });
            }));
        readPlan = () =>
        {
            var route = new SupplyRoute(warehouse, current?.Recipient ?? to!.Text, source.Selected == 1,
                Parse<int>(slots.Text, "Число заявок"), Micros(prep, "Подготовка"), Micros(travel, "Путь"),
                Micros(open, "Начало приёма"), string.IsNullOrWhiteSpace(close.Text) ? null : Micros(close, "Конец приёма"));
            if (route.Slots <= 0 || route.PreparationUs <= 0 || route.TransportUs <= 0)
                throw new InvalidDataException("Число заявок, время подготовки и пути должны быть положительными.");
            if (route.OpenUs < 0 || route.CloseUs <= route.OpenUs)
                throw new InvalidDataException("Начало приёма от 0 с, конец позже начала.");
            UpdatePlan(scenario with { SupplyRoutes = current == null ? [.. scenario.SupplyRoutes, route] :
                scenario.SupplyRoutes.Select(r => r == current ? route : r).ToArray() });
        };
    }

    private void DeliveryForm(string warehouse)
    {
        var schedule = scenario.Deliveries.Where(d => d.Order.Warehouse == warehouse).ToArray();
        string Label(ScheduledDelivery d) =>
            $"{Seconds(d.AtUs)} с · {(d.Order.Cancel ? "отмена · " : "")}{d.Order.Id} · {d.Order.Item} → {d.Order.Recipient}" +
            (d.Order.WorkId == null ? "" : $" · {d.Order.WorkId}");
        provisionRow = Math.Min(provisionRow, schedule.Length + 1);
        Labeled($"Расписание · {warehouse}", Navigate("Schedule",
            [.. schedule.Select(Label), "+ Поставка", "+ Отмена или возврат"], provisionRow, i => provisionRow = i));
        var current = schedule.ElementAtOrDefault(provisionRow);
        var order = current?.Order;
        bool cancel = order?.Cancel ?? provisionRow > schedule.Length;
        bool linked = order != null && !cancel && schedule.Any(d => d.Order.Cancel && d.Order.Key == order.Key);
        if (current != null)
            form.AddChild(Act("Удалить из расписания", () =>
            {
                if (linked) throw new InvalidDataException("Сначала удалите отмену или возврат по этой заявке.");
                UpdatePlan(scenario with { Deliveries = scenario.Deliveries.Where(d => !ReferenceEquals(d, current)).ToArray() });
            }));

        var catalog = new Catalog(supplied.Format, ReadyBuilds);
        var targets = (from item in scenario.Stock
                       where item.Warehouse == warehouse
                       from recipient in scenario.Recipients(item, catalog)
                       from option in scenario.WorkDestinations(item, recipient, catalog,
                           order?.WorkId != null && order.Item == item.Id && order.Recipient == recipient)
                       select (Item: item, Target: option)).ToArray();
        if (targets.Length == 0) { Note("Укажите запас и маршрут к подходящему получателю."); return; }

        Func<StockOrder> readOrder;
        if (cancel)
        {
            var requests = schedule.Where(d => !d.Order.Cancel).ToArray();
            if (requests.Length == 0) { Note("Сначала запланируйте поставку."); return; }
            var request = SelectField("Исходная заявка", requests.Select(Label),
                order == null ? 0 : Array.FindIndex(requests, d => d.Order.Key == order.Key));
            readOrder = () => requests[request.Selected].Order with { Cancel = true };
            Note("До выдачи отмена освобождает запас. После выдачи требуется обратный путь.");
        }
        else
        {
            var name = Entry("Название заявки", order?.Id ?? "");
            var target = SelectField("Позиция → получатель и работа", targets.Select(t =>
                $"{t.Item.Id} · {t.Item.Quantity} {t.Item.Unit} → {t.Target.Label}"),
                order == null ? 0 : Array.FindIndex(targets, t => t.Item.Id == order.Item &&
                    t.Target.Recipient == order.Recipient && t.Target.WorkId == order.WorkId));
            var quantity = Entry("Количество к выдаче", (order?.Quantity ?? 1).ToString());
            if (target.Selected < 0) Note("Уточните получателя и работу для этой поставки.");
            readOrder = () =>
            {
                if (target.Selected < 0) throw new InvalidDataException("Выберите позицию и получателя.");
                var (item, choice) = targets[target.Selected];
                int amount = Parse<int>(quantity.Text, "Количество");
                if (amount <= 0) throw new InvalidDataException("Укажите положительное количество.");
                string id = name.Text.Trim();
                if (id == "" || schedule.Any(d => !ReferenceEquals(d, current) && !d.Order.Cancel && d.Order.Id == id))
                    throw new InvalidDataException("Введите свободное название заявки на этом складе.");
                var next = new StockOrder(id, warehouse, item.Id, choice.Recipient, amount) { WorkId = choice.WorkId };
                if (linked && next != order) throw new InvalidDataException("Сначала удалите отмену или возврат по этой заявке.");
                return next;
            };
        }
        var authors = People.OrderByDescending(a => scenario.Permissions.Any(p => p.Key.Actor == a &&
            p.Key.Kind == PermissionKind.IssueStock && p.Key.Endpoint == warehouse && p.Allowed)).ToArray();
        var author = SelectField("Автор заявки", authors, current == null ? 0 : Array.IndexOf(authors, current.Author));
        var time = Entry("От начала боя, с", Seconds(current?.AtUs ?? 0));
        Note("В заданный момент склад проверит право автора на выдачу и наличие запаса. Расписание не гарантирует поставку.");
        readPlan = () =>
        {
            if (author.Selected < 0) throw new InvalidDataException("Выберите автора заявки.");
            var next = new ScheduledDelivery(Micros(time, "От начала боя"), author.Text, readOrder());
            if (next.AtUs < 0) throw new InvalidDataException("Время заявки не может быть отрицательным.");
            if (current == null) provisionRow = schedule.Length;
            UpdatePlan(scenario with { Deliveries = current == null ? [.. scenario.Deliveries, next] :
                scenario.Deliveries.Select(d => ReferenceEquals(d, current) ? next : d).ToArray() });
        };
    }
}
