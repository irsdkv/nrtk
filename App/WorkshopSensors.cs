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
        Browse(sensors.Select((s, i) => $"{i + 1}   ·   {(s == null ? "Канал не задан" : NameOf(s.Channel))}")
            .Append("+ Новый канал"));
        var sensor = sensors.ElementAtOrDefault(item);
        var channels = Enum.GetValues<SensorChannel>();
        var type = Pick(channels.Select(NameOf).Prepend("Выберите канал"), sensor == null ? 0 : (int)sensor.Channel + 1);
        Hint("Нужен хотя бы один канал. Повторы запрещены. Пустые поля ниже используют дальность, качество и ошибку из «Наблюдения».");
        var range = Optional("Дальность, м > 0", sensor?.RangeM);
        var quality = Optional("Качество   0…1", sensor?.Quality);
        var error = Optional("Ошибка отметки, м > 0", sensor?.ErrorM);
        var bearing = Tick("Только направление • 8 секторов", sensor?.BearingOnly ?? false);
        var band = Number("Номер диапазона > 0", sensor?.Band ?? 1);
        Hint("Радиоприёмник обнаруживает передачи и активные датчики своего диапазона.");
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
            var next = new SensorProfile(channel, range(), quality(), error(), band(), processing, bearing.ButtonPressed,
                channel == SensorChannel.Radio ? sensor?.Resistance ?? 0 : 0);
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
        var band = Number("Номер диапазона > 0", s.Band);
        Hint("Навигация. Ошибка растёт с начала боя.");
        var available = Number("Доступность   0…1", draft.Navigation.Availability);
        var drift = Number("Рост ошибки, м/с ≥ 0", draft.Navigation.DriftMPerSecond);
        return () => draft with
        {
            Signature = new(heat(), mask(), sound(), vibration(), radio(), band(), s.Resistance, s.RangeM),
            Navigation = draft.Navigation with { Availability = available(), DriftMPerSecond = drift() }
        };
    }
}
