using Godot;

namespace Nrtk;

public partial class Workshop
{
    private void NetworkForm()
    {
        var fleet = Fleet;
        var terminals = scenario.Terminals.Where(t => t.Station?.Side == Side || fleet.Contains(t.Vehicle))
            .Select(t => t.Id).ToHashSet();
        var links = scenario.Links.Where(l => l.Line == null && terminals.Contains(l.From)).ToArray();
        if (links.Length == 0)
        {
            Note("У стороны нет явно заданных беспроводных каналов.");
            form.AddChild(Act("Настроить сеть связи", OpenNetwork));
            return;
        }
        provisionRow = Math.Min(provisionRow, links.Length - 1);
        Labeled("Канал связи", Navigate("ServiceLink", links.Select(l => ChannelLabel(l) +
            (scenario.Networks.Any(n => n.Link == l.Id) ? " · есть окно" : "")), provisionRow, i => provisionRow = i));
        WindowFields(links[provisionRow].Id);
    }

    private void WindowFields(string link)
    {
        var current = scenario.Networks.FirstOrDefault(n => n.Link == link);
        var open = NumericEntry("Открытие, с от начала", Seconds(current?.OpenUs ?? 0), NumericVoiceKind.Seconds);
        var close = NumericEntry("Закрытие, с от начала", Seconds(current?.CloseUs ?? scenario.DurationUs), NumericVoiceKind.Seconds);
        Note("Вне окна связь по этому направлению недоступна. Внутри окна действуют перерывы направления и ограничения оборудования.");
        if (current != null)
            form.AddChild(Act("Снять ограничение по времени", () =>
                UpdatePlan(scenario with { Networks = scenario.Networks.Where(n => n != current).ToArray() })));
        readPlan = () =>
        {
            var next = new NetworkWindow(link, Micros(open, "Открытие"), Micros(close, "Закрытие"));
            if (next.OpenUs < 0 || next.CloseUs <= next.OpenUs)
                throw new InvalidDataException("Открытие от 0 с, закрытие позже открытия.");
            UpdatePlan(scenario with { Networks = current == null ? [.. scenario.Networks, next] :
                scenario.Networks.Select(n => n == current ? next : n).ToArray() });
        };
    }

    private void ServiceForm(string source, bool observe)
    {
        var reports = scenario.Reports.Where(r => r.Source == source).ToArray();
        var impacts = scenario.Impacts.Where(e => e.Source == source).ToArray();
        var labels = observe ? reports.Select(r =>
            $"{Seconds(r.AtUs)} с · {(r.Radio ? "Радио" : "Наблюдение")} → {r.Recipient}") :
            impacts.Select(e => $"{Seconds(e.AtUs)} с · ({e.Center.X}, {e.Center.Y}) м · радиус {e.RadiusM} м");
        provisionRow = Math.Min(provisionRow, observe ? reports.Length : impacts.Length);
        Labeled($"Сервис · {source}", Navigate("ExternalEvent", [.. labels, "+ Новое событие"],
            provisionRow, i => provisionRow = i));
        var report = observe ? reports.ElementAtOrDefault(provisionRow) : null;
        var impact = observe ? null : impacts.ElementAtOrDefault(provisionRow);
        var time = NumericEntry("От начала боя, с", Seconds(report?.AtUs ?? impact?.AtUs ?? 0), NumericVoiceKind.Seconds);
        var point = Coordinates(report?.Center ?? impact?.Center);
        var radius = NumericEntry("Радиус области, м", (report?.RadiusM ?? impact?.RadiusM)?.ToString() ?? "");
        var chance = NumericEntry("Вероятность · 0–1", (report?.Chance ?? impact?.Chance)?.ToString() ?? "");
        var magnitude = NumericEntry(observe ? "Погрешность, м" : "Урон, ед.", (report?.ErrorM ?? impact?.Damage)?.ToString() ?? "");
        var method = observe ? SelectField("Наблюдение", ["Визуальное", "Радиоизлучение"], report?.Radio == true ? 1 : 0) : null;
        var recipient = observe ? SelectField("Кому отправить", People, report == null ? 0 : Array.IndexOf(People, report.Recipient)) : null;
        Note(observe ? "Одна попытка получить отметку. Для визуального наблюдения важны свет и погода, для радионаблюдения — передача сигнала. Донесение идёт по обычной связи."
            : "Одно условное воздействие в заданной области. Результат зависит от положения и состояния объектов в этот момент.");
        if (report != null || impact != null)
            form.AddChild(Removal("Удалить событие", () => UpdatePlan(observe
                ? scenario with { Reports = scenario.Reports.Where(r => !ReferenceEquals(r, report)).ToArray() }
                : scenario with { Impacts = scenario.Impacts.Where(e => !ReferenceEquals(e, impact)).ToArray() })));
        readPlan = () =>
        {
            long at = Micros(time, "От начала боя");
            if (at < 0) throw new InvalidDataException("Время события не может быть отрицательным.");
            if (point() is not { } center || !new Terrain(scenario.Map).Contains(center))
                throw new InvalidDataException("Задайте обе координаты центра в пределах карты.");
            double meters = Parse<double>(radius.Text, "Радиус области");
            double probability = Parse<double>(chance.Text, "Вероятность");
            double value = Parse<double>(magnitude.Text, observe ? "Погрешность" : "Урон");
            if (meters <= 0 || probability is < 0 or > 1)
                throw new InvalidDataException("Радиус должен быть положительным, вероятность от 0 до 1.");
            if (value <= 0) throw new InvalidDataException(observe ? "Укажите положительную погрешность." : "Укажите положительный урон.");
            if (observe)
            {
                if (recipient!.Selected < 0) throw new InvalidDataException("Выберите получателя донесения.");
                var next = new ExternalReport(source, recipient.Text, at, center, meters, value, probability, method!.Selected == 1);
                UpdatePlan(scenario with { Reports = report == null ? [.. scenario.Reports, next] :
                    scenario.Reports.Select(r => ReferenceEquals(r, report) ? next : r).ToArray() });
            }
            else
            {
                var next = new ExternalImpact(source, at, center, meters, value, probability);
                UpdatePlan(scenario with { Impacts = impact == null ? [.. scenario.Impacts, next] :
                    scenario.Impacts.Select(e => ReferenceEquals(e, impact) ? next : e).ToArray() });
            }
        };
    }
}
