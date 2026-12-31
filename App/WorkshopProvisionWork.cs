using Godot;

namespace Nrtk;

public partial class Workshop
{
    private void WorkshopForm()
    {
        var sites = scenario.WorkSites.Where(s => s.Side == Side).ToArray();
        provisionRow = Math.Min(provisionRow, sites.Length);
        Labeled($"Мастерская · {TeamPresentation.Name(Side)}", Navigate("WorkSite", [.. sites.Select(s => s.Id), "+ Новая мастерская"],
            provisionRow, i => provisionRow = i));
        var current = sites.ElementAtOrDefault(provisionRow);
        var name = current == null ? Entry("Название мастерской", "") : null;
        var slots = NumericEntry("Рабочих мест, шт.", (current?.Slots ?? 1).ToString());
        var transfer = NumericEntry("Передача работы, с", Seconds(current?.HandoverUs ?? 0), NumericVoiceKind.Seconds);
        Note("При 0 с техник должен успеть до отдыха. После перерыва продолжает тот же техник, при его потере работу начинают заново. При передаче сменщик сначала принимает работу, затем продолжает с места остановки.");
        var location = SelectField("Где работает техник", ["Вне карты", .. Fleet], Array.IndexOf(Fleet, current?.Vehicle) + 1);
        Note("На каждую работу нужен свободный техник в выбранном месте. Квалификация и место работы задаются в «Люди и смены».");
        if (current != null)
            form.AddChild(Removal("Удалить мастерскую", () =>
            {
                if (scenario.WorkOrders.Any(w => w.Site == current.Id))
                    throw new InvalidDataException("Сначала перенесите или удалите работы этой мастерской.");
                UpdatePlan(scenario with { WorkSites = scenario.WorkSites.Where(s => s != current).ToArray() });
            }));
        readPlan = () =>
        {
            string id = current?.Id ?? name!.Text.Trim();
            if (id == "" || scenario.WorkSites.Any(s => s != current && s.Id == id))
                throw new InvalidDataException("Укажите свободное название мастерской.");
            int capacity = Parse<int>(slots.Text, "Рабочих мест");
            if (capacity <= 0) throw new InvalidDataException("Нужно хотя бы одно рабочее место.");
            long handover = Micros(transfer, "Передача работы");
            if (handover < 0) throw new InvalidDataException("Время передачи работы не может быть отрицательным.");
            var next = new WorkSite(id, Side, capacity, location.Selected == 0 ? null : location.Text, handover);
            UpdatePlan(scenario with { WorkSites = current == null ? [.. scenario.WorkSites, next] :
                scenario.WorkSites.Select(s => s == current ? next : s).ToArray() });
        };
    }

    private void WorkForm()
    {
        var sites = scenario.WorkSites.Where(s => s.Side == Side).Select(s => s.Id).ToArray();
        if (sites.Length == 0) { Note("Сначала добавьте мастерскую этой стороны."); return; }
        var jobs = scenario.WorkOrders.Where(w => sites.Contains(w.Site)).ToArray();
        provisionRow = Math.Min(provisionRow, jobs.Length);
        string Label(WorkOrder w)
        {
            string step = "";
            if (scenario.Stock.Any(i => i.Kind == StockKind.Equipment && i.Id == w.Item))
            {
                var intake = jobs.Where(j => j.Item == w.Item).ToArray();
                step = $"Приёмка {Array.IndexOf(intake, w) + 1}/{intake.Length} · ";
            }
            return $"{step}{w.Id} · {WorkOrder.Label(w.Kind)} · {w.Vehicle}";
        }
        Labeled($"Работа · {TeamPresentation.Name(Side)}", Navigate("WorkOrder", [.. jobs.Select(Label), "+ Новая работа"],
            provisionRow, i => provisionRow = i));
        var current = jobs.ElementAtOrDefault(provisionRow);
        var name = current == null ? Entry("Название работы", "") : null;
        var site = SelectField("Мастерская", sites, current == null ? 0 : Array.IndexOf(sites, current.Site));
        var warehouse = scenario.Boards.FirstOrDefault(b => b.Side == Side)?.Address;
        var fleet = Fleet;
        var vehicle = SelectField("Обслужить", fleet, current == null ? 0 : Array.IndexOf(fleet, current.Vehicle));
        var kinds = Enum.GetValues<WorkKind>();
        var kind = SelectField("Вид работы", kinds.Select(WorkOrder.Label), Array.IndexOf(kinds, current?.Kind ?? WorkKind.Inspect));
        var target = SelectField("Часть · поставка", [], -1);
        var time = NumericEntry("Базовое время, с", Seconds(current?.DurationUs ?? 1_000_000), NumericVoiceKind.Seconds);
        var hint = Text("", 15, Muted);
        hint.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        form.AddChild(hint);
        var catalog = new Catalog(supplied.Format, ReadyBuilds);
        var items = scenario.Stock.Where(i => scenario.Boards.Any(b => b.Side == Side && b.Address == i.Warehouse)).ToArray();
        var options = new List<(string Part, string? Item)>();
        void Choices()
        {
            target.Clear();
            options.Clear();
            var operation = kinds[kind.Selected];
            ((Control)vehicle.GetParent()).Visible = operation != WorkKind.RepairStock;
            if (operation == WorkKind.RepairStock)
            {
                if (warehouse == null) { hint.Text = "Сначала добавьте склад."; return; }
                foreach (var (slot, kit) in scenario.BenchOptions(warehouse, catalog))
                {
                    options.Add((slot.Id, kit.Id));
                    target.AddItem($"{slot.Id} · {kit.Id}");
                }
                if (options.Count != 0)
                    target.Select(current?.Kind == operation ? options.IndexOf((current.Part, current.Item)) : 0);
                hint.Text = options.Count == 0 ? "Нужны батарея или модуль и материал в одном разделе склада." :
                    $"Выберите мастерскую вне карты. Для передачи одной единицы материала задайте маршрут «{warehouse}» → «{warehouse}» в режиме «На складе · только ремонт». " +
                    "Заявка резервирует повреждённый экземпляр. Ремонт восстановит прочность, заряд останется прежним.";
                return;
            }
            if (scenario.Vehicles.FirstOrDefault(v => v.Vehicle == vehicle.Text) is not { } unit ||
                catalog.Builds.FirstOrDefault(b => b.Id == unit.BuildId && b.Version == unit.Version) is not { } build)
            {
                hint.Text = "Выберите доступную версию в «Состав и размещение».";
                return;
            }
            bool reserve = scenario.Stock.Any(i => i.Kind == StockKind.Equipment && i.Id == unit.Vehicle);
            foreach (var part in build.Design.Parts)
            foreach (var item in items.Cast<StockItem?>().Prepend(null))
            {
                if (item == null && reserve || !WorkOrder.Accepts(build, part, operation, item, unit.Vehicle, catalog)) continue;
                options.Add((part.Id, item?.Id));
                target.AddItem($"{WorkshopNames.Part(build.Design, part.Id)} · {item?.Id ?? "без поставки"}");
            }
            int index = current != null && current.Kind == operation && current.Vehicle == unit.Vehicle
                ? options.IndexOf((current.Part, current.Item)) : 0;
            if (options.Count > 0) target.Select(index);
            hint.Text = operation switch
            {
                WorkKind.Repair => "На ремонт уходит одна единица материала со склада.",
                WorkKind.Replace => "Нужна часть с теми же характеристиками и разъёмами. Снятая часть возвращается на склад.",
                WorkKind.Install => "Для установки нужен закрепляемый груз на борту.",
                WorkKind.Charge => "Для зарядки нужны батарея с подключением питания и доступная мощность.",
                _ => "Проверка завершается только на исправной части."
            };
            if (options.Count == 0) hint.Text = "Нет подходящей части или свободного запаса. " + hint.Text;
            else if (index < 0) hint.Text = "Прежняя часть или поставка не подходит. Выберите другую.";
            if (operation is WorkKind.Repair or WorkKind.Replace)
                hint.Text += " Если запас подходит для нескольких работ, выберите одну в заявке на поставку.";
            if (reserve && operation is WorkKind.Install or WorkKind.Charge or WorkKind.Inspect)
            {
                hint.Text += " Приёмка идёт по порядку списка. Новая работа встанет в конец. Машина готова после последнего этапа.";
                var required = build.Design.Parts.SelectMany(p => p.Profile.IntakeWork()
                    .Select(k => $"{WorkshopNames.Part(build.Design, p.Id)} · {WorkOrder.Label(k)}"));
                string list = string.Join(", ", required);
                if (list.Length > 0) hint.Text += $" Обязательные работы — {list}.";
            }
        }
        Choices();
        vehicle.ItemSelected += _ => Choices();
        kind.ItemSelected += _ => Choices();
        Note("Работа без поставки ставится в очередь при старте. Для работы с поставкой нужна заявка по расписанию или в бою. Утомление и ночь увеличивают время.");
        if (current != null) form.AddChild(Removal("Удалить работу", () =>
            UpdatePlan(scenario with { WorkOrders = scenario.WorkOrders.Where(w => w != current).ToArray() })));
        readPlan = () =>
        {
            string id = current?.Id ?? name!.Text.Trim();
            if (id == "" || scenario.WorkOrders.Any(w => w != current && w.Id == id))
                throw new InvalidDataException("Укажите свободное название работы.");
            long duration = Micros(time, "Базовое время");
            if (duration <= 0) throw new InvalidDataException("Укажите положительное время работы.");
            if (target.Selected < 0) throw new InvalidDataException("Выберите совместимую часть и поставку.");
            var (part, item) = options[target.Selected];
            var operation = kinds[kind.Selected];
            var recipient = operation == WorkKind.RepairStock ? warehouse! : vehicle.Text;
            if (operation == WorkKind.RepairStock && scenario.WorkSites.Single(s => s.Id == site.Text).Vehicle != null)
                throw new InvalidDataException("Для складского ремонта выберите мастерскую вне карты.");
            if (operation != WorkKind.RepairStock && item != null &&
                !items.Any(i => i.Id == item && i.Kind == StockKind.Equipment) &&
                scenario.Deliveries.Any(d => d.Order.Item == item && d.Order.Recipient != recipient &&
                    !jobs.Any(w => w != current && w.Item == item && w.Vehicle == d.Order.Recipient)))
                throw new InvalidDataException("В расписании выберите получателем этой поставки обслуживаемую машину.");
            var job = new WorkOrder(id, site.Text, recipient, part, operation, duration, item);
            UpdatePlan(scenario with { WorkOrders = current == null ? [.. scenario.WorkOrders, job] :
                scenario.WorkOrders.Select(w => w == current ? job : w).ToArray() });
        };
    }
}
