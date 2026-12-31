using Godot;

namespace Nrtk;

public partial class Workshop
{
    private SupplyCarrier? CarrierFor(string warehouse, string recipient) =>
        scenario.SupplyRoutes.FirstOrDefault(r => r.Warehouse == warehouse && r.Recipient == recipient)?.Carrier;

    private void RouteForm(string warehouse)
    {
        var routes = scenario.SupplyRoutes.Where(r => r.Warehouse == warehouse).ToArray();
        provisionRow = Math.Min(provisionRow, routes.Length);
        string Mode(SupplyRoute r) => r.Carrier is { } c ? $"перевозчик «{c.Vehicle}»" :
            r.WarehouseRepairOnly ? $"только ремонт · {Seconds(r.TransportUs)} с" : $"путь {Seconds(r.TransportUs)} с";
        Labeled($"Из «{warehouse}»", Navigate("SupplyRoute", [.. routes.Select(r =>
            $"{r.Recipient} · мест {r.Slots} · {Mode(r)}"), "+ Новый маршрут"],
            provisionRow, i => provisionRow = i));
        var current = routes.ElementAtOrDefault(provisionRow);
        var available = Fleet.Union(People).Append(warehouse).Except(routes.Select(r => r.Recipient)).ToArray();
        if (current == null && available.Length == 0) { Note("Для всех получателей уже есть маршруты."); return; }
        var to = current == null ? SelectField("Получатель", available, 0) : null;
        var source = SelectField("Доставка",
            ["На карте · по времени", "Вне карты · по времени", "На карте · перевозчиком", "На складе · только ремонт"],
            current?.WarehouseRepairOnly == true ? 3 : current?.Carrier != null ? 2 : current?.External == false ? 0 : 1);
        source.GetPopup().SetItemTooltip(3, "Получатель — этот же склад. Только материалы для работы «Ремонт на складе».");
        var slots = NumericEntry("Одновременно, заявок", (current?.Slots ?? 1).ToString());
        var prep = NumericEntry("Подготовка, с", Seconds(current?.PreparationUs ?? 1_000_000), NumericVoiceKind.Seconds);
        var travel = NumericEntry("Путь в одну сторону, с", Seconds(current?.TransportUs > 0 ? current.TransportUs : 1_000_000), NumericVoiceKind.Seconds);
        var catalog = new Catalog(supplied.Format, ReadyBuilds);
        var carriers = scenario.Vehicles.Where(v => v.Side == Side && v.Vehicle != current?.Recipient &&
            !scenario.Stock.Any(i => i.Kind == StockKind.Equipment && i.Id == v.Vehicle) &&
            catalog.Builds.Any(b => b.Id == v.BuildId && b.Version == v.Version && b.Flight == null &&
                b.Design.Owner(FunctionKind.Drive) != null && b.Design.CapacityKg > 0)).Select(v => v.Vehicle).ToArray();
        var carrier = SelectField("Перевозчик", carriers, Array.IndexOf(carriers, current?.Carrier?.Vehicle));
        var reach = NumericEntry("Радиус передачи, м", current?.Carrier?.ReachM.ToString() ?? "");
        var pickup = scenario.WarehousePoint(warehouse);
        var help = Text(pickup == null ? "Нужен склад с адресом на стационарном терминале." :
            carriers.Length == 0 ? "Нужна другая наземная машина с приводом и грузоподъёмностью вне резерва." :
            $"Склад · X {pickup.Value.X}, Y {pickup.Value.Y} м. Назначенный оператор останавливает машину у склада, затем рядом с остановившимся получателем вне зоны склада. " +
            "Погрузка ограничена грузоподъёмностью. Скорость и расход энергии зависят от загрузки по профилю машины. После прибытия могут потребоваться работы.", 15, Muted);
        help.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        form.AddChild(help);
        void ShowMode()
        {
            bool sameWarehouse = (current?.Recipient ?? to!.Text) == warehouse;
            if (!sameWarehouse && source.Selected == 3) source.Select(0);
            source.SetItemDisabled(3, !sameWarehouse);
            bool physical = source.Selected == 2;
            ((Control)travel.GetParent()).Visible = !physical;
            ((Control)carrier.GetParent()).Visible = ((Control)reach.GetParent()).Visible = help.Visible = physical;
        }
        ShowMode();
        source.ItemSelected += _ => ShowMode();
        if (to != null) to.ItemSelected += _ => ShowMode();
        var open = NumericEntry("Начало приёма, с", Seconds(current?.OpenUs ?? 0), NumericVoiceKind.Seconds);
        var close = NumericEntry("Конец приёма, с", current?.CloseUs is long end ? Seconds(end) : "", NumericVoiceKind.Seconds);
        Note("Место занято с начала подготовки до прибытия или на время возврата. Конец приёма можно оставить пустым. Начатые поставки и возвраты продолжаются после закрытия.");
        if (current != null)
            form.AddChild(Removal("Удалить маршрут", () =>
            {
                if (current.Recipient == warehouse && scenario.WorkOrders.Any(w => w.Kind == WorkKind.RepairStock && w.Vehicle == warehouse))
                    throw new InvalidDataException("Сначала удалите работы по ремонту на складе.");
                if (scenario.Deliveries.Any(d => d.Order.Warehouse == warehouse && d.Order.Recipient == current.Recipient))
                    throw new InvalidDataException("Сначала удалите запланированные поставки по этому маршруту.");
                UpdatePlan(scenario with { SupplyRoutes = scenario.SupplyRoutes.Where(r => r != current).ToArray() });
            }));
        readPlan = () =>
        {
            string recipient = current?.Recipient ?? to!.Text;
            SupplyCarrier? transport = null;
            if (source.Selected == 2)
            {
                if (pickup == null || carrier.Selected < 0 || !Fleet.Contains(recipient) || carrier.Text == recipient)
                    throw new InvalidDataException("Выберите склад на станции, перевозчика и другую машину-получателя.");
                transport = new(carrier.Text, Parse<double>(reach.Text, "Радиус передачи"));
                if (transport.ReachM <= 0) throw new InvalidDataException("Радиус передачи должен быть положительным.");
            }
            var route = new SupplyRoute(warehouse, recipient, source.Selected == 1,
                Parse<int>(slots.Text, "Число заявок"), Micros(prep, "Подготовка"),
                transport == null ? Micros(travel, "Путь") : current?.TransportUs ?? 0,
                Micros(open, "Начало приёма"), string.IsNullOrWhiteSpace(close.Text) ? null : Micros(close, "Конец приёма"), transport)
                { WarehouseRepairOnly = source.Selected == 3 };
            if (route.Slots <= 0 || route.PreparationUs <= 0)
                throw new InvalidDataException("Число заявок и время подготовки должны быть положительными.");
            if (transport == null && route.TransportUs <= 0)
                throw new InvalidDataException("Время пути должно быть положительным.");
            if (route.OpenUs < 0 || route.CloseUs <= route.OpenUs)
                throw new InvalidDataException("Начало приёма от 0 с, конец позже начала.");
            var next = scenario with { SupplyRoutes = current == null ? [.. scenario.SupplyRoutes, route] :
                scenario.SupplyRoutes.Select(r => r == current ? route : r).ToArray() };
            if (transport != null || route.WarehouseRepairOnly)
                foreach (var d in next.Deliveries.Where(d => d.Order.Warehouse == warehouse && d.Order.Recipient == recipient))
                    if (next.Stock.FirstOrDefault(i => i.Id == d.Order.Item) is not { } item ||
                        !next.Recipients(item, catalog).Contains(recipient))
                        throw new InvalidDataException(route.WarehouseRepairOnly
                            ? $"Заявка «{d.Order.Id}» не относится к ремонту на складе."
                            : $"Заявка «{d.Order.Id}» не подходит для перевозки. Проверьте вид и массу запаса.");
            UpdatePlan(next);
        };
    }

    private void DeliveryForm(string warehouse)
    {
        string Mode(string recipient) => CarrierFor(warehouse, recipient) is { } c ? $"перевозчик «{c.Vehicle}»" : "по времени";
        var schedule = scenario.Deliveries.Where(d => d.Order.Warehouse == warehouse).ToArray();
        string Label(ScheduledDelivery d) =>
            $"{ElapsedValue(d.AtUs, " с")} · {(d.Order.Cancel ? "отмена или возврат · " : "")}{d.Order.Id} · {d.Order.Item} → {d.Order.Recipient}" +
            (d.Order.WorkId == null ? "" : $" · {d.Order.WorkId}") + $" · {Mode(d.Order.Recipient)}";
        provisionRow = Math.Min(provisionRow, schedule.Length + 1);
        var scheduleTitle = AtlasUi.Text($"Расписание · {warehouse}", 15, AtlasUi.Ink, true);
        scheduleTitle.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        form.AddChild(scheduleTitle);
        var orders = Navigate("Schedule", [.. schedule.Select(Label), "+ Поставка", "+ Отмена или возврат"],
            provisionRow, i => provisionRow = i);
        orders.AccessibilityName = scheduleTitle.Text;
        form.AddChild(orders);
        var current = schedule.ElementAtOrDefault(provisionRow);
        var order = current?.Order;
        bool cancel = order?.Cancel ?? provisionRow > schedule.Length;
        bool linked = order != null && !cancel && schedule.Any(d => d.Order.Cancel && d.Order.Key == order.Key);
        if (current != null)
            form.AddChild(Removal("Удалить из расписания", () =>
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
                order == null ? 0 : Array.FindIndex(requests, d => d.Order with { Cancel = true } == order));
            if (request.Selected < 0)
                Note("В расписании нет заявки с такими же условиями. Без выбора сохранятся условия отмены. " +
                    "Если они не совпадут с заявкой на складе, склад отклонит запрос.");
            readOrder = () => request.Selected < 0 && order != null
                ? order : requests[request.Selected].Order with { Cancel = true };
            Note("До выдачи отмена освобождает запас. После выдачи требуется обратный путь.");
        }
        else
        {
            var name = Entry("Название заявки", order?.Id ?? "");
            var target = SelectField("Запас и назначение", targets.Select(t =>
                $"{t.Item.Id} · {t.Item.Quantity} {t.Item.Unit} → {t.Target.Label} · {Mode(t.Target.Recipient)}"),
                order == null ? 0 : Array.FindIndex(targets, t => t.Item.Id == order.Item &&
                    t.Target.Recipient == order.Recipient && t.Target.WorkId == order.WorkId));
            int originalTarget = target.Selected;
            if (order?.RepairSerial is { } serial)
                Note($"Ремонт только для экземпляра «{serial}». При смене запаса, получателя или работы привязка снимется.");
            var quantity = NumericEntry("Количество к выдаче", (order?.Quantity ?? 1).ToString());
            if (target.Selected < 0) Note("Уточните получателя и работу для этой поставки.");
            readOrder = () =>
            {
                if (target.Selected < 0) throw new InvalidDataException("Выберите позицию и получателя.");
                var (item, choice) = targets[target.Selected];
                int amount = Parse<int>(quantity.Text, "Количество");
                if (amount <= 0) throw new InvalidDataException("Укажите положительное количество.");
                if (choice.RepairSlot != null && amount != 1)
                    throw new InvalidDataException("Для ремонта на складе нужна одна единица материала.");
                string id = name.Text == order?.Id ? name.Text : name.Text.Trim();
                if (string.IsNullOrWhiteSpace(id) || schedule.Any(d => !ReferenceEquals(d, current) && !d.Order.Cancel && d.Order.Id == id))
                    throw new InvalidDataException("Введите свободное название заявки на этом складе.");
                var next = order != null && target.Selected == originalTarget
                    ? order with { Id = id, Quantity = amount }
                    : new StockOrder(id, warehouse, item.Id, choice.Recipient, amount) { WorkId = choice.WorkId };
                if (linked && next != order) throw new InvalidDataException("Сначала удалите отмену или возврат по этой заявке.");
                return next;
            };
        }
        var authors = People.OrderByDescending(a => scenario.Permissions.Any(p => p.Key.Actor == a &&
            p.Key.Kind == PermissionKind.IssueStock && p.Key.Endpoint == warehouse && p.Allowed)).ToArray();
        var author = SelectField("Автор заявки", authors, current == null ? 0 : Array.IndexOf(authors, current.Author));
        var time = NumericEntry("От начала боя · чч:мм:сс или с", ElapsedValue(current?.AtUs ?? 0), NumericVoiceKind.Seconds);
        Note(cancel ? "В этот момент склад получит запрос на отмену или возврат."
            : "Это время подачи заявки. Склад проверит право автора на выдачу и наличие запаса. Расписание не гарантирует поставку.");
        readPlan = () =>
        {
            if (author.Selected < 0) throw new InvalidDataException("Выберите автора заявки.");
            var next = new ScheduledDelivery(ElapsedMicros(time, "От начала боя"), author.Text, readOrder());
            if (next.AtUs < 0) throw new InvalidDataException("Время заявки не может быть отрицательным.");
            if (current == null) provisionRow = schedule.Length;
            UpdatePlan(scenario with { Deliveries = current == null ? [.. scenario.Deliveries, next] :
                scenario.Deliveries.Select(d => ReferenceEquals(d, current) ? next : d).ToArray() });
        };
    }
}
