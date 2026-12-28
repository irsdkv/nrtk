using Godot;
using System.Globalization;

namespace Nrtk;

public partial class Workshop
{
    private int worldTab;
    private long? weatherAt;

    private void Versions()
    {
        (string Name, Action Draw)[] pages =
        [
            ("Карта, режим и версии", VersionList),
            ("Время и среда", ClockForm),
            ("Погода", WeatherForm),
            ("Состав и размещение", PlacementForm),
            ("Состояние техники", ConditionForm),
            ("Цели и завершение", GoalForm),
            ("Препятствия и опасности", SitesForm),
            ("Люди и смены", StaffForm),
            ("Запасы и снабжение", Provision),
            ("Старт с носителя", LaunchForm),
            ("Сеть связи", NetworkSetup),
        ];
        Labeled("Условия сценария", Navigate("WorldSection", pages.Select(p => p.Name), worldTab, i => worldTab = i));
        pages[worldTab].Draw();
    }

    private static string Seconds(long us) => (us / 1_000_000m).ToString();

    private static long Micros(LineEdit field, string label)
    {
        var value = Parse<decimal>(field.Text, label) * 1_000_000m;
        if (value != decimal.Truncate(value))
            throw new InvalidDataException($"В поле «{label}» допустимо до шести знаков после запятой.");
        return checked((long)value);
    }

    private void ClockForm()
    {
        var environment = scenario.Environment;
        var start = Entry("Начало · чч:мм:сс", TimeSpan.FromSeconds(environment.StartSecond).ToString(@"hh\:mm\:ss"));
        var duration = Entry("Длительность, с", Seconds(scenario.DurationUs));
        var interval = Entry("Интервал решений, с", Seconds(scenario.IntervalUs));
        var lifetime = Entry("Срок команды, с", Seconds(scenario.CommandLifetimeUs));
        var seed = Entry("Зерно случайности", scenario.Seed.ToString());
        var day = Entry("Свет днём · 0–1", environment.DayLight.ToString());
        var night = Entry("Свет ночью · 0–1", environment.NightLight.ToString());
        var grid = YesNo("Доступна электросеть", scenario.GridPowerAvailable);
        Note("72 часа = 259 200 с. День с 06:00 до 18:00. Интервал решений общий для всех акторов. Для повторного прогона сохраните то же зерно.");
        readPlan = () =>
        {
            if (!TimeOnly.TryParseExact(start.Text.Trim(), "HH:mm:ss", CultureInfo.InvariantCulture, DateTimeStyles.None, out var time))
                throw new InvalidDataException("Укажите начало от 00:00:00 до 23:59:59.");
            var next = scenario with
            {
                DurationUs = Micros(duration, "Длительность"),
                IntervalUs = Micros(interval, "Интервал решений"),
                CommandLifetimeUs = Micros(lifetime, "Срок команды"),
                Seed = Parse<int>(seed.Text, "Зерно случайности"),
                GridPowerAvailable = grid.Selected == 1,
                Environment = environment with
                {
                    StartSecond = (int)time.ToTimeSpan().TotalSeconds,
                    DayLight = Parse<double>(day.Text, "Свет днём"),
                    NightLight = Parse<double>(night.Text, "Свет ночью")
                }
            };
            if (next.DurationUs <= 0 || next.IntervalUs <= 0 || next.CommandLifetimeUs <= 0)
                throw new InvalidDataException("Длительность, интервал решений и срок команды должны быть положительными.");
            if (next.DurationUs > long.MaxValue - next.HandoverUs)
                throw new InvalidDataException("Сократите длительность боя. С учётом подготовки смены превышен предел модельных часов.");
            next.Environment.Validate();
            UpdatePlan(next);
        };
    }

    private void WeatherForm()
    {
        var environment = scenario.Environment;
        var weather = environment.Weather;
        var current = weatherAt == null ? weather.FirstOrDefault() : weather.FirstOrDefault(w => w.AtUs == weatherAt);
        Labeled("Смена погоды", Navigate("WeatherChange",
            [.. weather.Select(w => $"{Seconds(w.AtUs)} с · туман {w.Fog} · облачность {w.Clouds}"), "+ Новая смена"],
            current == null ? weather.Length : Array.IndexOf(weather, current),
            i => weatherAt = i == weather.Length ? -1 : weather[i].AtUs));
        var at = Entry("От начала, с", current == null ? "" : Seconds(current.AtUs));
        var fog = Entry("Туман · 0–1", (current?.Fog ?? 0).ToString());
        var clouds = Entry("Облачность · 0–1", (current?.Clouds ?? 0).ToString());
        var level = Entry("Низ облаков, м", (current?.CloudBaseM ?? 0).ToString());
        Note("Для начальной погоды укажите 0 с. До первой смены небо ясное. Высота облаков отсчитывается от нуля карты. Условия действуют до следующей смены.");
        var others = weather.Where(w => w != current);
        if (current != null) form.AddChild(Act("Удалить смену погоды", () =>
        {
            weatherAt = null;
            UpdatePlan(scenario with { Environment = environment with { Weather = others.ToArray() } });
        }));
        readPlan = () =>
        {
            var change = new WeatherChange(Micros(at, "От начала"), Parse<double>(fog.Text, "Туман"),
                Parse<double>(clouds.Text, "Облачность"), Parse<double>(level.Text, "Низ облаков"));
            if (others.Any(w => w.AtUs == change.AtUs))
                throw new InvalidDataException("Уже есть смена погоды в это время. Укажите другую отметку в секундах.");
            var next = environment with { Weather = others.Append(change).OrderBy(w => w.AtUs).ToArray() };
            next.Validate();
            weatherAt = change.AtUs;
            UpdatePlan(scenario with { Environment = next });
        };
    }
}
