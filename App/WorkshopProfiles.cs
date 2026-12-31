namespace Nrtk;

public partial class Workshop
{
    private Func<Build> Functions()
    {
        var p = Current.Profile;
        var control = InputField("Управление", p.Control, true);
        var service = InputField("Обслуживание", p.Maintenance, true);
        Hint("Эти описания служат для справки. Работу определяют функции и подключённые линии.");
        var possible = Enum.GetValues<FunctionKind>().Where(f => AssemblyDesign.Supports(p.Kind, f));
        string Label(FunctionKind f) => f switch
        {
            FunctionKind.Camera => "Наблюдение", FunctionKind.Drive => "Движение",
            FunctionKind.Controller => "Контроль", FunctionKind.Payload => "Применение нагрузки",
            FunctionKind.Radio => "Связь", _ => throw new ArgumentOutOfRangeException()
        };
        var functions = possible.ToDictionary(f => f, f => Tick(Label(f), p.Functions.Contains(f)));
        var cradle = p.Kind == PartKind.Module ? Tick("Узел отделения аппарата", p.LaunchCradle) : null;
        if (cradle != null)
            Hint("Нужны одно свободное съёмное крепление, питание с расходом выше нуля и управление от контроллера.");
        var slots = p.Functions.Contains(FunctionKind.Controller) ? Number("Решений за интервал", draft.ComputeSlots) : null;
        if (slots != null)
            Hint("Каждый вызов бортовой программы расходует единицу лимита, даже если программа не выдала команду. Остальные программы ждут своей очереди.");

        var required = p.IntakeWork().ToHashSet();
        var choices = new[] { WorkKind.Install, WorkKind.Charge, WorkKind.Inspect }
            .Where(k => required.Contains(k) || WorkOrder.CanRequire(draft, Current, k)).ToArray();
        if (choices.Length > 0)
            Hint("Обязательно при вводе из резерва. Добавьте отмеченные этапы в «Работы» для каждой резервной машины.");
        var duties = choices.ToDictionary(k => k, k => Tick(WorkOrder.Label(k), required.Contains(k)));
        return () =>
        {
            var enabled = functions.Where(x => x.Value.ButtonPressed).Select(x => x.Key).ToArray();
            int limit = slots != null && enabled.Contains(FunctionKind.Controller) ? slots() : draft.ComputeSlots;
            if (slots != null && limit <= 0) throw new ArgumentException("Укажите хотя бы одно решение за интервал.");
            var edited = p with
            {
                Control = control.Text, Maintenance = service.Text,
                Functions = enabled.ToHashSet().SetEquals(p.Functions) ? p.Functions : enabled,
                LaunchCradle = cradle?.ButtonPressed ?? p.LaunchCradle,
                InstallOnIntake = duties.GetValueOrDefault(WorkKind.Install)?.ButtonPressed == true,
                ChargeOnIntake = duties.GetValueOrDefault(WorkKind.Charge)?.ButtonPressed == true,
                InspectOnIntake = duties.GetValueOrDefault(WorkKind.Inspect)?.ButtonPressed == true
            };
            var next = edited == p ? draft : Update(edited);
            return next with { ComputeSlots = limit };
        };
    }

    private Func<Build> Protection()
    {
        var p = Current.Profile;
        var durability = Number("Прочность > 0", p.Resistance.Durability);
        var armor = Number("Общее поглощение   0…1", p.Resistance.Armor);
        var pulse = Optional("Импульс   0…1", p.Resistance.PulseArmor);
        var fragment = Optional("Осколки   0…1", p.Resistance.FragmentArmor);
        Hint("Пустое поле класса означает общее поглощение. Ноль отключает поглощение для этого класса.");
        var outage = Number("Защита от отказа   0…1", p.Resistance.OutageResistance);
        Hint("Поглощение уменьшает урон. Защита от отказа сокращает время отключения.");
        Hint("При столкновении урон зависит от массы и квадрата скорости. Учитывается только превышение порога.");
        var contact = p.Resistance.Contact;
        var threshold = Number("Порог удара, Дж ≥ 0", contact.Tolerance);
        var damage = Number("Урон на 1 Дж ≥ 0", contact.DamagePerSeverity);
        return () => Update(p with { Resistance = p.Resistance with
        {
            Durability = durability(), Armor = armor(), PulseArmor = pulse(), FragmentArmor = fragment(),
            OutageResistance = outage(),
            Contact = new(damage(), threshold())
        } });
    }

    private Func<Build> Power()
    {
        var p = Current.Profile;
        var kind = p.Kind;
        var value = p.Power ?? PowerProfile.Standard(kind, draft.Assembly);
        var capacity = kind == PartKind.Battery ? Micro("Запас, Дж > 0", value.CapacityUj) : null;
        var output = kind is PartKind.Battery or PartKind.Generator or PartKind.Converter ?
            Number("Выдача, Вт > 0", value.OutputWatts) : null;
        var charge = kind == PartKind.Battery ? Number("Зарядка, Вт ≥ 0", value.ChargeWatts) : null;
        var efficiency = kind is PartKind.Battery or PartKind.Converter ?
            Number("КПД, %   1…100", value.EfficiencyPercent) : null;
        var fuel = kind == PartKind.Generator ? Number("Топливо, мл 0…1 млн", value.FuelMl) : null;
        var conversion = kind == PartKind.Generator ? Number("Выработка, Дж/мл > 0", value.JoulesPerMl) : null;
        var idle = kind == PartKind.Generator ? Number("Холостой ход, Вт ≥ 0", value.IdleWatts) : null;
        var demand = kind is PartKind.Controller or PartKind.Module or PartKind.Camera or PartKind.Payload ?
            Number("Потребление, Вт ≥ 0", value.DemandWatts) : null;
        var priority = Number("Приоритет", value.Priority);
        Hint("Чем меньше число, тем раньше подаётся питание. Связь с источником задаётся в «Соединениях».");
        return () => Update(p with { Power = value with
        {
            CapacityUj = capacity?.Invoke() ?? 0, OutputWatts = output?.Invoke() ?? 0,
            ChargeWatts = charge?.Invoke() ?? 0, EfficiencyPercent = efficiency?.Invoke() ?? 100,
            FuelMl = fuel?.Invoke() ?? 0, JoulesPerMl = conversion?.Invoke() ?? 0, IdleWatts = idle?.Invoke() ?? 0,
            DemandWatts = demand?.Invoke() ?? 0, Priority = priority()
        } });
    }

    private Func<Build> Mechanism()
    {
        var p = Current.Profile;
        var j = p.Joint!;
        var axis = Pick(["Поворот", "Подъём", "Лебёдка", "Выдвижение"], (int)j.Axis);
        Hint("Поворот в радианах, подъём, спуск и боковое выдвижение в метрах. Ход включает ноль.");
        var min = Number("Минимум", j.Min);
        var max = Number("Максимум", j.Max);
        var start = Number("Начальное положение", Current.Offset);
        var rate = Number("Скорость, ед/с > 0", j.Rate);
        var watts = Number("Мощность, Вт > 0", j.Watts);
        return () => Update(p with { Joint = new((JointAxis)axis.Selected, min(), max(), rate(), watts()) }, offset: start());
    }

    private Func<Build> Drive()
    {
        var d = draft.Drive;
        Hint("Скорость и расход для всей сборки. Оставьте поля «С нагрузкой» пустыми, чтобы использовать значения без груза.");
        var empty = Number("Без груза, м/с", d.SpeedMps);
        var full = Optional("С нагрузкой, м/с", d.FullSpeedMps);
        var cost = Number("Без груза, Дж/м", d.JoulesPerMeter);
        var costFull = Optional("С нагрузкой, Дж/м", d.FullJoulesPerMeter);
        var turn = Number("Поворот, рад/с", d.TurnRadPerSec);
        var turnCost = Number("На поворот, Дж/рад", d.JoulesPerRadian);
        var radius = Number("Мин. радиус, м ≥ 0", d.MinRadiusM);
        Hint("При нулевом радиусе машина может повернуть на месте. При положительном она поворачивает по дуге в движении.");
        var idle = Number("Базовая мощность, Вт", d.IdleWatts);
        var max = Number("Предел, Вт", d.MaxWatts);
        var uphill = Number("КПД подъёма ≤ 1", d.UphillEfficiency);
        Hint("Предельные уклоны — отношение высоты к расстоянию. При нулевом множителе скорости тяжёлый грунт непроходим.");
        var grade = Number("Продольный ≥ 0", d.MaxGrade);
        var cross = Number("Поперечный ≥ 0", d.MaxCrossGrade);
        var speed = Number("Скорость на грунте ×", d.RoughSpeedFactor);
        var energy = Number("Расход на грунте ×", d.RoughCostFactor);
        Hint("Предел скорости свободного падения. Оставьте второе поле пустым, чтобы использовать одно значение для любой нагрузки.");
        var fall = Number("Без груза, м/с > 0", d.FreeFallMps);
        var loadedFall = Optional("С грузом, м/с > 0", d.FullFreeFallMps);
        return () =>
        {
            double minRadius = radius();
            if (minRadius < 0) throw new ArgumentException("Минимальный радиус поворота не может быть отрицательным.");
            return draft with { Drive = d with
            {
                SpeedMps = empty(), FullSpeedMps = full(), JoulesPerMeter = cost(), FullJoulesPerMeter = costFull(),
                TurnRadPerSec = turn(), JoulesPerRadian = turnCost(), MinRadiusM = minRadius,
                IdleWatts = idle(), MaxWatts = max(), UphillEfficiency = uphill(), MaxGrade = grade(), MaxCrossGrade = cross(),
                RoughSpeedFactor = speed(), RoughCostFactor = energy(), FreeFallMps = fall(), FullFreeFallMps = loadedFall()
            } };
        };
    }

    private Func<Build> Camera()
    {
        Hint("Общие параметры для всех каналов. Задайте отдельные значения в разделе «Каналы наблюдения». Энергия расходуется один раз за снимок.");
        var c = draft.Camera;
        var range = Number("Дальность, м > 0", c.RangeMeters);
        var quality = Number("Качество   0…1", c.Quality);
        var error = Number("Ошибка отметки, м > 0", c.ErrorMeters);
        var nav = Number("Навигация ±, м > 0", c.NavigationErrorMeters);
        var sample = Micro("На снимок, Дж > 0", draft.Assembly.SampleUj);
        return () => draft with { Camera = new(range(), quality(), error(), nav()), Assembly = draft.Assembly with { SampleUj = sample() } };
    }

    private Func<Build> Radio()
    {
        var r = draft.Radio;
        Hint("Адреса и ретрансляцию задаёт сценарий. Он может задать собственные параметры каналов и очередей.");
        var speed = Number("Скорость, байт/с > 0", r.BytesPerSecond);
        var cmd = Number("Команда, байт > 0", r.CommandBytes);
        var sample = Number("Снимок, байт > 0", r.ReadingBytes);
        var latency = Micro("Задержка, с ≥ 0", r.LatencyUs, NumericVoiceKind.Seconds);
        var lifetime = Micro("Срок доставки, с > 0", r.LifetimeUs, NumericVoiceKind.Seconds);
        var queue = Number("Очередь, байт > 0", r.QueueBytes);
        var watts = Number("Передатчик, Вт > 0", draft.Assembly.TransmitWatts);
        return () => draft with { Radio = new(speed(), cmd(), sample(), latency(), lifetime(), queue()),
            Assembly = draft.Assembly with { TransmitWatts = watts() } };
    }

    private Func<Build> RemoteNodes()
    {
        var kit = draft.RemoteNodes;
        var modules = Design.Parts.Where(p => p.Profile.Kind == PartKind.Module).ToDictionary(p => p.Id);
        if (kit == null && modules.Count == 0)
        {
            Hint("Добавьте модули или откройте готовый комплект. Каждому узлу нужны питание и провод данных до контроллера.");
            Hint("Для отдельного ретранслятора с радиостанцией комплект не требуется.");
            return () => draft;
        }

        var enabled = Tick("Использовать комплект", kit != null);
        Hint("Отметьте модули комплекта. Для начала боя выберите размещённый узел.");
        var ids = modules.Keys.Union(kit?.Parts ?? []).ToArray();
        string Describe(string id)
        {
            if (!modules.TryGetValue(id, out var part)) return $"{id} · модуль отсутствует";
            string status = part.Parent == null ? "размещён" : part.Cargo ? "запас" : "на борту";
            return $"{PartName(id)} · {status}";
        }
        var included = ids.ToDictionary(id => id, id => Tick(Describe(id), kit?.Parts.Contains(id) == true));
        Hint("Узел в начале боя");
        var active = Pick(ids.Select(Describe).Prepend("Нет выбранного узла"), 1 + Array.IndexOf(ids, kit?.Selected));
        for (int i = 0; i < ids.Length; i++)
            active.SetItemDisabled(i + 1, !modules.TryGetValue(ids[i], out var part) || part.Parent != null);

        var change = Micro("Переключение, с > 0", kit?.SwitchUs ?? 1_000_000, NumericVoiceKind.Seconds);
        var deploy = Micro("Размещение, с > 0", kit?.DeployUs ?? 3_000_000, NumericVoiceKind.Seconds);
        var watts = Number("На операцию, Вт > 0", kit?.WorkWatts ?? 5);
        Hint("Нужны питание и провод данных до контроллера. Запасной модуль закрепите как груз. В «Соединениях» оставьте провода подключёнными при снятии.");
        return () =>
        {
            if (!enabled.ButtonPressed) return draft with { RemoteNodes = null };
            var members = ids.Where(id => included[id].ButtonPressed).ToArray();
            if (kit != null && members.ToHashSet().SetEquals(kit.Parts)) members = kit.Parts;
            string? initial = active.Selected > 0 ? ids[active.Selected - 1] : null;
            return draft with { RemoteNodes = new(members, initial, change(), deploy(), watts()) };
        };
    }

    private string DeviceName(string id) => Design.Parts.Any(p => p.Id == id) ? PartName(id) : $"Нет части «{id}»";

    private Func<string> DevicePicker(string[] ids, string? current, Action<string?>? changed = null)
    {
        int index = current == null && ids.Length == 1 ? 0 : Array.IndexOf(ids, current);
        var picker = Pick(ids.Select(PartName).Prepend("Выберите устройство"), index + 1);
        if (changed != null)
        {
            changed(index >= 0 ? ids[index] : null);
            picker.ItemSelected += i => changed(i > 0 ? ids[i - 1] : null);
        }
        if (ids.Length == 0) Hint("Назначьте части соответствующую функцию в разделе «Функции и управление».");
        return () => picker.Selected > 0 ? ids[picker.Selected - 1]
            : throw new ArgumentException("Выберите устройство для этой записи.");
    }

    private Func<Build> Payload()
    {
        var providers = Design.Providers(FunctionKind.Payload).Select(p => p.Id).ToArray();
        var options = draft.PayloadOptions();
        var menu = options.SelectMany(p => p == null ? new[] { "Нагрузка не задана", "Воздействие не задано" } : new[]
        {
            $"{p.Effect.Load.Name} · расход · {DeviceName(p.Part)}",
            $"{p.Effect.Load.Name} · воздействие · {DeviceName(p.Part)}"
        });
        if (providers.Length > 0) menu = menu.Append("+ Новая нагрузка");
        else if (options.Length == 0)
        {
            Hint("Устройства нагрузки нет. Профиль будет работать после назначения функции «Применение нагрузки».");
            menu = ["Доставка и расход", "Воздействие"];
        }
        Browse(menu);
        int index = item / 2;
        var current = options.ElementAtOrDefault(index);
        var e = current?.Effect ?? draft.Effect;
        bool single = draft.Payloads.Length == 0 && providers.Length <= 1 && index == 0;
        Build Save(PayloadProfile next)
        {
            if (single) return draft with { Effect = next.Effect,
                Assembly = draft.Assembly with { Charges = next.Charges, ShotUj = next.ShotUj ?? draft.Assembly.ShotUj } };
            if (options.Where((_, i) => i != index).Any(p => p != null && p.Part == next.Part && p.Effect.Load.Name == next.Effect.Load.Name))
                throw new ArgumentException("На этом устройстве уже есть нагрузка с таким названием.");
            return draft with { Payloads = index == options.Length ? [.. options, next]
                : options.Select((p, i) => i == index ? next : p).ToArray() };
        }
        if (item % 2 == 1)
        {
            if (current == null && !single)
            {
                Hint("Сначала задайте нагрузку в параметрах расхода.");
                return () => throw new ArgumentException("Сначала задайте нагрузку.");
            }
            var impact = Impact(e.Impact);
            return () => Save((current ?? new("", e, draft.Assembly.Charges)) with { Effect = e with { Impact = impact() } });
        }
        bool newFromConditional = providers.Length > 0 && index == options.Length && e.Delivery.Mode != DeliveryMode.Timed;
        if (newFromConditional)
        {
            e = e with { Delivery = e.Delivery with
            {
                Method = "С задержкой", Mode = DeliveryMode.Timed, ReachM = 0, ReleaseMount = null
            } };
            Hint("Новая нагрузка начинается без зарядов. В режиме «По истечении задержки» оператор может автоматически применить её по свежей отметке, если задан запас.");
        }
        var mount = Choice([]);
        string[] mounts = [];
        int Loads(string id, string port)
        {
            var delivery = e.Delivery with { Mode = DeliveryMode.Drop, ReleaseMount = port };
            return draft.DropParts(new(id, e with { Delivery = delivery }, 0)).Count(p =>
                p.Cargo && p.Profile.Kind == PartKind.Cargo && Design.OnBoard(p.Id) && Design.PortOf(p.Parent!, p.Mount!).Releasable);
        }
        void ShowMounts(string? id)
        {
            mount.Clear();
            mounts = id == null ? [] : [.. Design.Get(id).Profile.Ports.Where(p =>
                p.Direction != PortDirection.In && p.Services.Contains(Service.Mount)).Select(p => p.Id)];
            mount.AddItem(id == null ? "Выберите устройство" : mounts.Length == 0
                ? "Нет выходных креплений" : "Выберите крепление");
            foreach (string port in mounts) mount.AddItem($"{port} · съёмных грузов {Loads(id!, port)}");
            mount.Select(id == current?.Part ? Array.IndexOf(mounts, e.Delivery.ReleaseMount) + 1 : 0);
        }
        var device = options.Length == 0 ? null : DevicePicker(providers, current?.Part, ShowMounts);
        if (device == null) ShowMounts(null);
        var load = InputField("Название нагрузки", current == null && !single ? "" : e.Load.Name, true);
        var count = Number("Число зарядов ≥ 0", newFromConditional ? 0 : current?.Charges ?? draft.Assembly.Charges);
        var shot = Micro("На применение, Дж > 0", current?.ShotUj ?? draft.Assembly.ShotUj);
        var method = InputField("Название способа доставки", e.Delivery.Method, true);
        var mode = Pick(["По истечении задержки", "Одноразовый носитель", "Сброс груза"], (int)e.Delivery.Mode);
        int singleUse = fields.GetChildCount();
        var reach = Number("Досягаемость, м > 0", e.Delivery.ReachM);
        Hint("Один заряд. Дальность проверяется при приёме и после подготовки. Применённый носитель нельзя восстановить.");
        int drop = fields.GetChildCount();
        fields.AddChild(mount);
        mount.ItemSelected += _ => Changed();
        Hint("На каждый заряд нужен отдельный съёмный груз на креплении устройства или на выдвижной платформе. Сброс возможен после остановки или в зависании. Пополнить запас со склада нельзя.");
        int end = fields.GetChildCount();
        void ShowDelivery(long choice)
        {
            for (int i = singleUse; i < end; i++)
                fields.GetChild<Godot.Control>(i).Visible = choice == (int)(i < drop ? DeliveryMode.SingleUse : DeliveryMode.Drop);
        }
        ShowDelivery(mode.Selected);
        mode.ItemSelected += ShowDelivery;
        var delay = Micro("Доставка, с > 0", e.Delivery.DelayUs, NumericVoiceKind.Seconds);
        var busy = Micro("Занятость, с > 0", e.Delivery.BusyUs, NumericVoiceKind.Seconds);
        var chance = Number("Попадание   0…1", e.Delivery.HitChance);
        var energy = Number("Энергия заряда > 0", e.Load.Energy);
        var factor = Number("Передача на 1 м   0…1", e.Load.TransmissionPerM);
        if (current == null && !single) Hint("Примените поля, затем выберите «Воздействие» для новой нагрузки.");
        if (index < options.Length && (options.Length > 1 || providers.Length == 0))
            fields.AddChild(Button("Удалить нагрузку", () =>
            {
                if (Clean()) Delete(draft with { Payloads = options.Where((_, i) => i != index).ToArray() });
            }));
        return () =>
        {
            string id = device?.Invoke() ?? "";
            int charges = count();
            long cost = shot();
            if (string.IsNullOrWhiteSpace(load.Text) || charges < 0 || cost <= 0)
                throw new ArgumentException("Проверьте название нагрузки, число зарядов и расход энергии.");
            var rule = (DeliveryMode)mode.Selected;
            string? port = null;
            if (rule == DeliveryMode.Drop)
            {
                if (mount.Selected <= 0) throw new ArgumentException("Выберите крепление сброса на устройстве нагрузки.");
                port = mounts[mount.Selected - 1];
                int available = Loads(id, port);
                if (available == 0 || available != charges)
                    throw new ArgumentException($"На креплении «{port}» съёмных грузов {available}, зарядов {charges}. Для каждого заряда нужен один груз.");
            }
            if (rule == DeliveryMode.SingleUse && charges != 1)
                throw new ArgumentException("Для одноразового носителя нужен один заряд.");
            var effect = e with
            {
                Delivery = new(method.Text, delay(), busy(), chance(), rule, rule == DeliveryMode.SingleUse ? reach() : 0, port),
                Load = new(load.Text, energy(), factor())
            };
            if (rule != DeliveryMode.Timed) effect.Validate();
            return Save(new(id, effect, charges, current?.ShotUj == null && cost == draft.Assembly.ShotUj ? null : cost));
        };
    }

    private static readonly string[] MaterialNames = ["Общий", "Импульс", "Осколки"];

    private Func<ImpactProfile> Impact(ImpactProfile impact)
    {
        int active = impact.Zone != null ? 1 : impact.WorkReachM > 0 ? 2 : 0;
        var mode = Pick(["Урон или отказ", "Временная зона", "Инженерные работы"], active);
        int harm = fields.GetChildCount();
        Hint("Задайте урон, время отказа или оба значения. Нулевой радиус означает точечное воздействие.");
        Hint("Класс воздействия определяет, какое поглощение применит получатель.");
        var material = Pick(MaterialNames, (int)impact.Material);
        var damage = Number("Урон на единицу ≥ 0", impact.DamagePerEnergy);
        var outage = Micro("Отказ, с ≥ 0", impact.OutageUs, NumericVoiceKind.Seconds);
        var radius = Number("Радиус, м ≥ 0", impact.RadiusM);

        int zone = fields.GetChildCount();
        Hint("Свет повышает освещённость цели. Пропускание ниже единицы ухудшает видимость через зону.");
        var range = Number("Радиус зоны, м > 0", impact.RadiusM);
        var duration = Micro("Длительность, с > 0", impact.Zone?.DurationUs ?? 8_000_000, NumericVoiceKind.Seconds);
        var light = Number("Свет   0…1", impact.Zone?.Light ?? 1);
        var visibility = Number("Пропускание   0…1", impact.Zone?.Visibility ?? 1);

        int work = fields.GetChildCount();
        var reach = Number("Досягаемость, м > 0", impact.WorkReachM);
        Hint("В параметрах расхода задайте вероятность попадания 1. Занятость должна быть не короче доставки, которая определяет время работы.");
        void ShowMode(long selectedMode)
        {
            for (int i = harm; i < fields.GetChildCount(); i++)
                fields.GetChild<Godot.Control>(i).Visible = selectedMode == (i < zone ? 0 : i < work ? 1 : 2);
        }
        ShowMode(active);
        mode.ItemSelected += ShowMode;
        return () => mode.Selected switch
        {
            0 => new(damage(), outage(), radius(), Material: (MaterialClass)material.Selected),
            1 => new(0, 0, range(), new(duration(), light(), visibility())),
            _ => new(0, 0, WorkReachM: reach())
        };
    }
}
