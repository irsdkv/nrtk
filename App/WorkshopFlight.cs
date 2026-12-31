using System.Globalization;
using Godot;

namespace Nrtk;

public partial class Workshop
{
    private Func<Build> Flight()
    {
        if (draft.Flight is not { } flight)
        {
            var preset = Pick(["Без полёта", "Лёгкая • зависание", "Тяжёлая • зависание и крыло"], 0);
            Hint("Выберите профиль и нажмите «Применить». Оба шаблона допускают вертикальный старт. Параметры полёта и способы запуска можно изменить отдельно.");
            Hint("Массу, питание и состав оборудования задают части сборки.");
            return () => preset.Selected == 0 ? draft : draft with
            {
                Flight = preset.Selected == 1 ? FlightProfile.Light : FlightProfile.Heavy,
                Launch = new(Vertical: true)
            };
        }

        Browse(["Режимы и пределы", "Способы запуска", "Зависание", "Крыло", "Переход на крыло", "Переход к зависанию"]);
        if (item == 0) return AirModes(flight);
        if (item == 1) return Launch();
        if (item == 2 && flight.Hover != null) return Band(flight, flight.Hover, false);
        if (item == 3 && flight.Wing != null) return Band(flight, flight.Wing, true);
        if (item == 4 && flight.ToWing != null) return Transition(flight, flight.ToWing, true);
        if (item == 5 && flight.ToHover != null) return Transition(flight, flight.ToHover, false);
        Hint("Включите этот режим или переход в разделе «Режимы и пределы» и нажмите «Применить».");
        return () => draft;
    }

    private Func<Build> AirModes(FlightProfile f)
    {
        var hover = Tick("Зависание", f.Hover != null);
        var wing = Tick("Крыло", f.Wing != null);
        var toWing = Tick("Переход на крыло", f.ToWing != null);
        var toHover = Tick("Переход к зависанию", f.ToHover != null);
        Hint("Для перехода нужны оба режима. Настройте их по отдельности в меню выше.");
        var efficiency = Number("КПД подъёма   0 < η ≤ 1", f.UpEfficiency);
        var grade = Number("Уклон посадки, м/м ≥ 0", f.MaxGrade);
        var ceiling = Number("Потолок, м (абс.) > 0", f.CeilingM);
        Hint("Торможение без груза и с грузом.");
        var roll = Pair("Замедление, м/с² > 0", f.RollMps2);
        fields.AddChild(Button("Убрать полёт и запуск", () =>
        {
            if (!Clean()) return;
            Replace(draft with { Flight = null, Launch = null }, selected, new("удаление", "Полёт и запуск"));
            Say("Из рабочей копии удалены параметры полёта и запуска.");
        }));
        var defaults = FlightProfile.Heavy;
        return () => draft with { Flight = f with
        {
            Hover = hover.ButtonPressed ? f.Hover ?? defaults.Hover : null,
            Wing = wing.ButtonPressed ? f.Wing ?? defaults.Wing : null,
            ToWing = toWing.ButtonPressed ? f.ToWing ?? defaults.ToWing : null,
            ToHover = toHover.ButtonPressed ? f.ToHover ?? defaults.ToHover : null,
            UpEfficiency = efficiency(), MaxGrade = grade(), CeilingM = ceiling(), RollMps2 = roll()
        } };
    }

    private Func<Build> Launch()
    {
        var launch = draft.Launch ?? new();
        var vertical = Tick("Вертикальный • нужен режим зависания", launch.Vertical);
        var guide = Tick("С направляющей носителя", launch.Guide);
        var release = Tick("Отделение от носителя", launch.Release);
        var runway = Tick("С разбегом • нужно крыло", launch.Runway != null);
        Hint("Только для разбега. Все значения положительные.");
        var run = launch.Runway ?? new(100, 2, 1, 10);
        var watts = Number("Мощность, Вт", run.Watts);
        var acceleration = Number("Ускорение, м/с²", run.Acceleration);
        var braking = Number("Торможение, м/с²", run.Deceleration);
        var limit = Number("Предел скорости, м/с", run.Limit);
        Hint("Сценарий задаёт носитель и его направляющую.");
        return () => draft with
        {
            Launch = !vertical.ButtonPressed && !guide.ButtonPressed && !release.ButtonPressed && !runway.ButtonPressed
                ? null : new(vertical.ButtonPressed, runway.ButtonPressed ? new(watts(), acceleration(), braking(), limit()) : null,
                    guide.ButtonPressed, release.ButtonPressed)
        };
    }

    private Func<AirValue> Pair(string label, AirValue value)
    {
        var row = new HBoxContainer();
        var caption = Text(label, 14, Ink);
        caption.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        row.AddChild(caption);
        var empty = Editable(value.Empty.ToString(CultureInfo.InvariantCulture), 70);
        var full = Editable(value.Full.ToString(CultureInfo.InvariantCulture), 70);
        empty.TooltipText = "Без груза";
        full.TooltipText = "Полная нагрузка";
        row.AddChild(empty);
        row.AddChild(full);
        fields.AddChild(row);
        RegisterPropertyNumber(empty, label + " · без груза");
        RegisterPropertyNumber(full, label + " · полная нагрузка");
        return () => new(Parse<double>(empty.Text, label + ", без груза"), Parse<double>(full.Text, label + ", с грузом"));
    }

    private Func<Build> Band(FlightProfile f, AirBand band, bool wing)
    {
        Hint("Слева — без груза, справа — при полной нагрузке. " + (wing
            ? "Скорости по возрастанию, мощность минимальна на крейсерской скорости."
            : "Мощность на максимальной скорости не ниже мощности зависания."));
        var slow = wing ? band.Slow ?? FlightProfile.Heavy.Wing!.Slow : null;
        var minSpeed = slow != null ? Pair("Минимум, м/с > 0", slow.Speed) : null;
        var minDraw = slow != null ? Pair("На минимуме, Вт", slow.Watts) : null;
        var speed = wing ? Pair("Крейсерская, м/с", band.Reference.Speed) : null;
        var draw = Pair(wing ? "Крейсерская, Вт > 0" : "Зависание, Вт > 0", band.Reference.Watts);
        var fast = Pair("Максимум, м/с", band.Fast.Speed);
        var maxDraw = Pair("На максимуме, Вт", band.Fast.Watts);
        var sink = Pair("Без тяги, вниз, м/с > 0", band.SinkMps);
        Hint("Пределы манёвра и посадки для любой нагрузки.");
        var up = Number("Подъём, м/с > 0", band.UpMps);
        var down = Number("Снижение, м/с > 0", band.DownMps);
        var turn = Number("Поворот, рад/с > 0", band.TurnRadPerSec);
        var radius = Number("Мин. радиус, м ≥ 0", band.MinRadiusM);
        var glide = Number("Без тяги, рад/с ≥ 0", band.GlideRadPerSec);
        var landingMin = Number("Посадка от, м/с ≥ 0", band.LandingMinMps);
        var landingMax = Number("Посадка до, м/с", band.LandingMaxMps);
        var descent = Number("Касание вниз, м/с > 0", band.LandingDownMps);
        return () =>
        {
            var next = new AirBand(wing ? new(minSpeed!(), minDraw!()) : null,
                new(speed?.Invoke() ?? band.Reference.Speed, draw()), new(fast(), maxDraw()), sink(),
                up(), down(), turn(), radius(), glide(), landingMin(), landingMax(), descent());
            return draft with { Flight = wing ? f with { Wing = next } : f with { Hover = next } };
        };
    }

    private Func<Build> Transition(FlightProfile f, AirTransition transition, bool toWing)
    {
        Hint("Слева — без груза, справа — при полной нагрузке. Все значения положительные.");
        var hold = Pair("Удержание, Вт", transition.SupportWatts);
        var energy = Pair("Энергия, Дж", transition.Joules);
        var time = Pair("Длительность, с", transition.Seconds);
        var sink = Pair("Без тяги, вниз, м/с", transition.SinkMps);
        Hint($"Мощность удержания должна покрывать оба режима на всех скоростях и быть ниже предела движителя ({draft.Drive.MaxWatts:g} Вт).");
        return () =>
        {
            var next = new AirTransition(hold(), energy(), time(), sink());
            return draft with { Flight = toWing ? f with { ToWing = next } : f with { ToHover = next } };
        };
    }
}
