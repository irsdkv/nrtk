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
            var delay = NumericEntry("Подготовка смены, с", Seconds(scenario.HandoverUs), NumericVoiceKind.Seconds);
            Note("Время общее для обеих сторон. Пока идёт подготовка, действует прежнее назначение.");
            Note("Принять управление может свободный оператор с допуском к функции. Подготовка должна закончиться раньше, чем начнётся его перерыв или сон. При совпадении времени смена не начнётся.");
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
        Labeled($"Человек · {TeamPresentation.Name(Side)}", Navigate("StaffMember", profileTab ? labels.Append("+ Сотрудник без актора") : labels,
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
        var fatigue = NumericEntry("Утомление · 0–1", p.Fatigue.ToString());
        var debt = NumericEntry("Недосып · 0–1", p.SleepDebt.ToString());
        if (stored)
        {
            Note(actor == null
                ? "В резерве техник не работает, пока машина не примет его на борт. Без резерва он начнёт бой вне карты и сможет брать работы, если свободен и есть мастерская."
                : "Оператор в резерве не работает до доставки на его адрес. Если убрать его из запаса, он начнёт бой на удалённом посту. Управление назначают отдельно.");
            Note("Чтобы сменить место работы или снять обязательную квалификацию, откройте «Запасы и снабжение» → «Склад и резерв». Выберите сотрудника и нажмите «Убрать из запаса».");
        }
        else
        {
            Note(actor?.Local == true ? "Бортовой оператор находится на основной машине. Её можно сменить в разделе «Участники»."
                : "На карте человек находится на выбранной машине и выбывает при разрушении её основы. Вне карты учитывается труд, потери не оцениваются.");
            Note("Техник обслуживает машины. Для управления нужен актор с квалификацией оператора и допуском к функции. Исполнителя выбирают в разделе «Участники».");
        }
        Note("Утомление и недосып увеличивают время обслуживания и могут замедлить решения. Ночью с 18:00 до 06:00 работа также замедляется.");
        if (current != null && actor == null && !stored)
            form.AddChild(Removal("Удалить сотрудника", () =>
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
        string Label(RestPeriod r) => $"{(r.Sleep ? "Сон" : "Перерыв")} · {AtlasUi.ElapsedClock(r.StartUs)}–{AtlasUi.ElapsedClock(r.EndUs)}";
        Labeled("Интервал", Navigate(RestSelector, [.. p.Rest.Select(Label), "+ Новый интервал"],
            current == null ? p.Rest.Length : Array.IndexOf(p.Rest, current),
            i => restStart = i == p.Rest.Length ? -1 : p.Rest[i].StartUs));
        var kind = SelectField("Отдых", ["Перерыв", "Сон"], current?.Sleep == true ? 1 : 0);
        var start = NumericEntry("Начало · чч:мм:сс или с", current == null ? "" : AtlasUi.ElapsedClock(current.StartUs), NumericVoiceKind.Seconds);
        var end = NumericEntry("Конец · чч:мм:сс или с", current == null ? "" : AtlasUi.ElapsedClock(current.EndUs), NumericVoiceKind.Seconds);
        Note("Считайте часы от начала боя. Например, 60:00:00 — это 2 суток и 12 часов. Можно ввести 216000 секунд.");
        Note("С начала отдыха человек не работает и не даёт команд. Интервалы могут идти подряд. К работе можно вернуться в момент окончания последнего из них.");
        Note("На перерыве утомление снижается, а недосып растёт. Сон снижает и утомление, и недосып.");
        var others = p.Rest.Where(r => r != current);
        if (current != null) form.AddChild(Removal("Удалить интервал", () =>
        {
            restStart = null;
            SavePerson(p with { Rest = others.ToArray() });
        }));

        static long Time(LineEdit field, string label)
        {
            try { return ElapsedMicros(field, label); }
            catch (Exception e) when (e is InvalidDataException or ArgumentException)
            {
                field.GrabFocus();
                throw;
            }
        }

        readPlan = () =>
        {
            var next = new RestPeriod(Time(start, "Начало"), Time(end, "Конец"), kind.Selected == 1);
            if (next.StartUs < 0 || next.EndUs <= next.StartUs)
            {
                (next.StartUs < 0 ? start : end).GrabFocus();
                throw new InvalidDataException("Начало должно быть не меньше нуля, конец — позже начала.");
            }
            if (others.FirstOrDefault(r => next.StartUs < r.EndUs && next.EndUs > r.StartUs) is { } conflict)
            {
                (next.StartUs < conflict.StartUs ? end : start).GrabFocus();
                throw new InvalidDataException($"Интервал пересекается с «{Label(conflict)}». Измените начало или конец.");
            }
            restStart = next.StartUs;
            SavePerson(p with { Rest = others.Append(next).OrderBy(r => r.StartUs).ToArray() });
        };
    }
}
