using Godot;

namespace Nrtk;

public partial class Workshop
{
    private int provisionTab, provisionRow;

    private void Provision()
    {
        var warehouse = scenario.Boards.FirstOrDefault(b => b.Side == Side)?.Address;
        void WithWarehouse(Action<string> draw)
        {
            if (warehouse != null) draw(warehouse);
            else NeedWarehouse();
        }
        (string Name, Action Draw)[] pages =
        [
            ("Склад и резерв", () => WithWarehouse(StockForm)),
            ("Маршруты", () => WithWarehouse(RouteForm)),
            ("Расписание поставок", () => WithWarehouse(DeliveryForm)),
            ("Мастерские", WorkshopForm),
            ("Работы", WorkForm),
            ("Окна внешней сети", NetworkForm),
            ("Внешнее наблюдение", () => WithWarehouse(s => ServiceForm(s, true))),
            ("Внешние воздействия", () => WithWarehouse(s => ServiceForm(s, false))),
        ];
        Labeled("Снабжение", Navigate("ProvisionSection", pages.Select(p => p.Name), provisionTab,
            i => { provisionTab = i; provisionRow = 0; }));
        pages[provisionTab].Draw();
    }

    private void StockForm(string warehouse)
    {
        var items = scenario.Stock.Where(i => i.Warehouse == warehouse).ToArray();
        var kinds = Enum.GetValues<StockKind>();
        string Label(StockItem i) => $"{i.Id} · {StockItem.Label(i.Kind)} · {i.Quantity} {i.Unit}";
        if (provisionRow >= items.Length + kinds.Length) provisionRow = 0;
        Labeled($"Запас · {warehouse}", Navigate("StockItem",
            [.. items.Select(Label), .. kinds.Select(k => $"+ {StockItem.Label(k)}")], provisionRow, i => provisionRow = i));
        var current = items.ElementAtOrDefault(provisionRow);
        var kind = current?.Kind ?? kinds[provisionRow - items.Length];
        bool operatorPost = current is { Kind: StockKind.Person } && People.Contains(current.Id);
        if (current != null)
            form.AddChild(Removal("Убрать из запаса", () =>
            {
                if (scenario.WorkOrders.Any(w => w.Item == current.Id || w.Kind == WorkKind.RepairStock && w.Part == current.Id) ||
                    scenario.Deliveries.Any(d => d.Order.Item == current.Id))
                    throw new InvalidDataException("Сначала уберите эту позицию из работ и расписания поставок.");
                provisionRow = 0;
                string? message = null;
                if (kind == StockKind.Person)
                {
                    var start = operatorPost ? "на удалённом посту. Управление назначают отдельно" : "вне карты";
                    message = $"«{current.Id}» начнёт бой {start}. Вернуть в запас — «Отменить правку». Черновик сохранён.";
                }
                UpdatePlan(scenario with { Stock = scenario.Stock.Where(i => i != current).ToArray() }, draftMessage: message);
            }));

        var scopes = scenario.Permissions.Where(p => p.Key.Kind == PermissionKind.IssueStock && p.Key.Endpoint == warehouse)
            .Select(p => p.Key.Scope!).Union(items.Select(i => i.Scope)).ToArray();
        if (scopes.Length == 0)
        {
            Note("Создайте раздел запаса для ответственного актора в «Полномочия» → «Выдача запасов».");
            form.AddChild(Act("Настроить выдачу запасов", OpenStockRights));
            return;
        }
        var scope = SelectField("Раздел выдачи", scopes, current == null ? 0 : Array.IndexOf(scopes, current.Scope));
        LineEdit? name = null, amount = null, mass = null;
        OptionButton? member = null;
        Func<string, Spare>? spare = null;
        if (kind is StockKind.Person or StockKind.Equipment)
        {
            bool crew = kind == StockKind.Person;
            if (current == null)
            {
                var available = crew ? scenario.ReservePersonnel(Side) :
                    scenario.Vehicles.Where(v => v.Side == Side && v.Mount == null &&
                        !scenario.SupplyRoutes.Any(r => r.Carrier?.Vehicle == v.Vehicle) &&
                        !scenario.Personnel().Any(p => p.Vehicle == v.Vehicle)).Select(v => v.Vehicle);
                var choices = available.Except(scenario.Stock.Select(i => i.Id)).ToArray();
                if (choices.Length == 0)
                {
                    Note(crew ? "Нужен техник без актора или удалённый оператор без начальных задач и назначений. В «Люди и смены» выберите «Вне карты»."
                        : "Нужна машина без людей, без носителя и без назначения перевозчиком.");
                    return;
                }
                member = SelectField(crew ? "Сотрудник" : "Экземпляр", choices, 0);
            }
            if (!crew)
                Note("Техника поступит на карту в точке из «Состав и размещение». Вне запаса она начинает бой на карте.");
            else if (current == null)
                Note("Маршрут техника ведёт к машине. Для оператора укажите его собственный адрес. После прибытия для приёма управления нужны допуск и время на подготовку смены.");
            else if (operatorPost)
                Note("Если убрать оператора из запаса, он начнёт бой на удалённом посту. Управление назначают отдельно. " +
                    "Для поставки укажите адрес самого оператора. После прибытия для приёма управления нужны допуск и время на подготовку смены.");
            else
                Note("Если убрать техника из запаса, он начнёт бой вне карты. Там он сможет брать работы, если свободен и есть мастерская. " +
                    "Для доставки на борт оставьте его в запасе и укажите машину получателем.");
        }
        else
        {
            if (current == null) name = Entry("Название позиции", "");
            if (kind is StockKind.Module or StockKind.Battery)
            {
                spare = SpareFields(kind, current?.Spare);
                if (spare == null) return;
            }
            else
            {
                bool fuel = kind == StockKind.Fuel;
                amount = NumericEntry(fuel ? "Количество, мл" : "Количество, шт.", (current?.Quantity ?? 1).ToString());
                mass = NumericEntry(fuel ? "Масса 1 мл, кг" : "Масса 1 шт., кг", current?.UnitKg.ToString() ?? "0");
                Note("Для перевозки машиной укажите массу единицы. При нулевой массе доступна только доставка по времени.");
            }
        }
        Note("Права на раздел задаются в «Полномочия» → «Выдача запасов». Для поставки нужен маршрут.");
        readPlan = () =>
        {
            string id = current?.Id ?? member?.Text ?? name!.Text.Trim();
            if (id == "" || scenario.Stock.Any(i => i != current && i.Id == id))
                throw new InvalidDataException("Укажите свободное название позиции, уникальное для обеих сторон.");
            int count = amount == null ? 1 : Parse<int>(amount.Text, "Количество");
            if (count <= 0) throw new InvalidDataException("Укажите положительное количество.");
            double kg = mass == null ? 0 : Parse<double>(mass.Text, "Масса единицы");
            if (kg < 0 || !double.IsFinite(kg * count)) throw new InvalidDataException("Проверьте массу единицы запаса.");
            var item = new StockItem(id, warehouse, scope.Text, kind, count, spare?.Invoke(id)) { UnitKg = kg };
            if (current?.UnitKg > 0 && kg == 0 && scenario.Deliveries.Any(d =>
                d.Order.Item == id && CarrierFor(warehouse, d.Order.Recipient) != null))
                throw new InvalidDataException("Для запланированной перевозки нужна положительная масса единицы.");
            if (current == null) provisionRow = items.Length;
            UpdatePlan(scenario with { Stock = current == null ? [.. scenario.Stock, item] :
                scenario.Stock.Select(i => i == current ? item : i).ToArray() });
        };
    }

    private Func<string, Spare>? SpareFields(StockKind kind, Spare? current)
    {
        bool battery = kind == StockKind.Battery;
        var parts = (from b in ReadyBuilds
                     let active = scenario.Vehicles.Any(v => v.Side == Side && v.BuildId == b.Id && v.Version == b.Version)
                     from p in b.Design.Parts
                     where active || current?.Model == WorkOrder.Model(b, p.Id)
                     where (p.Profile.Kind == PartKind.Battery) == battery && WorkOrder.MountAllows(b, p, WorkKind.Replace)
                     select (Build: b, Part: p, Model: WorkOrder.Model(b, p.Id))).ToArray();
        if (parts.Length == 0)
        {
            Note("В составе стороны нет подходящих сменных частей. Проверьте сборки в «Состав и размещение».");
            return null;
        }
        var version = SelectField("Сборка и сменная часть", parts.Select(p =>
            $"{Caption(p.Build)} · {WorkshopNames.Part(p.Build.Design, p.Part.Id)} · {Kg(p.Part.Profile.MassKg)}"),
            current == null ? 0 : Array.FindIndex(parts, p => p.Model == current.Model));
        if (version.Selected < 0) Note("Нет прежней версии в составе стороны. Выберите другую часть или верните сборку.");
        var durability = NumericEntry("Прочность, ед.", current?.Durability.ToString() ?? "");
        var energy = NumericEntry(battery ? "Заряд, Дж" : "Энергия топлива, Дж", (current?.EnergyUj / 1_000_000m)?.ToString() ?? "");
        durability.AddThemeColorOverride("font_placeholder_color", Muted);
        energy.AddThemeColorOverride("font_placeholder_color", Muted);
        var outage = NumericEntry("Отказ до, с от начала", Seconds(current?.OutageUntilUs ?? 0), NumericVoiceKind.Seconds);
        void Limits()
        {
            if (version.Selected < 0) return;
            var (build, part, _) = parts[version.Selected];
            durability.PlaceholderText = $"По сборке · {part.Profile.Resistance.Durability}";
            ((Control)energy.GetParent()).Visible = Initial(part, build) > 0;
            energy.PlaceholderText = $"По сборке · {Initial(part, build) / 1_000_000m}";
        }
        Limits();
        version.ItemSelected += _ => Limits();
        Note("Пустые поля прочности и энергии означают начальные значения сборки.");
        return id =>
        {
            if (version.Selected < 0) throw new InvalidDataException("Выберите сборку и сменную часть.");
            var (build, part, model) = parts[version.Selected];
            double max = part.Profile.Resistance.Durability;
            decimal limit = Initial(part, build);
            double hp = string.IsNullOrWhiteSpace(durability.Text) ? max : Parse<double>(durability.Text, "Прочность");
            decimal charge = limit == 0 || string.IsNullOrWhiteSpace(energy.Text) ? limit : Parse<decimal>(energy.Text, "Заряд") * 1_000_000m;
            long until = Micros(outage, "Отказ до");
            if (hp < 0 || hp > max) throw new InvalidDataException($"Укажите прочность от 0 до {max} ед.");
            if (until < 0) throw new InvalidDataException("Время отказа не может быть отрицательным.");
            if (charge < 0 || charge > limit) throw new InvalidDataException($"Укажите энергию от 0 до {limit / 1_000_000m} Дж.");
            return new(current?.Serial ?? id, model, hp, charge, until);
        };

        static decimal Initial(Part part, Build build)
        {
            var power = part.Profile.Power ?? PowerProfile.Standard(part.Profile.Kind, build.Assembly);
            return power.CapacityUj + power.FuelMl * power.JoulesPerMl * 1_000_000m;
        }
    }
}
