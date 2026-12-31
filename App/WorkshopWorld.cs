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
        Labeled("Что настроить", Navigate("WorldSection", pages.Select(p => p.Name), worldTab, i => worldTab = i));
        pages[worldTab].Draw();
    }

    private static string Seconds(long us) => (us / 1_000_000m).ToString();

    private static string ElapsedValue(long us, string secondsSuffix = "") =>
        us < 3_600_000_000 ? Seconds(us) + secondsSuffix : AtlasUi.ElapsedClock(us);

    private static long Micros(LineEdit field, string label)
    {
        try
        {
            var value = Parse<decimal>(field.Text, label) * 1_000_000m;
            if (value != decimal.Truncate(value))
                throw new InvalidDataException($"В поле «{label}» допустимо до шести знаков после запятой.");
            return checked((long)value);
        }
        catch (OverflowException error)
        {
            throw new ArgumentException($"Число в поле «{label}» слишком велико по модулю.", error);
        }
    }

    private void ClockForm()
    {
        var environment = scenario.Environment;
        form.AddChild(Text("Время боя", 18, Teal, true));
        var duration = NumericEntry("Длительность · чч:мм:сс или с", ElapsedValue(scenario.DurationUs), NumericVoiceKind.Seconds);
        Note(scenario.Contest?.Kind switch
        {
            BattleKind.Elimination => "Обороне нужно сохранить хотя бы одну защищаемую машину до конца боя. Чем короче бой, тем меньше времени у атаки.",
            BattleKind.Position or BattleKind.Endurance =>
                $"Захват требует {scenario.Contest.CaptureSeconds} с подряд. Если сократить бой, на подход к позиции останется меньше времени.",
            BattleKind.Flag => "Чем короче бой, тем меньше времени у атаки, чтобы забрать флаг и доставить его на свою базу.",
            _ => "Задайте время, за которое машины должны успеть добраться до цели. 60 с = 1 мин. 72:00:00 = 72 ч."
        });
        var start = NumericEntry("Начало · 00:00:00–23:59:59", TimeSpan.FromSeconds(environment.StartSecond).ToString(@"hh\:mm\:ss"), NumericVoiceKind.Clock);
        form.AddChild(Text("Освещение", 18, Teal, true));
        var day = NumericEntry("Свет днём · 0–1", environment.DayLight.ToString());
        var night = NumericEntry("Свет ночью · 0–1", environment.NightLight.ToString());
        Note("День с 06:00 до 18:00. Чем меньше света, тем труднее заметить цель обычной камерой.");
        Note("Нажмите «Применить», затем «Обзор» или «Открыть на паузе». Для отмены до применения выберите «Сбросить поля», после — «Отменить правку».");

        var more = new Button { Name = "ClockDetails", ToggleMode = true, CustomMinimumSize = new(0, 36) };
        AtlasUi.Paint(more, Pale, Teal);
        form.AddChild(more);
        var interval = NumericEntry("Интервал решений, с", Seconds(scenario.IntervalUs), NumericVoiceKind.Seconds);
        Note("Чем короче интервал, тем чаще участники могут принимать решения.");
        var lifetime = NumericEntry("Срок команды, с", Seconds(scenario.CommandLifetimeUs), NumericVoiceKind.Seconds);
        Note("Время отсчитывается с выдачи команды. Просроченную команду машина отклонит.");
        var seed = NumericEntry("Зерно случайности", scenario.Seed.ToString());
        Note("Целое число задаёт последовательность случайных значений. Для сравнения двух вариантов оставьте его прежним.");
        var grid = YesNo("Доступна электросеть", scenario.GridPowerAvailable);
        Note("Отметка о доступности сети сама по себе не даёт машинам питание.");

        var details = form.GetChildren().Skip(more.GetIndex() + 1).Cast<Control>().ToArray();
        void ShowDetails(bool open)
        {
            more.Text = (open ? "Скрыть" : "Показать") + " параметры решений, команд, случайности и электросети";
            foreach (var row in details) row.Visible = open;
        }
        more.Toggled += ShowDetails;
        ShowDetails(false);
        readPlan = () =>
        {
            if (!TimeOnly.TryParseExact(start.Text.Trim(), "HH:mm:ss", CultureInfo.InvariantCulture, DateTimeStyles.None, out var time))
                throw new InvalidDataException("Укажите начало от 00:00:00 до 23:59:59.");
            var next = scenario with
            {
                DurationUs = ElapsedMicros(duration, "Длительность"),
                GridPowerAvailable = grid.Selected == 1,
                Environment = environment with
                {
                    StartSecond = (int)time.ToTimeSpan().TotalSeconds,
                    DayLight = Parse<double>(day.Text, "Свет днём"),
                    NightLight = Parse<double>(night.Text, "Свет ночью")
                }
            };
            if (next.DurationUs <= 0) throw new InvalidDataException("Длительность боя должна быть положительной.");
            if (next.DurationUs > long.MaxValue - next.HandoverUs)
                throw new InvalidDataException("Сократите длительность боя. С учётом подготовки смены превышен предел модельных часов.");
            next.Environment.Validate();
            try
            {
                next = next with
                {
                    IntervalUs = Micros(interval, "Интервал решений"),
                    CommandLifetimeUs = Micros(lifetime, "Срок команды"),
                    Seed = Parse<int>(seed.Text, "Зерно случайности")
                };
                if (next.IntervalUs <= 0 || next.CommandLifetimeUs <= 0)
                    throw new InvalidDataException("Интервал решений и срок команды должны быть положительными.");
            }
            catch
            {
                more.ButtonPressed = true;
                // The scroll range is updated after the hidden rows are laid out.
                GetTree().Connect(SceneTree.SignalName.ProcessFrame, Callable.From(() =>
                {
                    if (IsInstanceValid(grid) && grid.IsVisibleInTree()) body.EnsureControlVisible(grid);
                }), (uint)ConnectFlags.OneShot);
                throw;
            }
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
        var at = NumericEntry("От начала, с", current == null ? "" : Seconds(current.AtUs), NumericVoiceKind.Seconds);
        var fog = NumericEntry("Туман · 0–1", (current?.Fog ?? 0).ToString());
        var clouds = NumericEntry("Облачность · 0–1", (current?.Clouds ?? 0).ToString());
        var level = NumericEntry("Низ облаков, м", (current?.CloudBaseM ?? 0).ToString());
        Note("Для начальной погоды укажите 0 с. До первой смены небо ясное. Высота облаков отсчитывается от нуля карты. Условия действуют до следующей смены.");
        var others = weather.Where(w => w != current);
        if (current != null) form.AddChild(Removal("Удалить смену погоды", () =>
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
