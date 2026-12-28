namespace Nrtk;

public partial class Workshop
{
    private static string NameOf(SensorChannel channel) => channel switch
    {
        SensorChannel.Visual => "Видимый свет", SensorChannel.Heat => "Тепло",
        SensorChannel.Sound => "Звук", SensorChannel.Vibration => "Вибрация",
        SensorChannel.Radio => "Радиоприём", SensorChannel.Radar => "Радар",
        SensorChannel.Rangefinder => "Дальномер", SensorChannel.Lidar => "Лидар",
        _ => throw new ArgumentOutOfRangeException(nameof(channel))
    };

    private Func<Build> Sensors()
    {
        var sensors = draft.Sensors;
        var cameras = Design.Providers(FunctionKind.Camera).Select(p => p.Id).ToArray();
        string Caption(SensorProfile s) => s.Part != null ? DeviceName(s.Part) :
            cameras.Length == 1 ? PartName(cameras[0]) : "Без привязки";
        Browse(sensors.Select(s => s == null ? "Канал не задан" : $"{NameOf(s.Channel)} · {Caption(s)}")
            .Append("+ Новый канал"));
        var sensor = sensors.ElementAtOrDefault(item);
        var receiver = cameras.Length == 0 && sensor?.Part == null ? null : DevicePicker(cameras, sensor?.Part);
        var channels = Enum.GetValues<SensorChannel>();
        var type = Pick(channels.Select(NameOf).Prepend("Выберите канал"), sensor == null ? 0 : (int)sensor.Channel + 1);
        Hint("Каждому датчику нужен хотя бы один канал. Один и тот же канал можно выбрать на разных датчиках. Пустые поля берут значения из «Наблюдения».");
        var range = Optional("Дальность, м > 0", sensor?.RangeM);
        var quality = Optional("Качество   0…1", sensor?.Quality);
        var error = Optional("Ошибка отметки, м > 0", sensor?.ErrorM);
        var bearing = Tick("Только направление • 8 секторов", sensor?.BearingOnly ?? false);
        var band = Number("Номер диапазона > 0", sensor?.Band ?? 1);
        var resistance = Number("Защита сканера   0…1", sensor?.Resistance ?? 0);
        var scanner = fields.GetChild<Godot.Control>(-1);
        void ShowReceiver(long index)
        {
            scanner.Visible = index == (int)SensorChannel.Radio + 1;
            var limit = scanner.Visible ? sensor?.RadioFix : null;
            bearing.Disabled = limit is RadioFix.None or RadioFix.Bearing;
            if (bearing.Disabled) bearing.SetPressedNoSignal(true);
            bearing.Text = limit == RadioFix.None ? "Приёмник без определения положения" : "Только направление • 8 секторов";
        }
        ShowReceiver(type.Selected);
        type.ItemSelected += ShowReceiver;
        Hint("Радиоприёмник обнаруживает передачи и активные датчики своего диапазона. Защита снижает действие подавителя.");
        Hint("Автоматическая обработка сигнала. Пустые поля означают 1, 0 и 1 соответственно.");
        var detect = Optional("Обнаружение   0…1", sensor?.Automatic?.Detect);
        var classify = Optional("Тип цели   0…1", sensor?.Automatic?.Classify);
        var locate = Optional("Положение   0…1", sensor?.Automatic?.Locate);
        if (item < sensors.Length)
            fields.AddChild(Button("Удалить канал", () =>
            {
                if (Clean()) Delete(draft with { Sensors = sensors.Where((_, i) => i != item).ToArray() });
            }));
        return () =>
        {
            if (type.Selected == 0) throw new ArgumentException("Выберите канал наблюдения.");
            double? d = detect(), c = classify(), l = locate();
            Processing? processing = d == null && c == null && l == null ? null : new(d ?? 1, c ?? 0, l ?? 1);
            var channel = channels[type.Selected - 1];
            string? id = receiver?.Invoke();
            if (sensors.Where((_, i) => i != item).Any(s => s != null && s.Channel == channel &&
                (cameras.Length <= 1 ? draft.SensorPart(s) : s.Part) == id))
                throw new ArgumentException("На этом датчике уже есть такой канал.");
            var next = new SensorProfile(channel, range(), quality(), error(), band(), processing,
                bearing.Disabled ? sensor!.BearingOnly : bearing.ButtonPressed,
                channel == SensorChannel.Radio ? resistance() : 0, cameras.Length <= 1 && sensor?.Part == null ? null : id,
                channel == SensorChannel.Radio ? sensor?.RadioFix : null);
            return draft with { Sensors = item == sensors.Length ? [.. sensors, next]
                : sensors.Select((s, i) => i == item ? next : s).ToArray() };
        };
    }

    private Func<Build> Signals()
    {
        var s = draft.Signature;
        Hint("Сигналы этой сборки для чужих датчиков. Маскировка уменьшает тепловой сигнал.");
        var heat = Number("Тепло   0…1", s.Heat);
        var mask = Number("Маскировка   0…1", s.HeatMask);
        var sound = Number("Звук   0…1", s.Sound);
        var vibration = Number("Вибрация   0…1", s.Vibration);
        var radio = Number("Радиосигнал   0…1", s.Radio);
        Hint("Радиосвязь. Оставьте дальность пустой, чтобы не ограничивать её.");
        var band = Number("Диапазон связи > 0", s.Band);
        var range = Optional("Дальность, м > 0", s.RangeM);
        var resistance = Number("Защита связи   0…1", s.Resistance);
        Hint("Навигация. Оставьте диапазон пустым, если навигация не зависит от радиопомех. Ошибка растёт с начала боя.");
        var navigation = Optional("Диапазон навигации > 0", draft.Navigation.Band);
        var protection = Number("Защита навигации   0…1", draft.Navigation.Resistance);
        var available = Number("Доступность   0…1", draft.Navigation.Availability);
        var drift = Number("Рост ошибки, м/с ≥ 0", draft.Navigation.DriftMPerSecond);
        return () => draft with
        {
            Signature = new(heat(), mask(), sound(), vibration(), radio(), band(), resistance(), range()),
            Navigation = new(available(), drift(), navigation(), protection())
        };
    }

    private Func<Build> Suppression()
    {
        var part = Current.Profile;
        var effect = part.Suppression ?? new(1, 45, .6);
        var enabled = Tick("Подавитель на модуле", part.Suppression != null);
        Hint($"В разделе «Питание» задайте потребление выше нуля. Указано {part.Power?.DemandWatts ?? 0} Вт.");
        var band = Number("Игровой диапазон > 0", effect.Band);
        var radius = Number("Радиус, м > 0", effect.RadiusM);
        var strength = Number("Сила   0 < x ≤ 1", effect.Strength);
        Hint("Выберите хотя бы одну функцию. Подавление действует на обе стороны в пределах радиуса при совпадении диапазона.");
        var link = Tick("Радиосвязь", effect.Link);
        var navigation = Tick("Навигация", effect.Navigation);
        var scanner = Tick("Сканер активности", effect.Scanner);
        return () => Update(part with { Suppression = enabled.ButtonPressed
            ? new(band(), radius(), strength(), link.ButtonPressed, navigation.ButtonPressed, scanner.ButtonPressed)
            : null });
    }
}
