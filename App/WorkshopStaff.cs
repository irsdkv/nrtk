using Godot;
using System.Globalization;

namespace Nrtk;

public partial class Workshop
{
    private const string RestSelector = "StaffRest";
    private string? staffId;
    private long? restStart;
    private int staffTab;

    private void StaffForm()
    {
        Labeled("Люди и смены", Navigate("StaffSection",
            ["Квалификация и состояние", "Перерывы и сон", "Передача управления"], staffTab, i => staffTab = i));
        if (staffTab == 2)
        {
            var delay = Entry("Подготовка смены, с", Seconds(scenario.HandoverUs));
            Note("Общая длительность для обеих сторон. Для приёма управления нужен свободный оператор с допуском. Во время подготовки действует прежнее назначение.");
            readPlan = () =>
            {
                long us = Micros(delay, "Подготовка смены");
                if (us <= 0 || us > long.MaxValue - scenario.DurationUs)
                    throw new InvalidDataException("Укажите положительное время подготовки в пределах модельных часов.");
                UpdatePlan(scenario with { HandoverUs = us });
            };
            return;
        }

        var roster = scenario.Personnel().Where(p => p.Side == Side).ToArray();
        var current = roster.FirstOrDefault(p => p.Id == staffId) ?? (staffId == "" && staffTab == 0 ? null : roster.FirstOrDefault());
        bool profileTab = staffTab == 0;
        if (!profileTab && current == null)
        {
            Note("Добавьте сотрудника в разделе «Квалификация и состояние» или выберите человека исполнителем в разделе «Участники».");
            return;
        }
        var labels = roster.Select(p => p.Id + (People.Contains(p.Id) ? " · актор" : " · персонал"));
        Labeled($"Человек · {Side}", Navigate("StaffMember", profileTab ? labels.Append("+ Сотрудник без актора") : labels,
            current == null ? roster.Length : Array.IndexOf(roster, current), i =>
            {
                staffId = i == roster.Length ? "" : roster[i].Id;
                restStart = null;
            }));
        if (profileTab) StaffProfile(current);
        else RestForm(current!);
    }

    private bool InStaffReserve(string id) => scenario.Stock.Any(s => s.Kind == StockKind.Person && s.Id == id);

    private void StaffProfile(PersonProfile? current)
    {
        var p = current ?? new PersonProfile("", Side, false, true, 0, 0);
        var actor = scenario.Actors.FirstOrDefault(a => a.Actor == p.Id);
        bool stored = InStaffReserve(p.Id);
        var name = current == null ? Entry("Имя сотрудника", "") : null;
        var control = actor != null ? YesNo("Оператор", p.Operator) : null;
        var tech = YesNo("Техник", p.Technician);
        if (control != null) control.Disabled = stored;
        tech.Disabled = stored && actor == null;
        string[] vehicles = ["", .. Fleet];
        var place = SelectField("Место работы", ["Вне карты", .. Fleet], Array.IndexOf(vehicles, p.Vehicle ?? ""));
        place.Disabled = actor?.Local == true || stored;
        var fatigue = Entry("Утомление · 0–1", p.Fatigue.ToString());
        var debt = Entry("Недосып · 0–1", p.SleepDebt.ToString());
        Note(stored ? "Сотрудник в резерве вне карты. Для смены места работы или снятия обязательной квалификации сначала исключите его из запасов."
            : actor?.Local == true ? "Бортовой оператор находится на основной машине. Её можно сменить в разделе «Участники»."
            : "На карте человек находится на выбранной машине и выбывает при разрушении её основы. Вне карты учитывается труд, потери не оцениваются.");
        Note("Техник выполняет обслуживание. Для управления нужен актор с допуском к функции. Исполнителя выбирают в разделе «Участники».");
        Note("Утомление и недосып увеличивают время обслуживания и могут замедлить решения. Ночью с 18:00 до 06:00 работа также замедляется.");
        if (current != null && actor == null && !stored)
            form.AddChild(Act("Удалить сотрудника", () =>
            {
                staffId = null;
                UpdatePlan(scenario with { People = scenario.People.Where(x => x.Id != p.Id).ToArray() });
            }));
        readPlan = () =>
        {
            string id = name?.Text.Trim() ?? p.Id;
            if (name != null && (id == "" || scenario.Personnel().Any(x => x.Id == id) || scenario.Actors.Any(a => a.Actor == id)))
                throw new InvalidDataException("Укажите свободное имя сотрудника. Для актора выберите исполнителя в разделе «Участники».");
            double load = Parse<double>(fatigue.Text, "Утомление"), sleep = Parse<double>(debt.Text, "Недосып");
            if (load is not (>= 0 and <= 1) || sleep is not (>= 0 and <= 1))
                throw new InvalidDataException("Утомление и недосып задаются числами от 0 до 1.");
            if (control?.Selected == 0 && scenario.Functions.Any(f => f.Actor == id))
                throw new InvalidDataException("Сначала освободите функции этого оператора в разделе «Управление».");
            SavePerson(p with
            {
                Id = id, Operator = control == null ? p.Operator : control.Selected == 1,
                Technician = tech.Selected == 1, Fatigue = load, SleepDebt = sleep,
                Vehicle = place.Selected == 0 ? null : vehicles[place.Selected]
            });
        };
    }

    private void SavePerson(PersonProfile next)
    {
        staffId = next.Id;
        var people = scenario.People;
        UpdatePlan(scenario with { People = people.Any(p => p.Id == next.Id) ?
            people.Select(p => p.Id == next.Id ? next : p).ToArray() : [.. people, next] });
    }

    private void RestoreRestSelection(Scenario previous)
    {
        if (restStart is not >= 0 || form.FindChild(RestSelector, true, false) is not OptionButton) return;
        // The selected start can move to a different row when the schedule is sorted.
        var edited = scenario.People.FirstOrDefault(p => p.Side == Side && p.Id == staffId);
        var original = previous.People.FirstOrDefault(p => p.Id == staffId);
        if (edited != null && original != null &&
            edited.Rest.Except(original.Rest).ToArray() is [var moved] && moved.StartUs == restStart &&
            original.Rest.Except(edited.Rest).ToArray() is [var restored])
            restStart = restored.StartUs;
    }

    private static string ElapsedClock(long us) =>
        $"{us / 3_600_000_000:00}:{us / 60_000_000 % 60:00}:{us % 60_000_000 / 1_000_000m:00.######}";

    private static long ElapsedMicros(LineEdit field, string label)
    {
        var text = field.Text.Trim().Replace(',', '.');
        int colon = text.IndexOf(':');
        if (colon < 0)
        {
            // Decimal parsing can round very long inputs before Micros checks precision.
            int dot = text.IndexOf('.');
            if (dot >= 0 && text.Length > dot + 7 && text.AsSpan(dot + 7).ContainsAnyInRange('1', '9'))
                throw new InvalidDataException($"В поле «{label}» допустимо до шести знаков после запятой.");
            return Micros(field, label);
        }
        if (!long.TryParse(text[..colon], NumberStyles.None, CultureInfo.InvariantCulture, out long hours) ||
            text.EndsWith('.') || !TimeSpan.TryParseExact(text[(colon + 1)..], [@"mm\:ss", @"mm\:ss\.FFFFFF"],
                CultureInfo.InvariantCulture, out var tail))
            throw new InvalidDataException($"В поле «{label}» укажите чч:мм:сс. Минуты и секунды от 00 до 59, до шести знаков после запятой.");
        try
        {
            return checked(hours * 3_600_000_000 + tail.Ticks / TimeSpan.TicksPerMicrosecond);
        }
        catch (OverflowException error)
        {
            throw new ArgumentException($"Слишком большое время в поле «{label}».", error);
        }
    }

    private void RestForm(PersonProfile p)
    {
        var current = restStart == null ? p.Rest.FirstOrDefault() : p.Rest.FirstOrDefault(r => r.StartUs == restStart);
        string Label(RestPeriod r) => $"{(r.Sleep ? "Сон" : "Перерыв")} · {ElapsedClock(r.StartUs)}–{ElapsedClock(r.EndUs)}";
        Labeled("Интервал", Navigate(RestSelector, [.. p.Rest.Select(Label), "+ Новый интервал"],
            current == null ? p.Rest.Length : Array.IndexOf(p.Rest, current),
            i => restStart = i == p.Rest.Length ? -1 : p.Rest[i].StartUs));
        var kind = SelectField("Отдых", ["Перерыв", "Сон"], current?.Sleep == true ? 1 : 0);
        var start = Entry("Начало · чч:мм:сс или с", current == null ? "" : ElapsedClock(current.StartUs));
        var end = Entry("Конец · чч:мм:сс или с", current == null ? "" : ElapsedClock(current.EndUs));
        Note("Считайте часы от начала боя. Например, 60:00:00 — это 2 суток и 12 часов. Можно ввести 216000 секунд.");
        Note("Интервалы могут идти подряд. На отдыхе человек не работает, утомление снижается. Сон также уменьшает недосып.");
        var others = p.Rest.Where(r => r != current);
        if (current != null) form.AddChild(Act("Удалить интервал", () =>
        {
            restStart = null;
            SavePerson(p with { Rest = others.ToArray() });
        }));
        readPlan = () =>
        {
            var next = new RestPeriod(ElapsedMicros(start, "Начало"), ElapsedMicros(end, "Конец"), kind.Selected == 1);
            if (next.StartUs < 0 || next.EndUs <= next.StartUs)
                throw new InvalidDataException("Начало должно быть не меньше нуля, конец — позже начала.");
            if (others.FirstOrDefault(r => next.StartUs < r.EndUs && next.EndUs > r.StartUs) is { } conflict)
                throw new InvalidDataException($"Интервал пересекается с «{Label(conflict)}». Измените начало или конец.");
            restStart = next.StartUs;
            SavePerson(p with { Rest = others.Append(next).OrderBy(r => r.StartUs).ToArray() });
        };
    }
}
