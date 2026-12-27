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
        return () => Update(p with { Control = control.Text, Maintenance = service.Text,
            Functions = functions.Where(x => x.Value.ButtonPressed).Select(x => x.Key).ToArray() });
    }

    private Func<Build> Protection()
    {
        var p = Current.Profile;
        var durability = Number("Прочность > 0", p.Resistance.Durability);
        var armor = Number("Поглощение   0…1", p.Resistance.Armor);
        var outage = Number("Защита от отказа   0…1", p.Resistance.OutageResistance);
        Hint("Поглощение уменьшает урон. Защита от отказа сокращает время отключения.");
        return () => Update(p with { Resistance = new(durability(), armor(), outage()) });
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
        var axis = Pick(["Поворот", "Подъём", "Лебёдка"], (int)j.Axis);
        Hint("Поворот в радианах, подъём и спуск в метрах. Ход включает ноль.");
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
        Hint("Характеристики движителя для всей сборки. Укажите положительные значения.");
        var empty = Number("Без груза, м/с", d.SpeedMps);
        var full = Number("С нагрузкой, м/с", d.FullSpeedMps ?? d.SpeedMps);
        var cost = Number("Без груза, Дж/м", d.JoulesPerMeter);
        var costFull = Number("С нагрузкой, Дж/м", d.FullJoulesPerMeter ?? d.JoulesPerMeter);
        var turn = Number("Поворот, рад/с", d.TurnRadPerSec);
        var turnCost = Number("На поворот, Дж/рад", d.JoulesPerRadian);
        var idle = Number("Базовая мощность, Вт", d.IdleWatts);
        var max = Number("Предел, Вт", d.MaxWatts);
        var uphill = Number("КПД подъёма ≤ 1", d.UphillEfficiency);
        Hint("Предельные уклоны — отношение высоты к расстоянию. При нулевом множителе скорости тяжёлый грунт непроходим.");
        var grade = Number("Продольный ≥ 0", d.MaxGrade);
        var cross = Number("Поперечный ≥ 0", d.MaxCrossGrade);
        var speed = Number("Скорость на грунте ×", d.RoughSpeedFactor);
        var energy = Number("Расход на грунте ×", d.RoughCostFactor);
        return () => draft with { Drive = d with { SpeedMps = empty(), FullSpeedMps = full(), JoulesPerMeter = cost(),
            FullJoulesPerMeter = costFull(), TurnRadPerSec = turn(), JoulesPerRadian = turnCost(), IdleWatts = idle(),
            MaxWatts = max(), UphillEfficiency = uphill(), MaxGrade = grade(), MaxCrossGrade = cross(),
            RoughSpeedFactor = speed(), RoughCostFactor = energy() } };
    }

    private Func<Build> Camera()
    {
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
        var speed = Number("Скорость, байт/с > 0", r.BytesPerSecond);
        var cmd = Number("Команда, байт > 0", r.CommandBytes);
        var sample = Number("Снимок, байт > 0", r.ReadingBytes);
        var latency = Micro("Задержка, с ≥ 0", r.LatencyUs);
        var lifetime = Micro("Срок доставки, с > 0", r.LifetimeUs);
        var queue = Number("Очередь, байт > 0", r.QueueBytes);
        var watts = Number("Передатчик, Вт > 0", draft.Assembly.TransmitWatts);
        return () => draft with { Radio = new(speed(), cmd(), sample(), latency(), lifetime(), queue()),
            Assembly = draft.Assembly with { TransmitWatts = watts() } };
    }

    private Func<Build> Payload()
    {
        var e = draft.Effect;
        var method = InputField("Способ доставки", e.Delivery.Method, true);
        var delay = Micro("Доставка, с > 0", e.Delivery.DelayUs);
        var busy = Micro("Занятость, с > 0", e.Delivery.BusyUs);
        var chance = Number("Попадание   0…1", e.Delivery.HitChance);
        var load = InputField("Название нагрузки", e.Load.Name, true);
        var count = Number("Число зарядов ≥ 0", draft.Assembly.Charges);
        var shot = Micro("На применение, Дж > 0", draft.Assembly.ShotUj);
        var energy = Number("Энергия заряда > 0", e.Load.Energy);
        var factor = Number("Передача на 1 м   0…1", e.Load.TransmissionPerM);
        var damage = Number("Урон на единицу ≥ 0", e.Impact.DamagePerEnergy);
        var outage = Micro("Отказ, с ≥ 0", e.Impact.OutageUs);
        return () => draft with { Effect = new(new(method.Text, delay(), busy(), chance()),
            new(load.Text, energy(), factor()), new(damage(), outage())),
            Assembly = draft.Assembly with { Charges = count(), ShotUj = shot() } };
    }
}
