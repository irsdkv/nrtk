using System.Globalization;

namespace Nrtk;

// Only fixed labels and numerical aggregates enter the console. Model text,
// actor names, coordinates, errors and authentication details stay out.
internal sealed class TerraHeadlessProgress(Action<string> write, string? playerSide = null) : IProgress<TerraProgress>
{
    readonly Dictionary<string, TerraProgress> states = [];
    readonly Lock gate = new();
    string? previous;

    public void Report(TerraProgress value)
    {
        if (playerSide != null && value.Side != playerSide) return;
        lock (gate)
        {
            states[value.Actor] = value;
            var active = states.Values.Where(s => s.Active).ToArray();
            string phase = value.Phase switch
            {
                "Подключение" => "подключение",
                "Подключён" => "сеанс подключён",
                "Подготовка" => "подготовка",
                "Готовность" => "готовность подтверждена",
                "Готово" => "готовность подтверждена",
                "Подготовка завершена" => "подготовка завершена",
                "Пересмотр" => "пересмотр вводных",
                "Решение" => "ожидание решения",
                "Ответ" => "ответ завершён",
                "Инструменты" => "обработка инструментов",
                "Ошибка" => "техническая ошибка",
                "Закрыт" => "сеанс закрыт",
                "Завершено" => "бой завершён",
                _ => "состояние"
            };
            string line = string.Create(CultureInfo.InvariantCulture,
                $"Terra · t={value.NowUs / 1e6:0.###} с · {phase} · готовы {active.Count(s => s.Ready)}/{active.Length} · ожидается {active.Count(s => s.Deciding)} · ответов {states.Values.Sum(s => s.CompletedDecisions)} · инструментов {states.Values.Sum(s => s.ToolCalls)}, ошибок {states.Values.Sum(s => s.ToolErrors)}");
            var wakes = active.Select(s => s.Wakes).OfType<TerraWakeCounts>().ToArray();
            var causes = new (string Name, int Count)[] {
                ("указания", wakes.Sum(w => w.Mandatory)), ("наблюдения", wakes.Sum(w => w.Observations)),
                ("свежесть", wakes.Sum(w => w.Freshness)), ("приказы", wakes.Sum(w => w.Orders)),
                ("функции", wakes.Sum(w => w.Functions)), ("таймер", wakes.Sum(w => w.Timer)),
                ("прочее", wakes.Sum(w => w.Other)) };
            var shown = causes.Where(c => c.Count > 0).Select(c => $"{c.Name}={c.Count}").ToArray();
            if (shown.Length > 0) line += " · поводы: " + string.Join(", ", shown);
            int summary = wakes.Sum(w => w.Summary);
            if (summary > 0) line += $" · к обзору={summary}";
            if (line == previous) return;
            previous = line;
            write(line);
        }
    }
}
