using Godot;

namespace Nrtk;

public partial class Battle
{
    private Control recentPanel = null!;
    private readonly (Label Title, Label Detail)[] rows = new (Label, Label)[3];
    private readonly List<RecentEvent> recent = [];
    private sealed record RecentEvent(string? Replace, string Title, string Detail, string Tooltip, Color Color);
    private readonly Dictionary<string, (long Charter, long Directive, string Reason)> idle = [];

    private void SetupRecent()
    {
        recentPanel = AtlasUi.Place(this, new Control { Name = "RecentEvents" }, 742, 578, 398, 132);
        for (int i = 0; i < rows.Length; i++)
            rows[i] = (Line(i * 44, true), Line(i * 44 + 20, false));

        Label Line(int y, bool heading)
        {
            var label = AtlasUi.Text("", 14, Ink, heading);
            label.ClipText = true;
            label.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
            label.MouseFilter = MouseFilterEnum.Stop;
            return AtlasUi.Place(recentPanel, label, 0, y, 398, 20);
        }
    }

    private void ClearRecent()
    {
        if (recent.Count == 0) return;
        idle.Clear();
        recent.Clear();
        foreach (var (title, detail) in rows)
            title.Text = detail.Text = title.TooltipText = detail.TooltipText = "";
    }

    private void UpdateRecent(IReadOnlyList<Entry> entries)
    {
        // Start from a bounded tail on opening or changing roles, then follow only new entries.
        if (entries.Count - printed > PageSize * 2)
        {
            ClearRecent();
            printed = entries.Count - PageSize * 2;
        }
        bool changed = false;
        while (printed < entries.Count)
        {
            var e = entries[printed++];
            if (!ShowRecent(e)) continue;
            var (title, detail, color) = Summarize(e);
            string source = e.Kind == "start" ? episode.Terrain.Name : e.Source;
            if (view == null && e.Audience is { } recipient && recipient != source)
                source += $" → {recipient}";
            string Heading(string name) => $"{At(e.TimeUs)}   ·   {name}   ·   {title}";
            string heading = Heading(source);
            string tipSource = e.Live == null ? source : PreviewLine(source);
            string tooltip = $"{(tipSource == source ? heading : Heading(tipSource))}\n{detail}";
            if (e.Live is { Observations.Length: > 0 } slice)
            {
                if (slice.Observations[0].Channel == SensorChannel.Radio)
                    detail = RadioSummary(slice.Observations[0]);
                // A tooltip cannot scroll. Keep complete observations and point to this exact journal entry.
                const int preview = 3;
                for (int i = 1; i < Math.Min(preview, slice.Observations.Length); i++)
                    tooltip += "\n" + Report(slice.Observations[i], logged: true);
                if (slice.Observations.Length > preview)
                    tooltip += $"\nЕщё наблюдений · {slice.Observations.Length - preview}" +
                        $"\n«Все записи» → «Наблюдение №{slice.Sequence}»";
            }
            else if (e.Detail != detail) tooltip += "\n" + e.Detail;
            if (e is { Kind: "decision", Input: { } input, Decision.Reply: not null })
            {
                tooltip += $"\nВводные на {At(input.NowUs)} · устав №{input.Brief.Charter.Revision}";
                if (input.Brief.DirectiveRevision > 0)
                    tooltip += $" · указание №{input.Brief.DirectiveRevision}" + (input.Brief.Directive == null ? " снято" : "");
            }
            if (e.Kind is "mail" or "decision") tooltip = TextPreview(tooltip);
            // One current observation and one idle response per source leave room for actions.
            string? replace = e.Kind switch
            {
                "live" => "live " + source,
                "decision" when e.Decision?.Reply is { Actions.Length: 0 } => "idle " + source,
                _ => null
            };
            if (replace != null) recent.RemoveAll(row => row.Replace == replace);
            if (recent.Count == rows.Length) recent.RemoveAt(0);
            recent.Add(new(replace, heading, detail, tooltip, color));
            changed = true;
        }
        if (!changed) return;
        for (int i = 0; i < recent.Count; i++)
        {
            var line = recent[^(i + 1)];
            var (title, detail) = rows[i];
            title.Text = line.Title.ReplaceLineEndings(" ");
            title.AddThemeColorOverride("font_color", line.Color);
            detail.Text = line.Detail.ReplaceLineEndings(" ");
            title.TooltipText = detail.TooltipText = line.Tooltip;
        }
    }

    private string TextPreview(string text)
    {
        const int limit = 12;
        var lines = text.ReplaceLineEndings("\n").Split('\n', limit + 1);
        var font = GetThemeFont("font", "TooltipLabel");
        int size = GetThemeFontSize("font_size", "TooltipLabel");
        bool shortened = lines.Length > limit;
        for (int i = 0; i < Math.Min(limit, lines.Length); i++)
        {
            if (lines[i].Length <= 32 || font.GetStringSize(lines[i], fontSize: size).X <= 800) continue;
            lines[i] = PreviewLine(lines[i]);
            shortened = true;
        }
        return shortened ? string.Join("\n", lines.Take(limit)) + "\n… Полный текст в разделе «Все записи»" : text;
    }

    private static string PreviewLine(string source)
    {
        source = source.ReplaceLineEndings(" ");
        if (source.Length <= 32) return source;
        var name = new System.Globalization.StringInfo(source);
        int length = name.LengthInTextElements;
        return length <= 32 ? name.String :
            name.SubstringByTextElements(0, 16) + "…" + name.SubstringByTextElements(length - 16);
    }

    private bool ShowRecent(Entry e)
    {
        switch (e.Kind)
        {
            case "sample" or "queued" or "sending" or "sent" or "received" or "replaced" or "relay" or "local":
                return false;
            case "telemetry":
                return e.CommandId != null || e.Change != null;
            case "live":
                return e.Live is { Observations.Length: > 0 };
            case "decision" when e.Input is { } input && e.Decision?.Reply is { Actions.Length: 0 } reply:
                var answer = (input.Brief.Charter.Revision, input.Brief.DirectiveRevision, reply.Reason);
                if (idle.TryGetValue(e.Source, out var prior) && prior == answer) return false;
                idle[e.Source] = answer;
                return true;
            case "decision":
                idle.Remove(e.Source);
                return true;
            default:
                return true;
        }
    }

    private (string Title, string Detail, Color Color) Summarize(Entry e)
    {
        if (e.Live is { Observations.Length: > 0 } slice)
            return ($"Поток №{slice.Sequence} · наблюдений {slice.Observations.Length}", Report(slice.Observations[0], logged: true), Teal);
        if (e.Request is { } request)
        {
            string action = request switch
            {
                { Sensor: { } sensor } => sensor.Enabled ? "Включить датчик" : "Выключить датчик",
                { Mechanical.Action: MechanicalAction.Move } => "Переместить механизм",
                { Mechanical.Action: MechanicalAction.Cancel } => "Отменить операцию",
                { Mechanical.Action: MechanicalAction.Place } => "Установить груз",
                { Mechanical.Action: MechanicalAction.Release } => "Освободить крепление",
                { Remote: { } node } => node.Deploy ? "Разместить узел" : "Переключить узел",
                _ => e.Decision?.Reply?.Reason ?? FunctionProfile.Label(request.Function)
            };
            return ($"Запрос №{Message.Number(request.Id)} → {request.Vehicle}", action, Ink);
        }
        if (e.Kind == "decision")
        {
            if (e.Decision?.Reply is not { } reply) return ("Нет ответа", e.Detail, Red);
            string title = reply.Actions.Length == 0 ? "Нет новых запросов" : "Решение";
            if (e.Input is { } input)
                title += input.Brief.DirectiveRevision > 0 && input.Brief.Directive != null
                    ? $" · указание №{input.Brief.DirectiveRevision}" : $" · данные на {At(input.NowUs)}";
            return (title, reply.Reason, reply.Actions.Length == 0 ? Muted : Teal);
        }
        if (e.Kind == "telemetry" && e.CommandId == null && e.Change is { SampleUs: long time } change)
            return ($"Получен замер за {At(time)}", change.Detail, change.Available == false ? Red : Teal);
        var (label, color) = e.Kind switch
        {
            "telemetry" => ("Ответ машины в снимке", Ink),
            "ack" => ("Доставлено адресату", Muted),
            "accepted" => ("Команда принята", Teal),
            "refused" or "action-refused" => ("Отказ", Red),
            "intervention" => ("Изменение", Ink),
            "control-request" => ("Запрос на изменение", Ink),
            "control" => ("Распоряжение принято", Teal),
            "preparation" => ("Подготовка смены", Ink),
            "control-refused" or "control-answer" or "handover-refused" => ("Распоряжение отклонено", Red),
            "assignment" => ("Назначение изменено", Teal),
            "assignment-notice" => ("Сведения о назначении", Teal),
            "permission" or "permission-notice" => ("Права", Ink),
            "unconfirmed" => ("Нет подтверждения", Red),
            "program-error" or "technical-end" => ("Сбой программы", Red),
            "lost" or "conflict" or "overflow" or "expired" or "interrupted" => ("Сбой передачи", Red),
            "mail" => ("Сообщение", Teal),
            "task" or "task-received" or "task-request" => ("Задача", Ink),
            _ => ("Событие", Ink)
        };
        return (label, e.Detail, color);
    }
}
