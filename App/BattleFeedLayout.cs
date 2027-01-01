using Godot;

namespace Nrtk;

public partial class Battle
{
    // Per-column controls and only the bounded reading context currently on screen.
    private sealed class ReportColumn(VBoxContainer root, ScrollContainer scroll, VBoxContainer list,
        Label empty, BattleFeedLane lane)
    {
        public readonly VBoxContainer Root = root, List = list;
        public readonly ScrollContainer Scroll = scroll;
        public readonly Label Empty = empty;
        public readonly BattleFeedLane Lane = lane;
        public readonly HashSet<string> ReadingRows = [];
        public string? Anchor;
        public float Offset;
        public int ScrollVersion;
    }
    private sealed record ReportRow(VBoxContainer Root, Label Source, Label Gist, Label Age,
        VBoxContainer Body, ReportColumn Column, Action Layout);

    private ReportColumn CreateBattleReportColumn(Control parent, string name, string? title, Color color)
    {
        var root = new VBoxContainer { Name = name, SizeFlagsHorizontal = SizeFlags.ExpandFill,
            SizeFlagsVertical = SizeFlags.ExpandFill };
        root.AddThemeConstantOverride("separation", 2); parent.AddChild(root);
        if (title != null)
        {
            var label = AtlasUi.Text(title, 14, color, true); label.Name = "TeamLabel";
            label.CustomMinimumSize = new(0, 20); root.AddChild(label);
        }
        var scroll = new ScrollContainer { Name = "BattleReportsScroll", HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled,
            SizeFlagsHorizontal = SizeFlags.ExpandFill, SizeFlagsVertical = SizeFlags.ExpandFill, FollowFocus = false };
        root.AddChild(scroll); AtlasUi.StyleDetails(scroll, title == null ? "Доклады и сообщения боя" : $"{title}: доклады и сообщения");
        if (title != null)
        {
            var panel = new StyleBoxFlat { BgColor = color.Lerp(AtlasUi.White, .94f) };
            panel.SetContentMarginAll(5); scroll.AddThemeStyleboxOverride("panel", panel);
        }
        var list = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        list.AddThemeConstantOverride("separation", 3); scroll.AddChild(list);
        var empty = AtlasUi.Text(title == null ? "" : "Лента пуста. История — в журнале.", 12, Muted);
        empty.AutowrapMode = TextServer.AutowrapMode.WordSmart; list.AddChild(empty);
        var column = new ReportColumn(root, scroll, list, empty, title == "Красные" ? BattleFeedLane.Red :
            title == "Синие" ? BattleFeedLane.Blue : BattleFeedLane.Common);
        scroll.GetVScrollBar().Changed += () => RestoreBattleFeedReadingAnchor(column);
        void UserScroll(InputEvent input)
        {
            if (input is InputEventPanGesture or
                InputEventMouseButton { Pressed: true, ButtonIndex: MouseButton.WheelUp or MouseButton.WheelDown } or
                InputEventKey { Pressed: true, Keycode: Key.Up or Key.Down or Key.Pageup or Key.Pagedown or Key.Home or Key.End })
                PauseBattleFeedAuto(column);
        }
        scroll.GuiInput += UserScroll;
        scroll.ScrollStarted += () => PauseBattleFeedAuto(column);
        scroll.GetVScrollBar().GuiInput += input =>
        {
            UserScroll(input);
            if (input is InputEventMouseButton { Pressed: true }) PauseBattleFeedAuto(column);
        };
        scroll.Resized += () =>
        {
            foreach (var row in battleReportRows.Values.Where(r => r.Column == column)) row.Layout();
            RestoreBattleFeedReadingAnchor(column);
        };
        return column;
    }

    private void SetupBattleReportReader(VBoxContainer layout)
    {
        battleReportReader = new ScrollContainer { Name = "ReportReader", Visible = false,
            HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled, SizeFlagsVertical = SizeFlags.ExpandFill };
        layout.AddChild(battleReportReader); AtlasUi.StyleDetails(battleReportReader, "Текст выбранного доклада");
        battleReportReaderContent = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        battleReportReader.AddChild(battleReportReaderContent);
        var heading = new HBoxContainer(); battleReportReaderContent.AddChild(heading);
        battleReportReaderSource = AtlasUi.Text("", 11, Teal, true);
        battleReportReaderSource.ClipText = true; battleReportReaderSource.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        battleReportReaderSource.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
        heading.AddChild(battleReportReaderSource);
        var close = AtlasUi.ActionButton("К ленте", () =>
        {
            CloseBattleReportReader(); battleReportOpen = null;
            RefreshBattleReportPresentation(); RenderBattleReportRows();
            foreach (var notice in battleNotices) if (battleReportRows.ContainsKey(notice.Key)) UpdateBattleReportRow(notice);
        }, AtlasAction.Link);
        close.Name = "CloseReportReader"; close.AddThemeFontSizeOverride("font_size", 11);
        heading.AddChild(close);
    }

    private void CloseBattleReportReader()
    {
        if (battleReportReader == null) return;
        foreach (var row in battleReportRows.Values)
            if (row.Body.GetParent() == battleReportReaderContent) { row.Body.Hide(); row.Body.Reparent(row.Root, false); }
        battleReportReader.Hide(); battleReportReaderSource.Text = battleReportReaderSource.TooltipText = "";
    }

    private void RefreshBattleReportPresentation()
    {
        if (battleReportHost == null || battleReportReader == null) return;
        bool research = ResearchBattleFeed, reading = research && battleReportReader.Visible;
        battleReportActorColumn.Root.Visible = !research;
        battleReportTeams.Visible = research && episode.Scenario.CommandModel && !reading;
        foreach (var column in new[] { battleReportRed, battleReportBlue })
            column.Empty.Text = battleResearchRecovering ? "Ищем решения…" :
                "Пока нет решений командования.";
        var common = battleNotices.Where(n => n.Lane == BattleFeedLane.Common).ToArray();
        bool commonVisible = research && !reading && common.Length > 0 && battleReportHost.Size.Y >= 164;
        battleReportCommon.Visible = commonVisible;
        if (commonVisible)
        {
            var notice = !battleReportAuto.ButtonPressed && battleReportCommonKey is { } key
                ? common.FirstOrDefault(n => n.Key == key) ?? common[0] : common[0];
            battleReportCommonKey = notice.Key;
            battleReportCommon.Text = $"Общие ({common.Length}) · {HudClock(notice.TimeUs)} · {notice.SourceCaption ?? notice.Source} · {BattleFeedText.CommonPreview(notice)}";
            battleReportCommon.TooltipText = $"{notice.SourceCaption ?? notice.Source} · {notice.Title}: {notice.Gist}\n" +
                $"Получено/зафиксировано {At(notice.TimeUs)}\nПоказано одно из {common.Length} последних общих сообщений. Остальная история — в «Журнале».";
        }
        else if (!reading) battleReportCommonKey = null;
        if (research && !episode.Scenario.CommandModel)
        {
            battleReportAuto.Hide();
            battleReportScope.Text = "Бой без Terra";
            battleReportScope.TooltipText = "В этом бою действуют встроенные программы. Для решений командиров выберите «Командиры Terra…» при подготовке.";
            return;
        }
        battleReportAuto.Show();
        battleReportScope.Text = research ? "Решения штабов" : $"Сведения: {view?.Actor}";
        if (research && common.Length > 0 && !commonVisible && !reading) battleReportScope.Text += $" · общие {common.Length}";
        if (research && (battleResearchRecovering || battleResearchLiveCursor < Entries.Count))
            battleReportScope.Text = "Ищем решения…";
        else if (battleReportCursor < Entries.Count) battleReportScope.Text += " · ещё события";
        battleReportScope.TooltipText = (research && (battleResearchRecovering || battleResearchLiveCursor < Entries.Count)
            ? "Восстанавливаем решения небольшими шагами. Уже найденные сведения сохраняют исходное время.\n" : "") + (research ? "Пояснения и поручения командиров и лейтенантов Terra. Красные слева, Синие справа. Исполнение проверяйте в журнале." : battleReportScope.Text) +
            "\nЭто краткая лента последних сведений. Полная история — в журнале.\nСтарые доклады остаются датированными сведениями; принятие команды не подтверждает действие.";
    }

    private void CreateBattleReportRow(BattleNotice notice, ReportColumn column)
    {
        var root = new VBoxContainer { Name = "ReportRow", SizeFlagsHorizontal = SizeFlags.ExpandFill };
        root.AddThemeConstantOverride("separation", 2);
        column.List.AddChild(root);
        int epoch = battleReportEpoch;
        root.ItemRectChanged += () =>
        {
            if (epoch == battleReportEpoch && notice.Key == column.Anchor) RestoreBattleFeedReadingAnchor(column);
        };
        var open = AtlasUi.ActionButton("", () => { if (epoch == battleReportEpoch) ToggleBattleReport(notice.Key); }, AtlasAction.Secondary);
        open.FocusEntered += () => { if (epoch == battleReportEpoch) PauseBattleFeedAuto(); };
        open.GuiInput += input => { if (epoch == battleReportEpoch && input is InputEventMouseButton { Pressed: true }) PauseBattleFeedAuto(); };
        open.MouseEntered += () => { if (epoch == battleReportEpoch) battleReportHover = notice.Key; };
        open.MouseExited += () => { if (epoch == battleReportEpoch && battleReportHover == notice.Key) battleReportHover = null; };
        open.Name = "OpenReport";
        open.AccessibilityName = $"{notice.SourceCaption ?? notice.Source} · {notice.Title}: {notice.Gist}";
        root.AddChild(open);
        var text = new Control { MouseFilter = MouseFilterEnum.Ignore };
        open.AddChild(text); text.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        Label Caption(string name, int size, Color color, bool strong = false)
        {
            var label = AtlasUi.Text("", size, color, strong);
            label.Name = name; label.MouseFilter = MouseFilterEnum.Ignore; label.ClipText = true;
            label.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
            label.VerticalAlignment = VerticalAlignment.Top;
            text.AddChild(label); return label;
        }
        var source = Caption("ReportSource", 11, Teal, true);
        bool narrow = ResearchBattleFeed;
        if (narrow) { source.AutowrapMode = TextServer.AutowrapMode.WordSmart; source.MaxLinesVisible = 2; }
        var gist = Caption("ReportGist", 13, Ink);
        gist.AutowrapMode = TextServer.AutowrapMode.WordSmart; gist.MaxLinesVisible = 2;
        var age = Caption("ReportAge", 11, Muted);
        var read = Caption("ReportRead", 11, Teal, true); read.Text = "Читать ›";
        Button? reply = null;
        if (notice.Kind == BattleNoticeKind.Mail && !narrow)
        {
            reply = AtlasUi.ActionButton("Ответить", () => ReplyBattleReport(notice, epoch), AtlasAction.Link);
            reply.Name = "ReplyReport"; reply.AddThemeFontSizeOverride("font_size", 12);
            reply.CustomMinimumSize = new(80, 20);
            reply.FocusEntered += () => { if (epoch == battleReportEpoch) PauseBattleFeedAuto(); };
            reply.GuiInput += input => { if (epoch == battleReportEpoch && input is InputEventMouseButton { Pressed: true }) PauseBattleFeedAuto(); };
            reply.Disabled = battleReportActor == null;
            reply.TooltipText = battleReportActor == null ? "Выберите участника в «Чьи сведения»." :
                "Подготовить ответ от выбранного участника. Ничего не отправляется; существующий черновик сохраняется.";
            open.AddChild(reply);
        }
        void LayoutText()
        {
            float width = Math.Max(1, open.Size.X - 14);
            float sourceLine = Mathf.Ceil(source.GetThemeFont("font").GetHeight(source.GetThemeFontSize("font_size")));
            float lineHeight = Mathf.Ceil(gist.GetThemeFont("font").GetHeight(gist.GetThemeFontSize("font_size")));
            int spacing = gist.GetThemeConstant("line_spacing");
            float sourceHeight = sourceLine;
            if (narrow)
            {
                source.CustomMaximumSize = new(width, 2 * sourceLine + source.GetThemeConstant("line_spacing"));
                source.Size = source.CustomMaximumSize;
                int sourceLines = Math.Clamp(source.GetLineCount(), 1, 2);
                sourceHeight = sourceLines * sourceLine + (sourceLines - 1) * source.GetThemeConstant("line_spacing");
            }
            float footerHeight = Mathf.Ceil(age.GetThemeFont("font").GetHeight(age.GetThemeFontSize("font_size")));
            if (reply != null) footerHeight = Math.Max(footerHeight, reply.GetCombinedMinimumSize().Y);
            int maxLines = narrow ? 6 : 2;
            if (narrow && column.Scroll.Size.Y > 0)
                maxLines = Math.Clamp((int)((column.Scroll.Size.Y - sourceHeight - footerHeight - 16 + spacing) /
                    (lineHeight + spacing)), 1, maxLines);
            gist.MaxLinesVisible = maxLines;
            gist.CustomMinimumSize = Vector2.Zero;
            gist.CustomMaximumSize = new(width, maxLines * lineHeight + (maxLines - 1) * spacing);
            gist.Size = gist.CustomMaximumSize;
            int lines = Math.Clamp(gist.GetLineCount(), 1, maxLines);
            float gistHeight = lines * lineHeight + (lines - 1) * spacing;
            open.CustomMinimumSize = new(0, sourceHeight + gistHeight + footerHeight + 6);
            source.Position = new(7, 3);
            source.CustomMaximumSize = new(Math.Max(1, width - (narrow ? 0 : 60)), sourceHeight);
            source.Size = source.CustomMaximumSize;
            read.Position = new(7 + Math.Max(0, width - 52), narrow ? 3 + sourceHeight + gistHeight : 3);
            read.Size = new(52, narrow ? footerHeight : sourceHeight);
            gist.Position = new(7, 3 + sourceHeight);
            gist.CustomMinimumSize = new(0, gistHeight);
            gist.CustomMaximumSize = new(width, gistHeight); gist.Size = gist.CustomMaximumSize;
            age.Position = new(7, 3 + sourceHeight + gistHeight);
            age.Size = new(Math.Max(1, width - (narrow ? 56 : reply == null ? 0 : 82)), footerHeight);
            if (reply != null)
            {
                reply.Position = new(7 + Math.Max(0, width - 80), age.Position.Y); reply.Size = new(80, footerHeight);
            }
        }
        open.Resized += LayoutText;
        LayoutText();
        var body = new VBoxContainer { Name = "ReportText", Visible = false };
        root.AddChild(body);
        battleReportRows.Add(notice.Key, new(root, source, gist, age, body, column, LayoutText));
    }

    private void UpdateBattleReportRow(BattleNotice notice)
    {
        var row = battleReportRows[notice.Key];
        string destination = notice.Recipient != null && notice.Recipient != notice.Source ? $" → {notice.Recipient}" : "";
        row.Source.Text = $"{HudClock(notice.TimeUs)} · {notice.SourceCaption ?? notice.Source}{destination}";
        row.Source.TooltipText = row.Source.Text;
        string preview = ResearchBattleFeed ? notice.Gist : $"{notice.Title}: {notice.Gist}";
        if (row.Gist.Text != preview) { row.Gist.Text = preview; row.Layout(); }
        row.Gist.TooltipText = "Нажмите, чтобы прочитать доклад полностью";
        bool old = notice.Kind != BattleNoticeKind.Mail && notice.SampleUs is { } sample && Stale(sample);
        row.Age.Text = notice.SampleUs is { } measured ? notice.Kind == BattleNoticeKind.Mail
            ? $"Сведения от {HudClock(measured)} · {HudAge(measured)} назад"
            : $"{(old ? "Последние сведения" : "Замер")} · {HudAge(measured)} назад"
            : $"Событие · {HudAge(notice.TimeUs)} назад";
        row.Age.TooltipText = row.Age.Text + $"\nПолучено/зафиксировано {At(notice.TimeUs)}";
        if (ResearchBattleFeed) row.Age.Text = $"{HudAge(notice.SampleUs ?? notice.TimeUs)} назад";
        row.Age.AddThemeColorOverride("font_color", old ? Red : Muted);
    }

    private void ToggleBattleReport(string key)
    {
        var notice = battleNotices.FirstOrDefault(n => n.Key == key);
        if (notice == null) return;
        PauseBattleFeedAuto();
        bool open = battleReportOpen != key;
        CloseBattleReportReader();
        foreach (var row in battleReportRows.Values) row.Body.Hide();
        battleReportOpen = open ? key : null;
        if (!open) return;
        if (!battleReportRows.ContainsKey(key)) CreateBattleReportRow(notice, battleReportActorColumn);
        var body = battleReportRows[key].Body;
        foreach (var child in body.GetChildren()) { body.RemoveChild(child); child.QueueFree(); }
        var text = new RichTextLabel
        {
            FitContent = true, ScrollActive = false, SelectionEnabled = true,
            AutowrapMode = TextServer.AutowrapMode.WordSmart, SizeFlagsHorizontal = SizeFlags.ExpandFill
        };
        text.AddThemeFontOverride("normal_font", AtlasUi.Body);
        text.AddThemeFontSizeOverride("normal_font_size", 13); text.AddThemeColorOverride("default_color", Ink);
        StyleTextSelection(text); body.AddChild(text);
        text.AddText($"Получено/зафиксировано {At(notice.TimeUs)}\n");
        if (ResearchBattleFeed && notice.Detail != null)
            text.AddText(notice.Detail + "\n");
        else if (notice.MailId is { } id && view is { } actor && id <= actor.Inbox.Count)
        {
            var mail = actor.Inbox[(int)id - 1];
            text.AddText($"Написано {At(mail.CreatedUs)}\n{mail.Text}\n");
            if (mail.Forwarded is { } contact)
                text.AddText($"Оценка «{contact.Source}» от {At(contact.SampleUs)} · {PositionText(contact.Estimate)} ±{Measure(contact.ErrorM)} м\n");
        }
        else if (notice.Order is { } order && order <= Entries.Count)
        {
            var entry = Entries[order - 1];
            text.AddText(entry.Detail + "\n");
            foreach (var request in RequestLines(entry)) text.AddText(request + "\n");
            if (entry.Live is { } live)
                foreach (var observation in live.Observations) text.AddText(Report(observation, logged: true) + "\n");
            if (entry.Task is { } task) text.AddText(TaskOrderText(task, received: true) + "\n");
        }
        else if (notice.Live is { } slice)
            foreach (var observation in slice.Observations) text.AddText(Report(observation, logged: true) + "\n");
        else text.AddText((notice.Detail ?? notice.Gist) + "\n");
        var actions = new HBoxContainer(); body.AddChild(actions);
        int epoch = battleReportEpoch;
        if (notice.Kind == BattleNoticeKind.Mail)
        {
            var reply = AtlasUi.ActionButton("Ответить…", () => ReplyBattleReport(notice, epoch), AtlasAction.Link);
            reply.Disabled = battleReportActor == null; actions.AddChild(reply);
            reply.TooltipText = battleReportActor == null ? "Для письма выберите участника в «Чьи сведения»." :
                "Открыть почту этого участника. Ничего не отправляется; существующий черновик сохраняется.";
        }
        if (notice.Order is { } eventOrder)
            actions.AddChild(AtlasUi.ActionButton("Журнал  ›", () =>
            {
                if (epoch == battleReportEpoch && eventOrder <= Entries.Count) OpenDeskEvent(Entries[eventOrder - 1]);
            }, AtlasAction.Link));
        foreach (var action in actions.GetChildren().OfType<Button>())
        {
            action.AddThemeFontSizeOverride("font_size", 12); action.CustomMinimumSize = new(0, 20);
        }
        body.Show();
        if (ResearchBattleFeed)
        {
            battleReportReaderSource.Text = $"{HudClock(notice.TimeUs)} · {notice.SourceCaption ?? notice.Source}" +
                (notice.Recipient is { } recipient && recipient != notice.Source ? $" → {recipient}" : "");
            battleReportReaderSource.TooltipText = battleReportReaderSource.Text;
            body.Reparent(battleReportReaderContent, false); battleReportReader.Show();
            battleReportReader.ScrollVertical = 0; RefreshBattleReportPresentation();
        }
    }

}
