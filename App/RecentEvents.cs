using Godot;

namespace Nrtk;

public partial class Battle
{
    private Control recentPanel = null!;
    private readonly (Button Open, Label Title, Label Detail)[] rows = new (Button, Label, Label)[3];
    private Label eventSource = null!, eventStamp = null!;
    private Button backToEvents = null!;
    private Label newerEvent = null!;
    private int openedOrder;
    private readonly List<RecentEvent> recent = [];
    private sealed record RecentEvent(int Order, string? Replace, string Title, string Detail, string Tooltip, Color Color);
    private readonly Dictionary<string, (long Charter, long Directive, string Reason)> idle = [];

    private void SetupRecent()
    {
        recentPanel = AtlasUi.Place(this, new Control { Name = "RecentEvents" }, 742, 578, 398, 132);
        for (int i = 0; i < rows.Length; i++)
        {
            int index = i;
            var button = AtlasUi.Place(recentPanel, new Button
            {
                Name = $"Event{i}", Visible = false, MouseDefaultCursorShape = CursorShape.PointingHand,
                ActionMode = BaseButton.ActionModeEnum.Press
            }, 0, i * 44, 398, 44);
            Paint(button, AtlasUi.Paper, Ink);
            button.Pressed += () => OpenRecent(index);
            rows[i] = (button, Line(button, 0, true, width: 383), Line(button, 20, false, width: 383));
            AtlasUi.Place(button, AtlasUi.Text("›", 20, Teal, true), 386, 0, 12, 44);
        }
        eventSource = Line(this, 345, true, 742, 280);
        newerEvent = AtlasUi.Place(this, AtlasUi.Text("В сводке есть новые события", 13, Ink, true), 742, 365, 280, 16);
        newerEvent.HorizontalAlignment = HorizontalAlignment.Center;
        newerEvent.AddThemeStyleboxOverride("normal", new StyleBoxFlat { BgColor = AtlasUi.Gold });
        eventStamp = Line(this, 382, false, 742);
        backToEvents = MakeButton("К сводке", 1028, 345, 112, 32, () => ShowPage(Page.Guide));
        Paint(backToEvents, Teal, Colors.White);

        Label Line(Control parent, int y, bool heading, int x = 0, int width = 398)
        {
            var label = AtlasUi.Text("", 14, Ink, heading);
            label.ClipText = true;
            label.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
            return AtlasUi.Place(parent, label, x, y, width, 20);
        }
    }

    private string EventSource(Entry item)
    {
        string source = item.Kind == "start" ? episode.Terrain.Name : JournalSource(item.Kind, item.Source);
        return view == null && item.Audience is { } recipient && recipient != source
            ? $"{source} → {recipient}" : source;
    }

    private void OpenRecent(int index)
    {
        if (!recentPanel.IsVisibleInTree() || index >= recent.Count) return;
        // Order is local to the selected timeline. Read once, before later events move the row.
        var item = Entries[recent[^(index + 1)].Order - 1];
        OpenDeskEvent(item);
    }

    private void OpenDeskEvent(Entry item)
    {
        openedOrder = item.Order;
        ShowPage(Page.Event);
        string source = EventSource(item);
        eventSource.Text = source.ReplaceLineEndings(" ");
        if (eventSource.Text != source || AtlasUi.Bold.GetStringSize(source, fontSize: 14).X > eventSource.Size.X)
            Line(source, Teal, true);
        if (item.Live is { } slice)
        {
            int count = slice.Observations.Length;
            eventStamp.Text = $"Получено {At(item.TimeUs)} · Поток №{slice.Sequence} · наблюдений {count}";
            for (int i = 0; i < count; i++)
                Line(Report(slice.Observations[i], logged: true, position: $"{i + 1}/{count}"));
        }
        else
        {
            eventStamp.Text = $"{At(item.TimeUs)} · {Summarize(item).Title}".ReplaceLineEndings(" ");
            WriteEvent(panel, item);
        }
        panel.ScrollToLine(0);
        backToEvents.GrabFocus();
    }

    private void UpdateNewerEvent()
    {
        bool newer = page == Page.Event && recent.Count > 0 && recent[^1].Order > openedOrder;
        newerEvent.Visible = newer;
        var ink = newer ? Ink : Colors.White;
        if (backToEvents.GetThemeColor("font_color") != ink)
            Paint(backToEvents, newer ? AtlasUi.Gold : Teal, ink);
        backToEvents.TooltipText = newer ? "В сводке есть более свежие события · Esc" : "Вернуться к сводке · Esc";
    }

    private void ClearRecent()
    {
        if (recent.Count == 0) return;
        idle.Clear();
        recent.Clear();
        foreach (var (button, title, detail) in rows)
        {
            button.Visible = false;
            button.TooltipText = title.Text = detail.Text = "";
        }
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
            string source = EventSource(e);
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
                    tooltip += $"\nЕщё наблюдений · {slice.Observations.Length - preview}";
                // Three radio reports take four lines each, plus the heading and remaining count.
                tooltip = TextPreview(tooltip, limit: 14, more: slice.Observations.Length > preview);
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
            recent.Add(new(e.Order, replace, heading, detail, tooltip, color));
            changed = true;
        }
        if (!changed) return;
        if (page == Page.Event) UpdateNewerEvent();
        for (int i = 0; i < recent.Count; i++)
        {
            var line = recent[^(i + 1)];
            var (button, title, detail) = rows[i];
            button.Visible = true;
            title.Text = line.Title.ReplaceLineEndings(" ");
            title.AddThemeColorOverride("font_color", line.Color);
            detail.Text = line.Detail.ReplaceLineEndings(" ");
            button.TooltipText = line.Tooltip;
        }
    }

    private string TextPreview(string text, int limit = 12, bool more = false)
    {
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
        if (shortened) return string.Join("\n", lines.Take(limit)) + "\n… Нажмите, чтобы открыть всю запись.";
        return more ? text + "\nНажмите, чтобы открыть всю запись." : text;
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
            return ($"Запрос №{Message.Number(request.Id)} → {request.Vehicle}", CommandText(e, request), Ink);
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
            "ack" => ("Только доставка", Muted),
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
            "task-request" => ("Запрос по задаче", Ink),
            "task-received" => ("Получен запрос", Ink),
            "task" => ("Решение по задаче", Ink),
            _ => ("Событие", Ink)
        };
        return (label, e.Detail, color);
    }
}
