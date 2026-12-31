using Godot;

namespace Nrtk;

public partial class Battle
{
    private static string SpareStatus(StockView ledger, StockBalance balance)
    {
        var item = balance.Item;
        string state = balance.Reserved > 0 ? "В резерве на складе"
            : balance.Stored > 0 ? "Свободна на складе"
            : ledger.Requests.Any(r => r.Order.Item == item.Id && r.Stage == StockStage.Returning)
                ? "Возврат · до приёмки недоступна" : "Вне склада";
        return $"{item.Spare!.Serial} · {state}\n{item.Warehouse} · данные на {ReserveDuration(balance.ObservedUs)} от начала";
    }

    private static string ReserveDuration(long us)
    {
        long seconds = Math.Max(0, us) / 1_000_000;
        if (seconds < 60) return seconds == 0 && us > 0 ? "менее 1 с" : $"{seconds} с";
        if (seconds < 3600) return $"{seconds / 60} мин {seconds % 60} с";
        return $"{seconds / 3600} ч {seconds / 60 % 60} мин";
    }

    private string ReportAge(long observedUs) => observedUs == episode.NowUs
        ? "на текущий момент" : $"{ReserveDuration(episode.NowUs - observedUs)} назад";

    private static string TaskLabel(StockDestination d, IEnumerable<StockDestination> choices)
    {
        string caption = d.Service ?? "Передача получателю";
        var same = choices.Where(c => c.Service == d.Service).ToArray();
        return same.Length > 1 ? $"{caption} · вариант {Array.IndexOf(same, d) + 1}" : caption;
    }

    // A number may be retried for another item at the very same instant.
    // Keep only the exact reply to a manual request, while it is still current.
    private readonly Dictionary<string, (StockReceipt Reply, string Item)> reserveSelections = [];

    private void ShowReserve()
    {
        var actor = perspectives[role]?.Actor;
        if (actor == null && episode.PlayerSide != null) return;
        ShowSheet($"Резерв   /   {actor ?? "Исследователь"}");
        Put(new ColorRect { Color = new("edf1ec") }, 0, 76, 466, 684);

        StockView Ledger() => actor == null ? episode.Inventory : episode.View(actor).Stock;
        var ledger = Ledger();
        var grants = (actor == null ? episode.Permissions : episode.View(actor).Permissions)
            .Where(p => p.Key.Kind == PermissionKind.IssueStock && (actor == null || p.Key.Actor == actor))
            .ToArray();
        (string Warehouse, string Scope)[] scopes = ledger.Balances.Select(b => (b.Item.Warehouse, b.Item.Scope))
            .Concat(grants.Select(p => (p.Key.Endpoint, p.Key.Scope!))).Distinct().ToArray();

        OptionButton Choice(string name, int x, int y, int width)
        {
            var choice = Put(new OptionButton { Name = name, FitToLongestItem = false, ClipText = true }, x, y, width, 40);
            Paint(choice, Ink, Colors.White);
            choice.AddThemeFontSizeOverride("font_size", 16);
            return choice;
        }

        static void Fill(OptionButton box, IEnumerable<string> rows, string empty, int selected = 0)
        {
            box.Clear();
            foreach (var row in rows) box.AddItem(row);
            box.Disabled = box.ItemCount == 0;
            if (box.Disabled) box.AddItem(empty);
            box.Select(Math.Clamp(selected, 0, box.ItemCount - 1));
            box.TooltipText = box.Text;
        }

        CaptionAt("Новая заявка · склад и раздел", 24, 90, 417, 26, Teal, 17);
        var section = Choice("StockScope", 24, 122, actor == null ? 418 : 241);
        Fill(section, scopes.Select(s => $"{s.Scope} · {s.Warehouse}"),
            actor == null ? "Нет разделов склада" : "Нет доступа к складам");
        var read = SheetButton("Запросить отчёт", 274, 122, 168);
        read.Visible = actor != null;
        CaptionAt("Ресурс и свободный остаток", 24, 172, 418, 26, Ink);
        var resource = Choice("StockItem", 24, 201, 418);
        var issuerLabel = CaptionAt("Кто распоряжается запасом", 24, 251, 418, 26, Ink);
        var issuer = Choice("StockActor", 24, 280, 418);
        issuerLabel.Visible = issuer.Visible = actor == null;
        var recipientLabel = CaptionAt("Получатель", 24, 330, 418, 26, Ink);
        var recipient = Choice("StockRecipient", 24, 359, 418);
        var taskLabel = CaptionAt("Работа с одним компонентом", 24, 409, 418, 26, Ink);
        var destination = Choice("StockTask", 24, 438, 418);
        var quantity = CaptionAt("Количество", 24, 409, 155, 26, Ink);
        var numberLabel = CaptionAt("Номер заявки", 188, 409, 166, 26, Ink);
        var count = Put(new LineEdit { Name = "StockQuantity", Text = "1" }, 24, 438, 147, 40);
        var id = Put(new LineEdit { Name = "StockNumber" }, 188, 438, 254, 40);
        foreach (var field in new[] { count, id })
        {
            var box = new StyleBoxFlat { BgColor = Colors.White, BorderColor = Rule };
            box.SetBorderWidthAll(1);
            box.SetCornerRadiusAll(5);
            box.SetContentMarginAll(8);
            field.AddThemeStyleboxOverride("normal", box);
            field.AddThemeStyleboxOverride("read_only", box);
            field.AddThemeColorOverride("font_color", Ink);
            field.AddThemeColorOverride("font_uneditable_color", Muted);
            StyleTextSelection(field);
            field.AddThemeColorOverride("caret_color", Teal);
        }
        var send = SheetButton("Отправить заявку", 24, 499, 418);
        var status = CaptionAt("", 24, 544, 418, 82, Teal, 16);
        status.Name = "StockStatus";
        status.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
        var last = CaptionAt("", 24, 629, 418, 112, Muted, 15);
        last.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
        last.Name = "StockLast";

        var orders = Choice("StockOrders", 490, 122, 458);
        var cancel = SheetButton("Отменить", 961, 122, 173);
        var jobLabel = CaptionAt("Работа с компонентом", 490, 174, 250, 26, Teal);
        var workerLabel = CaptionAt("Техник", 758, 174, 182, 26, Teal);
        var job = Choice("StockWork", 490, 202, 256);
        var worker = Choice("StockWorker", 758, 202, 190);
        var change = SheetButton("Передать", 961, 202, 173);
        var disconnect = SheetButton("Отключить и вернуть", 490, 188, 256);
        var warning = CaptionAt("", 490, 246, 646, 56, Muted);
        warning.MouseFilter = status.MouseFilter = last.MouseFilter = Control.MouseFilterEnum.Pass;
        var info = Put(new RichTextLabel
        {
            Name = "StockInfo", SelectionEnabled = true, HintUnderlined = true, AutowrapMode = TextServer.AutowrapMode.WordSmart
        }, 490, 184, 646, 551);
        info.AddThemeFontSizeOverride("normal_font_size", 17);
        info.AddThemeColorOverride("default_color", Ink);
        StyleTextSelection(info);
        info.AddThemeConstantOverride("line_separation", 5);

        StockBalance[] goods = [];
        StockRequest[] requests = [];
        StockDestination[] destinations = [], targets = [];
        string[] recipientIds = [];
        string SelectedRecipient() => recipient.Disabled || recipient.Selected == 0 ? "" : recipientIds[recipient.Selected - 1];
        StockDestination? SelectedDestination() => targets.Length == 0 ? null : !destination.Visible ? targets[0]
            : destination.Selected == 0 ? null : targets[destination.Selected - 1];
        StockBalance? SelectedBalance() => resource.Disabled ? null : goods[resource.Selected];
        StockRequest? SelectedRequest() => orders.Disabled ? null : requests[orders.Selected];

        void LayoutDraft()
        {
            int y = actor == null ? 330 : 251;
            recipientLabel.Position = new(24, y);
            recipient.Position = new(24, y + 29);
            y += 79;
            taskLabel.Visible = destination.Visible = targets.Any(d => d.WorkId != null);
            if (destination.Visible)
            {
                taskLabel.Position = new(24, y);
                destination.Position = new(24, y + 29);
                y += 79;
            }
            quantity.Position = new(24, y);
            numberLabel.Position = new(188, y);
            count.Position = new(24, y + 29);
            id.Position = new(188, y + 29);
            send.Position = new(24, y + 90);
            status.Position = new(24, y + 135);
            last.Position = new(24, y + 220);
            last.Size = new(418, Math.Min(112, 750 - last.Position.Y));
            last.MaxLinesVisible = Math.Max(1, (int)(last.Size.Y / 21));
        }

        string[] jobIds = [];
        string?[] workerIds = [];

        void ChooseWorker()
        {
            var request = SelectedRequest()!;
            var service = request.Service!;
            string target = jobIds[job.Selected];
            bool redirect = target != service.WorkId;
            bool transfer = !redirect && service.Working;
            workerLabel.Text = transfer ? "Техник для передачи" : "Техник";
            job.TooltipText = jobIds[job.Selected] + "\n" + job.Text;
            workerIds = [.. ledger.Technicians.Where(c => c.Item == request.Order.Item && c.WorkId == target)
                .Select(c => c.Worker)];
            if (!transfer) workerIds = [null, .. workerIds];
            Fill(worker, workerIds.Select(id => id ?? "Автовыбор"), "Нет свободных",
                redirect ? 0 : Array.IndexOf(workerIds, service.Worker));
            PreviewAssignment();
        }

        void PreviewAssignment()
        {
            var service = SelectedRequest()!.Service!;
            bool redirect = jobIds[job.Selected] != service.WorkId;
            bool transfer = !redirect && service.Working;
            string? selected = worker.Disabled ? null : workerIds[worker.Selected];
            worker.TooltipText = worker.Text;
            change.Text = redirect ? "Перенаправить" : transfer ? "Передать работу" :
                selected == null && service.Worker != null ? "Снять назначение" : "Назначить";
            warning.Text = redirect ? "Материал останется у получателя. Новая работа начнётся с нуля. Потраченное время не вернётся."
                : transfer && service.HandoverUs == 0 ? $"Работает {service.Worker}. Передача работы не предусмотрена."
                : transfer ? $"Работает {service.Worker}. Передача займёт {ReserveDuration(service.HandoverUs)}."
                : selected == null ? "Первый свободный техник приступит, когда будут место и ресурсы."
                : "Выбранный техник приступит, когда будут место и ресурсы.";
            warning.TooltipText = warning.Text;
            change.Disabled = worker.Disabled || transfer && service.HandoverUs == 0 ||
                !redirect && selected == service.Worker;
        }

        string[] captions = actor == null ? ["По ресурсу", "Заявки", "Работы", "Люди"] : ["По ресурсу", "Заявки"];
        var tabs = new Button[captions.Length];
        int activeTab = 0;
        int stride = 652 / tabs.Length;
        for (int i = 0; i < tabs.Length; i++)
        {
            int index = i;
            tabs[i] = SheetButton(captions[i], 490 + i * stride, 82, stride - 8, () => SelectTab(index));
            tabs[i].Size = new(stride - 8, 33);
        }

        // Reading another list must not rebuild the draft or the proposed handover.
        void SelectTab(int tab)
        {
            activeTab = tab;
            for (int i = 0; i < tabs.Length; i++)
                Paint(tabs[i], i == tab ? Teal : new("e0ebe5"), i == tab ? Colors.White : Ink);
            orders.Visible = cancel.Visible = tab == 0;
            var request = SelectedRequest();
            bool allowed = tab == 0 && !episode.Finished && !issuer.Disabled;
            bool visible = allowed && request is { Stage: StockStage.Arrived, Service.Handover: false };
            jobLabel.Visible = workerLabel.Visible = job.Visible = worker.Visible = change.Visible = visible;
            disconnect.Visible = allowed && request?.Disconnect != null;
            warning.Visible = visible || disconnect.Visible;
            if (disconnect.Visible)
                warning.TooltipText = warning.Text = "Части останутся на месте. Соединения с машиной будут разорваны и не восстановятся при повторной выдаче.";
            info.Position = new(490, tab != 0 ? 130 : warning.Visible ? 305 : 184);
            info.Size = new(646, 735 - info.Position.Y);
            ReserveInfo(info, tab, actor == null, ledger, SelectedBalance(), request, SelectedDestination(), count.Text, issuer.Text);
            info.ScrollToLine(0);
        }

        void ChooseWork(StockRequest request)
        {
            var current = request.Service!.WorkId;
            var options = destinations.Where(d => d.Recipient == request.Order.Recipient && d.WorkId != null).ToArray();
            if (request.RepairSerial != null || !options.Any(d => d.WorkId == current)) options = [];
            jobIds = options.Length == 0 ? [current] : [.. options.Select(d => d.WorkId!)];
            Fill(job, options.Length == 0 ? [current] : options.Select(d => TaskLabel(d, options)),
                "Нет работы", Array.IndexOf(jobIds, current));
            for (int i = 0; i < options.Length; i++) job.GetPopup().SetItemTooltip(i, options[i].Label);
            job.Disabled = jobIds.Length == 1;
            ChooseWorker();
        }

        StockBalance? RepairTarget(StockDestination? d) =>
            d?.RepairSlot is { } slot ? goods.FirstOrDefault(b => b.Item.Id == slot) : null;

        string BrokenSpare(string item)
        {
            string warning = actor == null
                ? "Деталь сломана. Новая замена не начнётся.\n"
                : "По отчёту деталь сломана. Для новой замены нужен ремонт. ";
            if (ledger.Destinations.FirstOrDefault(d => d.RepairSlot == item) is { } fix)
            {
                var choices = ledger.Destinations.Where(d => d.Item == fix.Item && d.Recipient == fix.Recipient);
                return warning + $"Выберите «{fix.Item}» → «{fix.Recipient}» → «{TaskLabel(fix, choices)}».";
            }
            return warning + (read.Visible
                ? "Нет сведений о ремонте на складе. Нажмите «Запросить отчёт»."
                : "В подготовке нового боя задайте ремонт в разделе «Запасы и снабжение» → «Работы».");
        }

        FieldVoiceRow? idVoice = null;
        void Dispatch()
        {
            var balance = SelectedBalance();
            var target = SelectedDestination();
            destination.TooltipText = target?.Label ?? destination.Text;
            var spare = RepairTarget(target);
            bool broken = target?.Replacement == true && balance?.Item.Spare?.Durability == 0;
            bool disabled = episode.Finished || issuer.Disabled || target == null || balance is not { Free: > 0 } ||
                target.RepairSlot != null && spare?.Free != 1;
            send.Disabled = disabled || idVoice?.Busy == true;
            id.Editable = !disabled;
            id.TooltipText = id.Text + "\nНомер заполнен автоматически; его можно изменить перед отправкой. Повтор с тем же номером не создаёт вторую поставку.";
            count.Editable = !disabled && balance?.Item.Quantity > 1 && target?.RepairSlot == null;
            if (target?.RepairSlot != null) count.Text = "1";
            status.Text = episode.Finished ? "Бой завершён. Доступен только просмотр."
                : actor == null && balance == null ? "Без запасов отправка заявок недоступна."
                : issuer.Disabled ? "Нет известного права выдачи. На карте в «Чьи сведения» выберите участника с доступом к складу."
                : balance == null ? "Нажмите «Запросить отчёт», затем «К карте» и запустите бой. После доставки ответа откройте резерв."
                : destinations.Length == 0 ? "В полученных сведениях нет маршрута. Запросите отчёт и продолжите бой."
                : SelectedRecipient().Length == 0 ? "Выберите получателя. Затем укажите работу, если она требуется."
                : target == null ? "Выберите работу и компонент. Эта заявка относится к выбранной работе, а не всей машине."
                : balance.Free == 0 && balance.Item.Spare != null ? SpareStatus(ledger, balance)
                : balance.Free == 0 && read.Visible ? "По отчёту свободного остатка нет. Нажмите «Запросить отчёт»."
                : balance.Free == 0 ? "Свободного остатка нет."
                : target?.RepairSlot != null && spare == null ? "Запросите отчёт детали для ремонта."
                : spare != null ? SpareStatus(ledger, spare) +
                    (spare.Free == 1 ? "\nЕсли заявку примут, деталь уйдёт в резерв." : "")
                : broken ? BrokenSpare(balance.Item.Id)
                : target?.WorkId != null ? "Доставка не заменяет обслуживание. После прибытия запросите отчёт: там появятся очередь и выбор техника."
                : "После отправки вернитесь к карте и продолжите бой для доставки. Повтор с тем же номером безопасен.";
            status.TooltipText = status.Text;
            status.AddThemeColorOverride("font_color", broken ? Red : Muted);
            ReserveInfo(info, activeTab, actor == null, ledger, balance, SelectedRequest(), target, count.Text, issuer.Text);
        }

        void Render()
        {
            var request = SelectedRequest();
            orders.TooltipText = orders.Text;
            bool canOrder = !episode.Finished && !issuer.Disabled;
            read.Disabled = !canOrder;
            cancel.Text = request?.ReturnFrom != null ? "Оставить на месте" :
                request?.Stage is StockStage.Reserved or StockStage.Preparing ? "Отменить" : "Вернуть";
            cancel.Disabled = !canOrder || request == null || request.Stage == StockStage.Returning && request.ReturnFrom == null ||
                request.Stage is StockStage.Returned or StockStage.Used or StockStage.Cancelled;
            var receipt = actor != null ? ledger.Last : issuer.Disabled ? null : episode.View(issuer.Text).Stock.Last;
            last.Text = receipt == null ? "" :
                "Последний обмен · любой ресурс\n" +
                (receipt.ReceivedUs is { } at ? $"Ответ · {ReserveDuration(at)}: {receipt.Answer}" : "Ответ не получен. Вернитесь к карте и продолжите бой.") +
                $"\n{receipt.Warehouse} · {receipt.Id}";
            last.TooltipText = last.Text + (receipt == null ? "" :
                $"\nЗапрос отправлен в {ReserveDuration(receipt.SentUs)} от начала. Этот обмен не привязан к выбранной новой заявке.");
            Dispatch();
            SelectTab(0);
            if (job.Visible) ChooseWork(request!);
        }

        void ChooseRecipient(StockDestination? keep = null)
        {
            string to = SelectedRecipient();
            targets = [.. destinations.Where(d => d.Recipient == to)];
            int selectedTask = keep == null ? -1 : Array.FindIndex(targets, d => d.Item == keep.Item &&
                d.WorkId == keep.WorkId && d.RepairSlot == keep.RepairSlot && d.Replacement == keep.Replacement);
            if (keep != null && selectedTask < 0)
            {
                // A refreshed report must not turn a missing explicit job into a default route.
                recipient.Select(0);
                targets = [];
            }
            Fill(destination, targets.Select(d => TaskLabel(d, targets)).Prepend("Выберите работу и компонент"), "Нет работ");
            destination.Select(selectedTask + 1);
            destination.Disabled = targets.Length == 0;
            for (int i = 0; i < targets.Length; i++)
                destination.GetPopup().SetItemTooltip(i + 1, targets[i].Label);
            recipient.TooltipText = recipient.Text;
            LayoutDraft();
            Dispatch();
        }

        void ChooseResource(string? orderId = null, string? to = null, StockDestination? keep = null)
        {
            var balance = SelectedBalance();
            var item = balance?.Item;
            destinations = [.. ledger.Destinations.Where(d => d.Item == item?.Id)];
            recipientIds = [.. destinations.Select(d => d.Recipient).Distinct()];
            Fill(recipient, recipientIds.Prepend("Выберите получателя"), "Нет маршрутов");
            to ??= roster.Length == 0 ? "" : Selected.Vehicle;
            recipient.Select(Array.IndexOf(recipientIds, to) + 1);
            recipient.Disabled = recipientIds.Length == 0;
            quantity.Text = item == null ? "Количество" : $"Кол-во, {item.Unit}";
            count.Text = "1";
            id.Text = item == null ? "" : $"{item.Id} · {At(episode.NowUs)}";
            requests = [.. ledger.Requests.Where(r => r.Order.Item == item?.Id).Reverse()];
            Fill(orders, requests.Select(r => $"{r.Order.Id}   /   {r.StageLabel(item?.Kind)}"),
                "Заявок нет", Array.FindIndex(requests, r => r.Order.Id == orderId));
            ChooseRecipient(keep);
            Render();
        }

        void ChooseSection(string? itemId = null, int actorIndex = 0, string? orderId = null,
            string? to = null, StockDestination? keep = null)
        {
            var (warehouse, scope) = section.Disabled ? default : scopes[section.Selected];
            section.TooltipText = section.Disabled ? section.Text : $"{warehouse} / {scope}";
            goods = [.. ledger.Balances.Where(b => b.Item.Warehouse == warehouse && b.Item.Scope == scope)];
            int itemIndex = Array.FindIndex(goods, b => b.Item.Id == itemId);
            Fill(resource, goods.Select(b => $"{b.Item.Id}   ·   {b.Free} {b.Item.Unit}"), "Нет сведений о запасах", itemIndex);
            Fill(issuer, grants.Where(p => p.Allowed && p.Key.Endpoint == warehouse && p.Key.Scope == scope)
                .Select(p => p.Key.Actor), "Нет разрешения на выдачу", actorIndex);
            ChooseResource(orderId, to, keep);
        }

        string? Request(StockOrder order)
        {
            var previous = actor == null ? null : Ledger().Last;
            var problem = episode.RequestStock(issuer.Text, order);
            if (actor != null && Ledger().Last is { ReceivedUs: not null } reply && !ReferenceEquals(previous, reply))
                reserveSelections[actor] = (reply, order.Item);
            return problem;
        }

        void Submit(string? problem, string? orderId)
        {
            if (problem == null)
            {
                FinishAfterIntervention();
                ledger = Ledger();
                // A second click must keep even a user-edited number and recipient.
                string number = id.Text, amount = count.Text;
                string to = SelectedRecipient();
                var target = SelectedDestination();
                ChooseSection(SelectedBalance()?.Item.Id, issuer.Selected, orderId, to, target);
                if (number.Length > 0)
                {
                    id.Text = number;
                    count.Text = amount;
                    Dispatch();
                }
                if (episode.Finished) return;
            }
            var reply = actor == null && !issuer.Disabled ? episode.View(issuer.Text).Stock.Last : ledger.Last;
            status.Text = problem ?? $"{reply?.Answer ?? "Запрос отправлен."} Вернитесь к карте и продолжите бой. Затем запросите свежий отчёт.";
            status.TooltipText = status.Text;
            status.AddThemeColorOverride("font_color", problem == null ? Teal : Red);
        }

        read.Pressed += () =>
        {
            var (warehouse, scope) = scopes[section.Selected];
            Submit(episode.ReadStock(issuer.Text, warehouse, scope), null);
        };
        send.Pressed += () =>
        {
            if (idVoice?.Busy == true) return;
            var item = SelectedBalance()!.Item;
            if (!int.TryParse(count.Text, out int amount) || amount < 1 || string.IsNullOrWhiteSpace(id.Text))
            {
                Submit("Укажите целое положительное количество и номер заявки.", null);
                return;
            }
            var target = SelectedDestination()!;
            var order = new StockOrder(id.Text, item.Warehouse, item.Id, target.Recipient, amount)
                { WorkId = target.WorkId, RepairSerial = RepairTarget(target)?.Item.Spare?.Serial };
            int closed = Array.FindIndex(requests, r => r.Order == order &&
                r.Stage is StockStage.Cancelled or StockStage.Returned or StockStage.Used);
            if (closed >= 0)
            {
                orders.Select(closed);
                Render();
                Submit("Заявка закрыта. Повтор не отправлен. Для новой поставки укажите другой номер.", null);
                return;
            }
            Submit(Request(order), order.Id);
        };
        job.ItemSelected += _ => ChooseWorker();
        worker.ItemSelected += _ => PreviewAssignment();
        change.Pressed += () =>
        {
            var request = SelectedRequest()!;
            var edit = new WorkChange(request.Service!.Revision, jobIds[job.Selected], workerIds[worker.Selected]);
            var problem = Request(request.Order with { Change = edit });
            var latest = Ledger();
            var answer = actor == null ? episode.View(issuer.Text).Stock.Last : latest.Last;
            if (problem == null && (episode.Finished ||
                latest.Requests.Any(r => r.Order.Key == request.Order.Key && r.Service != request.Service)))
                Submit(null, request.Order.Id);
            else
            {
                status.Text = problem ?? answer?.Answer ?? "Запрос отправлен. Продолжите бой для доставки.";
                status.TooltipText = status.Text;
                status.AddThemeColorOverride("font_color", problem != null || answer?.Answer != null ? Red : Teal);
            }
        };
        disconnect.Pressed += () =>
        {
            var request = SelectedRequest()!;
            var order = request.Order with { Disconnect = request.Disconnect };
            Submit(Request(order), order.Id);
        };
        cancel.Pressed += () =>
        {
            var request = SelectedRequest()!;
            var order = request.ReturnFrom != null ? request.Order with { WithdrawReturn = request.ReturnRevision }
                : request.Order with { Cancel = true };
            Submit(Request(order), order.Id);
        };
        section.ItemSelected += _ => ChooseSection();
        resource.ItemSelected += _ => ChooseResource();
        issuer.ItemSelected += _ => Render();
        recipient.ItemSelected += _ => ChooseRecipient();
        destination.ItemSelected += _ => Dispatch();
        count.TextChanged += _ => Dispatch();
        var idVoiceStatus = Put(new VBoxContainer { MouseFilter = MouseFilterEnum.Ignore }, 24, (int)status.Position.Y, 418, 28);
        idVoice = Put(new FieldVoiceRow(idVoiceStatus)
        {
            StatusVisible = visible => { if (GodotObject.IsInstanceValid(status)) status.Visible = !visible; }
        }, 362, (int)numberLabel.Position.Y - 4, 72, 36);
        idVoice.ActivityChanged += Dispatch;
        id.TreeExiting += () => idVoice.ActivityChanged -= Dispatch;
        numberLabel.ItemRectChanged += () => idVoice.Position = numberLabel.Position + new Vector2(174, -4);
        status.ItemRectChanged += () => idVoiceStatus.Position = status.Position;
        idVoice.Register(id, "Номер заявки", () =>
        {
            var source = episode;
            int capturedRole = role, capturedScope = section.Selected, capturedIssuer = issuer.Selected,
                capturedResource = resource.Selected, capturedRecipient = recipient.Selected, capturedTask = destination.Selected;
            string? item = SelectedBalance()?.Item.Id;
            return (() => ReferenceEquals(source, episode) && role == capturedRole && section.Selected == capturedScope &&
                issuer.Selected == capturedIssuer && resource.Selected == capturedResource && recipient.Selected == capturedRecipient &&
                destination.Selected == capturedTask && SelectedBalance()?.Item.Id == item,
                $"Номер заявки · {issuer.Text} → {SelectedRecipient()}");
        });

        orders.ItemSelected += _ => Render();
        if (actor != null && reserveSelections.TryGetValue(actor, out var previous) &&
            ReferenceEquals(ledger.Last, previous.Reply) &&
            ledger.Balances.FirstOrDefault(b => b.Item.Id == previous.Item) is { } balance)
        {
            section.Select(Array.IndexOf(scopes, (balance.Item.Warehouse, balance.Item.Scope)));
            ChooseSection(previous.Item, orderId: previous.Reply.Id);
        }
        else ChooseSection();
        if (!resource.Disabled) resource.GrabFocus();
        else if (!read.Disabled) read.GrabFocus();
    }

    private void ReserveInfo(RichTextLabel info, int tab, bool world, StockView ledger, StockBalance? balance,
        StockRequest? request, StockDestination? draft, string amount, string issuer)
    {
        info.Clear();
        void Heading(string text)
        {
            info.PushColor(Teal);
            info.PushFont(bold);
            info.AddText(text + "\n");
            info.Pop();
            info.Pop();
        }
        void Line(string text) => info.AddText(text + "\n");
        void Hint(string text, string detail)
        {
            info.PushHint(detail);
            info.PushColor(Teal);
            Line(text);
            info.Pop();
            info.Pop();
        }

        if (tab != 0)
        {
            if (tab == 1) ReserveRequests(ledger, world, Heading, Line);
            else if (world && tab == 2) ReserveJobs(Heading, Line);
            else if (world && tab == 3) ReservePeople(Heading, Line);
            return;
        }
        if (balance == null)
        {
            Heading(world ? "Нет запасов для выдачи" : "Сведений о запасе нет");
            Line(world ? "Состав резерва задаётся при подготовке сценария."
                : $"Здесь появятся сведения, которые получит «{perspectives[role]?.Actor}». Запросите отчёт и продолжите бой для доставки ответа.");
        }
        else
        {
            var item = balance.Item;
            Heading($"{StockItem.Label(item.Kind)}   /   {item.Id}");
            Line($"{item.Warehouse}   ·   {(world ? "Состояние" : "Отчёт")} на {ReserveDuration(balance.ObservedUs)} от начала");
            if (!world) Line($"Полученные сведения: {ReportAge(balance.ObservedUs)}. Текущее состояние может отличаться.");
            Line($"На складе {balance.Stored} {item.Unit}   ·   Резерв {balance.Reserved}   ·   Свободно {balance.Free}");
            if (item.Spare is { } spare)
            {
                Line($"Экземпляр {spare.Serial}   ·   Прочность {spare.Durability:0.##}");
                if (item.Kind == StockKind.Battery) Line($"Заряд {spare.EnergyUj / 3_600_000_000m:0.###} Вт·ч");
                if (spare.OutageUntilUs > balance.ObservedUs) Line($"Отказ до {At(spare.OutageUntilUs)}");
            }
            if (draft != null && request == null)
            {
                Heading("\nВыбрано для новой заявки");
                Line($"{issuer} → {draft.Recipient}   ·   {amount} {item.Unit}");
                if (draft.WorkId != null)
                {
                    Hint(draft.Service ?? "Работа с компонентом", draft.Label);
                    Line("Поставка относится к этой работе. Состояние других компонентов, заряд и боекомплект проверяются отдельно.");
                }
            }
            if (request != null)
            {
                var o = request.Order;
                Heading($"\n{request.StageLabel(item.Kind)}   ·   {ReserveDuration(request.ChangedUs)} от начала");
                Line($"С известного изменения прошло {ReserveDuration(episode.NowUs - request.ChangedUs)}.");
                Line($"{o.Id}   ·   {request.Author} → {o.Recipient}");
                if (request.ReturnFrom != null)
                    Line("Машина ещё не выехала. Если склад получит отмену до отправки, она останется на месте.");
                if (request.Exchange is { } swap)
                {
                    Line($"{request.Service?.WorkId}   ·   {At(swap.AtUs)}   ·   {request.Service?.Worker}");
                    Line($"Установили «{swap.InstalledSerial}», сняли «{swap.RemovedSerial}».");
                    Line(request.Stage == StockStage.Returned
                        ? $"Снятую деталь принял «{o.Warehouse}»."
                        : $"«{o.Warehouse}» ещё не принял снятую деталь.");
                }
                else
                {
                    if ((request.Service?.WorkId ?? o.WorkId) is { } workId)
                    {
                        var task = ledger.Destinations.FirstOrDefault(d => d.Item == o.Item &&
                            d.Recipient == o.Recipient && d.WorkId == workId);
                        Hint($"Работа · {task?.Service ?? "Обслуживание компонента"}", $"Номер работы · {workId}");
                    }
                    if (item.Spare != null && request.Service != null &&
                        request.Stage is StockStage.Returning or StockStage.Returned)
                        Line("Сведений о выполненной замене нет.");
                    if (request.RepairSerial != null && request.Stage != StockStage.Used)
                        Line($"Ремонт на складе · {request.RepairSerial}");
                    if ((request.Stage == StockStage.Arrived || request.Stage == StockStage.Used && request.RepairSerial != null)
                        && request.Service?.Worker is { } technician)
                        Line(request.Service.Working ? $"Техник · {technician}" : $"Запрошен техник · {technician}");
                }
                if (request is { Stage: StockStage.Used, RepairSerial: { } serial })
                {
                    var slot = ledger.Destinations.FirstOrDefault(d => d.Item == o.Item && d.WorkId == o.WorkId)?.RepairSlot;
                    if (ledger.Balances.FirstOrDefault(b => b.Item.Id == slot) is { Item.Spare: { } part } current &&
                        part.Serial == serial && current.ObservedUs >= request.ChangedUs)
                        Line($"{SpareStatus(ledger, current)} · прочность {part.Durability:0.##}");
                    else Line($"«{serial}» · Состояние этой детали на складе не подтверждено.");
                }
                string action = item.Kind switch
                {
                    StockKind.Person => "Потери",
                    StockKind.Fuel or StockKind.Light => "Загружено",
                    _ => "Израсходовано"
                };
                if (item.Spare == null)
                    Line($"По заявке {o.Quantity} {item.Unit}   ·   {action} {o.Quantity - request.Remaining}   ·   Осталось {request.Remaining} {item.Unit}");
                if (request.Reason != null)
                {
                    // Working reports carry routine start/handover details. Keep the
                    // exact reported deadline and identity available without parsing it.
                    if (request is { Stage: StockStage.Arrived, Service.Working: true })
                        Hint("Подробности работы · наведите курсор", request.Reason);
                    else Line(request.Reason);
                }
                string nextStep = request.Stage switch
                {
                    StockStage.Reserved or StockStage.Preparing or StockStage.Transit =>
                        "Продолжите бой: запас ещё не готов к использованию у получателя.",
                    StockStage.Arrived when request.Service != null =>
                        world ? "Доставка завершена. Продолжите бой для обслуживания; очередь и исполнитель показаны выше."
                        : "По отчёту доставка завершена. Для текущей очереди, техника и результата запросите отчёт и продолжите бой.",
                    StockStage.Returning => "Продолжите бой для возврата. Склад сможет выдать остаток только после приёмки.",
                    _ => "Для актуального результата запросите отчёт и продолжите бой для доставки ответа."
                };
                if (world && request.Stage is StockStage.Ready or StockStage.Returned or StockStage.Cancelled or StockStage.Used)
                    nextStep = "Результат этой заявки учтён. Для новой поставки используйте другой номер.";
                if (!episode.Finished) Line(nextStep);
                if (!world)
                {
                    Line("\nПо ресурсу показаны открытые заявки и только последняя закрытая.");
                    Line("Повтор с тем же номером не создаёт новую поставку.");
                }
                if (world && episode.Trips.FirstOrDefault(t => t.Key == o.Key) is { } trip)
                    Line(TripTiming(trip));
            }
        }
    }

    private string TripTiming(Trip trip) => trip.DueUs is not long due
        ? "На перевозчике · до фактического прибытия"
        : due > episode.NowUs ? $"До окончания этапа {ReserveDuration(due - episode.NowUs)}"
            : $"Таймер этапа истёк в {ReserveDuration(due)} от начала";

    private void ReserveRequests(StockView ledger, bool world, Action<string> heading, Action<string> line)
    {
        if (!world && ledger.Balances.IsEmpty && ledger.Requests.IsEmpty)
        {
            heading("Данных о заявках нет");
            line("Здесь видны только полученные сведения со склада.");
            return;
        }
        if (!world && ledger.Balances.IsEmpty)
        {
            heading("Собственные заявки оператора");
            line("Видны подтверждения этих заявок. Сведения об остатках и право выдачи со склада не предоставлены.");
            foreach (var request in ledger.Requests.OrderByDescending(r => r.ChangedUs))
            {
                var order = request.Order;
                heading($"\n{order.Warehouse}   ·   {order.Item} → {order.Recipient}");
                line($"{order.Id}   ·   {request.StageLabel(null)}   ·   остаток {request.Remaining}");
                line($"Обновлено в {At(request.ChangedUs)}");
                if (request.Reason != null) line(request.Reason);
            }
            return;
        }
        var balances = ledger.Balances.ToDictionary(b => b.Item.Id);
        var trips = world ? episode.Trips.ToDictionary(t => t.Key) : null;
        var open = ledger.Requests.Where(r => r.Stage is not (StockStage.Used or StockStage.Returned or StockStage.Cancelled))
            .OrderBy(r => r.ChangedUs).ToLookup(r => r.Stage == StockStage.Ready);
        heading(world ? "Все склады" : "По полученным сведениям");
        line("Выберите слева склад и ресурс, затем заявку в «По ресурсу».");
        if (world && episode.ResearchNextDelivery() is { } next)
        {
            var order = next.Order;
            heading($"\nДалее по плану   ·   подача в {AtlasUi.ElapsedClock(next.AtUs)} от начала боя");
            line($"{(order.Cancel ? "Запрос на отмену или возврат" : "Заявка")} «{order.Id}»   ·   {next.Author}");
            line($"{order.Warehouse}   ·   {order.Item} → {order.Recipient}");
        }
        Group("Незавершённые поставки", open[false]);
        Group("У получателей", open[true]);

        void Group(string title, IEnumerable<StockRequest> rows)
        {
            heading($"\n{title}   ·   {rows.Count()}");
            foreach (var r in rows)
            {
                var o = r.Order;
                var balance = balances.GetValueOrDefault(o.Item);
                line($"{o.Warehouse}   ·   {o.Item} → {o.Recipient}   ·   {r.StageLabel(balance?.Item.Kind)}");
                line($"{r.Author}   ·   {o.Id}   ·   остаток {r.Remaining} {balance?.Item.Unit}");
                string time = $"Обновлено в {At(r.ChangedUs)}";
                if (!world && balance != null) time += $"   ·   отчёт: {ReportAge(balance.ObservedUs)}";
                else if (r.ChangedUs < episode.NowUs)
                {
                    long elapsed = episode.NowUs - r.ChangedUs;
                    time += $"   ·   {ReserveDuration(elapsed)} назад";
                }
                if (trips != null && trips.TryGetValue(o.Key, out var trip)) time += $"   ·   {TripTiming(trip)}";
                line(time);
                if (r.Reason != null) line(r.Reason);
                line("");
            }
        }
    }

    private void ReserveJobs(Action<string> heading, Action<string> line)
    {
        var jobs = episode.Jobs.ToLookup(j => (j.Stage, j.HandoverUntilUs != null));
        if (jobs.Count == 0) heading("Работ нет");
        Group("В очереди", WorkStage.Waiting);
        Group("Передача работы", WorkStage.Working, transfer: true);
        Group("В работе", WorkStage.Working);
        Group("Завершено", WorkStage.Completed);
        Group("Отменено", WorkStage.Cancelled);

        void Group(string title, WorkStage stage, bool transfer = false)
        {
            var rows = jobs[(stage, transfer)];
            if (!rows.Any()) return;
            heading($"{title}   ·   {rows.Count()}");
            foreach (var j in rows)
            {
                var w = j.Order;
                var side = episode.Scenario.WorkSites.Single(s => s.Id == w.Site).Side;
                string kind = WorkOrder.Label(w.Kind);
                line($"{TeamPresentation.Name(side)} · {w.Vehicle} · {w.Id}" + (w.Id == kind ? "" : $" · {kind}"));
                if (stage is WorkStage.Completed or WorkStage.Cancelled)
                {
                    line($"{title} в {ReserveDuration(j.EndUs!.Value)} от начала" + (j.Worker == null ? "" : $" · {j.Worker}"));
                    if (j.Reason != null) line(j.Reason);
                    continue;
                }

                string age = $"С постановки прошло {ReserveDuration(episode.NowUs - j.QueuedUs)}";
                if (stage == WorkStage.Waiting)
                {
                    line(age + (j.RequestedWorker == null ? " · автовыбор" : $" · запрошен техник {j.RequestedWorker}"));
                    if (j.Reason != null) line(j.Reason);
                }
                else
                {
                    line($"{age} · по плану ещё {ReserveDuration(j.EndUs!.Value - episode.NowUs)}");
                    line(j.HandoverUntilUs is long until
                        ? $"{j.PreviousWorker} → {j.Worker} · передача ещё {ReserveDuration(until - episode.NowUs)}"
                        : $"Исполнитель · {j.Worker}");
                }
            }
            line("");
        }
    }

    private void ReservePeople(Action<string> heading, Action<string> line)
    {
        var sides = episode.People.ToLookup(p => p.Side);
        if (sides.Count == 0)
        {
            heading("Сотрудников нет");
            return;
        }

        var profiles = episode.Scenario.Personnel().ToDictionary(p => p.Id);
        var transfers = episode.Jobs.Where(j => j.HandoverUntilUs != null)
            .ToDictionary(j => j.Worker!, j => j.Order.Id);
        foreach (var side in sides)
        {
            heading($"{TeamPresentation.Name(side.Key)}   /   Сейчас   ·   отдых по плану от начала боя");
            foreach (var p in side)
            {
                var profile = profiles[p.Id];
                string place = p.InStock && p.Reservation == null ? "на складе" : p.Vehicle ?? "вне карты";
                string duty = transfers.TryGetValue(p.Id, out var job) ? $"Приём работы · {job}"
                    : p.Job ?? PersonProfile.Label(p.Duty);
                line($"{p.Id}{(profile.Technician ? " · техник" : "")} · {place} · {duty}" +
                    (p.Reservation == null ? "" : $" · заявка {p.Reservation}"));
                if (p.LostUs != null) continue;

                var rest = profile.Rest.FirstOrDefault(r => r.EndUs > episode.NowUs);
                string plan = "";
                if (rest != null)
                {
                    bool started = rest.StartUs <= episode.NowUs;
                    long us = started ? rest.EndUs : rest.StartUs;
                    string time = us < 3_600_000_000 ? Seconds(us) : AtlasUi.ElapsedClock(us);
                    plan = $" · {(rest.Sleep ? "сон" : "перерыв")} {(started ? "до" : "с")} {time}";
                }
                line($"Утомление {p.Fatigue * 100:0.###} % · недосып {p.SleepDebt * 100:0.###} %{plan}");
            }
            line("");
        }

        if (episode.Scenario.WorkOrders.Length > 0)
        {
            heading("Срок обслуживания");
            line("При назначении к оставшейся норме добавляются половина утомления, четверть недосыпа и 25 % ночью (18:00–06:00).");
            line("Время передачи учитывается отдельно. Сроки смотрите на вкладке «Работы».\n");
        }
        line(WorkloadNote);
        foreach (var side in sides)
        {
            heading($"\n{TeamPresentation.Name(side.Key)}   /   За бой");
            foreach (var p in side)
            {
                line($"{p.Id} · работа {Hours(p.OnMapWorkUs + p.OffMapWorkUs)} · эквивалент при полной нагрузке {Hours(p.EffortUs)}");
                line($"Ожидание {Hours(p.WaitUs)} · перерыв {Hours(p.BreakUs)} · сон {Hours(p.SleepUs)}");
            }
        }
    }
}
