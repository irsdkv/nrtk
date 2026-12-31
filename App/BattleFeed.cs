using Godot;

namespace Nrtk;

public partial class Battle
{
    private Control? battleReportHost;
    private Label battleReportScope = null!, battleReportEmpty = null!;
    private Button battleReportAuto = null!;
    private ScrollContainer battleReportScroll = null!;
    private VBoxContainer battleReportList = null!;
    private readonly List<BattleNotice> battleNotices = [];
    private readonly HashSet<string> battleReportReadingRows = [];
    private readonly Dictionary<string, (VBoxContainer Root, Label Source, Label Gist, Label Age, VBoxContainer Body, Action Layout)> battleReportRows = [];
    private Episode? battleReportEpisode;
    private string? battleReportActor, battleReportOpen, battleReportHover, battleReportReadingAnchor;
    private int battleReportCursor, battleMailCursor, battleReportEpoch, battleReportUnread, battleReportScrollVersion;
    private long battleReportSecond = -1;
    private float battleReportReadingOffset;
    private bool battleReportWasVisible;
    private int BattleFeedUnread => battleReportUnread;
    private bool BattleFeedKeyboardActive => battleReportHost?.IsVisibleInTree() == true &&
        GetViewport().GuiGetFocusOwner() is { } focus && battleReportHost.IsAncestorOf(focus);

    private void ReleaseBattleFeedFocusOutside(InputEvent input)
    {
        if (BattleFeedKeyboardActive && input is InputEventMouseButton { Pressed: true } pointer &&
            !battleReportHost!.GetGlobalRect().HasPoint(pointer.Position)) GetViewport().GuiReleaseFocus();
    }

    // Called only when the compact card releases the host. The shell owns its rectangle and visibility.
    private void SetupBattleFeed(Control host)
    {
        battleReportHost = host;
        var layout = new VBoxContainer { Name = "BattleReports", SizeFlagsHorizontal = SizeFlags.ExpandFill };
        host.AddChild(layout); layout.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        layout.AddThemeConstantOverride("separation", 3);
        var header = new Control { Name = "ReportHeader", CustomMinimumSize = new(0, 20), MouseFilter = MouseFilterEnum.Ignore };
        layout.AddChild(header);
        battleReportScope = AtlasUi.Text("", 11, Muted, true);
        battleReportScope.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        battleReportScope.ClipText = true;
        battleReportScope.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
        header.AddChild(battleReportScope);
        battleReportAuto = AtlasUi.ActionButton("Авто", ToggleBattleFeedAuto, AtlasAction.Selected);
        battleReportAuto.ToggleMode = true; battleReportAuto.SetPressedNoSignal(true);
        UpdateBattleFeedAuto();
        battleReportAuto.AddThemeFontSizeOverride("font_size", 11);
        battleReportAuto.CustomMinimumSize = new(60, 20);
        header.AddChild(battleReportAuto);
        var journal = AtlasUi.ActionButton("Журнал ›", () =>
        {
            detailed = true; deskExpanded = true; ShowPage(Page.Guide); ResetFeed();
        }, AtlasAction.Link);
        journal.Name = "ReportJournal"; journal.AddThemeFontSizeOverride("font_size", 11);
        journal.CustomMinimumSize = new(0, 20); header.AddChild(journal);
        void LayoutHeader()
        {
            float right = Math.Max(0, header.Size.X - 8), journalWidth = journal.GetCombinedMinimumSize().X;
            journal.Position = new(right - journalWidth, 0); journal.Size = new(journalWidth, 20);
            float left = journal.Position.X - 8;
            if (battleReportAuto.Visible)
            {
                float width = battleReportAuto.GetCombinedMinimumSize().X;
                battleReportAuto.Position = new(left - width, 0); battleReportAuto.Size = new(width, 20);
                left = battleReportAuto.Position.X - 8;
            }
            battleReportScope.Position = Vector2.Zero;
            battleReportScope.CustomMaximumSize = new(Math.Max(1, left), 20);
            battleReportScope.Size = new(Math.Max(1, left), 20);
        }
        header.Resized += LayoutHeader;
        battleReportAuto.VisibilityChanged += LayoutHeader;
        LayoutHeader();
        battleReportScroll = new ScrollContainer
        {
            Name = "BattleReportsScroll", HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled,
            SizeFlagsVertical = SizeFlags.ExpandFill, FollowFocus = false
        };
        layout.AddChild(battleReportScroll);
        AtlasUi.StyleDetails(battleReportScroll, "Доклады и сообщения боя");
        battleReportScroll.GetVScrollBar().Changed += RestoreBattleFeedReadingAnchor;
        void UserScroll(InputEvent input)
        {
            if (input is InputEventPanGesture or
                InputEventMouseButton { Pressed: true, ButtonIndex: MouseButton.WheelUp or MouseButton.WheelDown } or
                InputEventKey { Pressed: true, Keycode: Key.Up or Key.Down or Key.Pageup or Key.Pagedown or Key.Home or Key.End })
                PauseBattleFeedAuto();
        }
        battleReportScroll.GuiInput += UserScroll;
        battleReportScroll.ScrollStarted += PauseBattleFeedAuto;
        battleReportScroll.GetVScrollBar().GuiInput += input =>
        {
            UserScroll(input);
            if (input is InputEventMouseButton { Pressed: true }) PauseBattleFeedAuto();
        };
        battleReportList = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        battleReportList.AddThemeConstantOverride("separation", 3);
        battleReportScroll.AddChild(battleReportList);
        battleReportEmpty = AtlasUi.Text("Полученных сообщений и докладов пока нет.", 14, Muted);
        battleReportEmpty.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        battleReportList.AddChild(battleReportEmpty);
        RefreshBattleFeed();
    }

    private void RefreshBattleFeed()
    {
        if (battleReportHost == null) return;
        var entries = Entries;
        bool visible = battleReportHost.IsVisibleInTree();
        bool newEpisode = !ReferenceEquals(battleReportEpisode, episode);
        bool reset = newEpisode || battleReportActor != view?.Actor;
        if (reset)
        {
            battleReportEpisode = episode; battleReportActor = view?.Actor; battleReportEpoch++;
            battleReportReadingAnchor = null; battleReportReadingRows.Clear();
            if (newEpisode) { battleReportAuto.SetPressedNoSignal(true); UpdateBattleFeedAuto(); }
            battleReportCursor = Math.Max(0, entries.Count - PageSize * 2);
            battleMailCursor = Math.Max(0, (view?.Inbox.Count ?? 0) - 8);
            battleNotices.Clear(); battleReportOpen = battleReportHover = null; battleReportUnread = 0;
            foreach (var row in battleReportRows.Values) { row.Root.Hide(); row.Root.QueueFree(); }
            battleReportRows.Clear(); battleReportScroll.ScrollVertical = 0;
            battleReportEmpty.Text = view == null
                ? "Лента пуста. Откройте «Журнал», чтобы посмотреть историю боя."
                : "Полученных сообщений и докладов пока нет.";
        }
        if (!visible)
        {
            bool pending = (view?.Inbox.Count ?? 0) > battleMailCursor;
            // A cheap presence check must not advertise each unchanged telemetry tick as a new report.
            for (int i = Math.Max(battleReportCursor, entries.Count - 8); !pending && i < entries.Count; i++)
                pending = BattleFeedText.Event(entries[i], view == null) != null;
            if (pending) battleReportUnread = Math.Max(1, battleReportUnread);
            battleReportWasVisible = false;
            return;
        }
        bool resumed = !battleReportWasVisible;
        battleReportWasVisible = true;
        if (resumed)
        {
            battleReportCursor = Math.Max(battleReportCursor, entries.Count - PageSize * 2);
            battleMailCursor = Math.Max(battleMailCursor, (view?.Inbox.Count ?? 0) - 8);
        }
        var bar = battleReportScroll.GetVScrollBar();
        bool following = battleReportAuto.ButtonPressed;
        if (following) { bar.Value = 0; battleReportUnread = 0; }
        bool retainedAnchor = !following && battleReportReadingAnchor != null && battleReportRows.ContainsKey(battleReportReadingAnchor);
        string? anchor = retainedAnchor ? battleReportReadingAnchor : battleNotices.FirstOrDefault(n =>
            battleReportRows.TryGetValue(n.Key, out var row) && row.Root.GetGlobalRect().End.Y > battleReportScroll.GlobalPosition.Y)?.Key;
        float anchorOffset = retainedAnchor ? battleReportReadingOffset : anchor != null
            ? battleReportRows[anchor].Root.GlobalPosition.Y - battleReportScroll.GlobalPosition.Y : 0;
        battleReportReadingAnchor = following ? null : anchor;
        battleReportReadingOffset = anchorOffset;
        if (!following && !retainedAnchor)
        {
            battleReportReadingRows.Clear();
            var viewport = battleReportScroll.GetGlobalRect();
            foreach (var notice in battleNotices.Where(n => battleReportRows.TryGetValue(n.Key, out var row) &&
                         row.Root.GetGlobalRect().Intersects(viewport)).Take(64)) battleReportReadingRows.Add(notice.Key);
        }
        bool changed = reset;
        for (int end = Math.Min(entries.Count, battleReportCursor + PageSize * 2); battleReportCursor < end;)
        {
            var notice = BattleFeedText.Event(entries[battleReportCursor++], view == null);
            if (notice != null) changed |= AddBattleNotice(notice, following);
        }
        if (view is { } actor)
        {
            for (int end = Math.Min(actor.Inbox.Count, battleMailCursor + 8); battleMailCursor < end;)
                changed |= AddBattleNotice(BattleFeedText.Mail(actor.Inbox[battleMailCursor++], actor.Actor), following);
            // Opening a late viewpoint starts from its latest received streams, never a world-state query.
            if (reset || resumed)
            {
                foreach (var stream in actor.Streams.OrderByDescending(s => s.ReceivedUs).Take(8))
                {
                    var notice = BattleFeedText.Event(new(stream.ReceivedUs, 0, "live", stream.Slice.Source, "", null,
                        actor.Actor, Live: stream.Slice), false);
                    if (notice != null && !battleNotices.Any(n => n.Group == notice.Group && n.Live?.Sequence >= stream.Slice.Sequence))
                        changed |= AddBattleNotice(notice with { Key = $"known/{stream.Slice.Source}/{stream.Slice.Sequence}", Order = null }, following);
                }
                var samples = actor.Peers.Select(p => (p.State, p.ReceivedUs))
                    .Concat(actor.Self is { } self && actor.SelfReceivedUs is { } selfReceipt ? [(self, selfReceipt)] : []);
                foreach (var (sample, receipt) in samples.Where(p => p.State.LastResult != null)
                             .OrderByDescending(p => p.State.LastResult!.AtUs).Take(8))
                {
                    var result = sample.LastResult!;
                    changed |= AddBattleNotice(new($"reply/{sample.Vehicle}/{Message.Number(result.CommandId)}",
                        BattleNoticeKind.Reply, receipt, sample.Vehicle, "Ответ машины в снимке", result.Reason,
                        sample.SampleUs, Detail: $"Ответ от {At(result.AtUs)} · {(result.Accepted ? "команда принята" : "команда отклонена")}\n" +
                            $"Замер {At(sample.SampleUs)} · {result.Reason}\nПриём команды не подтверждает её исполнение."), following);
                }
            }
        }
        battleReportScope.Text = view == null ? "Исследователь · события мира" : $"Сведения: {view.Actor}";
        if (battleReportCursor < entries.Count) battleReportScope.Text += " · ещё события";
        battleReportScope.TooltipText = battleReportScope.Text + "\nСтарые доклады остаются датированными сведениями; принятие команды не подтверждает действие.";
        battleReportScope.TooltipText += "\nЭто краткая лента последних сведений. Полная история — в журнале.";
        battleReportEmpty.Visible = battleNotices.Count == 0;
        battleReportAuto.Visible = true;
        if (changed)
        {
            battleNotices.Sort((a, b) => a.TimeUs != b.TimeUs ? b.TimeUs.CompareTo(a.TimeUs) :
                (a.Order ?? int.MaxValue) != (b.Order ?? int.MaxValue) ?
                    (b.Order ?? int.MaxValue).CompareTo(a.Order ?? int.MaxValue) : string.CompareOrdinal(b.Key, a.Key));
            foreach (var key in battleReportRows.Keys.Where(key => !battleNotices.Any(n => n.Key == key)).ToArray())
            {
                battleReportRows[key].Root.Hide(); battleReportRows[key].Root.QueueFree(); battleReportRows.Remove(key);
            }
            for (int i = 0; i < battleNotices.Count; i++)
            {
                var notice = battleNotices[i];
                if (!battleReportRows.ContainsKey(notice.Key)) CreateBattleReportRow(notice);
                battleReportList.MoveChild(battleReportRows[notice.Key].Root, i + 1);
            }
            RestoreBattleFeedScroll(following, anchor, anchorOffset);
        }
        if (changed || battleReportSecond != episode.NowUs / 1_000_000)
        {
            battleReportSecond = episode.NowUs / 1_000_000;
            foreach (var notice in battleNotices) UpdateBattleReportRow(notice);
        }
    }

    private bool AddBattleNotice(BattleNotice notice, bool following)
    {
        if (battleNotices.Any(n => n.Key == notice.Key)) return false;
        if (notice.Group != null)
            battleNotices.RemoveAll(n => n.Group == notice.Group && !ProtectedBattleReport(n.Key));
        // Separate slots stop recurring telemetry or observations displacing actual conversation and replies.
        battleNotices.Add(notice);
        foreach (var kind in Enum.GetValues<BattleNoticeKind>())
        {
            var ordinary = battleNotices.Where(n => n.Kind == kind && !ProtectedBattleReport(n.Key))
                .OrderBy(n => n.TimeUs).ToArray();
            foreach (var old in ordinary.Take(Math.Max(0, ordinary.Length - 8))) battleNotices.Remove(old);
        }
        if ((!following || battleReportHost?.IsVisibleInTree() != true) && notice.Kind != BattleNoticeKind.Observation)
            battleReportUnread = Math.Min(99, battleReportUnread + 1);
        return true;
    }

    private bool ProtectedBattleReport(string key)
    {
        if (key == battleReportOpen || key == battleReportHover || key == battleReportReadingAnchor || battleReportReadingRows.Contains(key)) return true;
        var focus = GetViewport().GuiGetFocusOwner();
        return focus != null && battleReportRows.TryGetValue(key, out var row) && row.Root.IsAncestorOf(focus);
    }

    private void CreateBattleReportRow(BattleNotice notice)
    {
        var root = new VBoxContainer { Name = "ReportRow", SizeFlagsHorizontal = SizeFlags.ExpandFill };
        root.AddThemeConstantOverride("separation", 2);
        battleReportList.AddChild(root);
        int epoch = battleReportEpoch;
        root.ItemRectChanged += () =>
        {
            if (epoch == battleReportEpoch && notice.Key == battleReportReadingAnchor) RestoreBattleFeedReadingAnchor();
        };
        var open = AtlasUi.ActionButton("", () => { if (epoch == battleReportEpoch) ToggleBattleReport(notice.Key); }, AtlasAction.Secondary);
        open.FocusEntered += () => { if (epoch == battleReportEpoch) PauseBattleFeedAuto(); };
        open.GuiInput += input => { if (epoch == battleReportEpoch && input is InputEventMouseButton { Pressed: true }) PauseBattleFeedAuto(); };
        open.MouseEntered += () => { if (epoch == battleReportEpoch) battleReportHover = notice.Key; };
        open.MouseExited += () => { if (epoch == battleReportEpoch && battleReportHover == notice.Key) battleReportHover = null; };
        open.Name = "OpenReport";
        open.AccessibilityName = $"{notice.Source} · {notice.Title}: {notice.Gist}";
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
        var gist = Caption("ReportGist", 13, Ink);
        gist.AutowrapMode = TextServer.AutowrapMode.WordSmart; gist.MaxLinesVisible = 2;
        var age = Caption("ReportAge", 11, Muted);
        var read = Caption("ReportRead", 11, Teal, true); read.Text = "Читать ›";
        Button? reply = null;
        if (notice.Kind == BattleNoticeKind.Mail)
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
            float sourceHeight = Mathf.Ceil(source.GetThemeFont("font").GetHeight(source.GetThemeFontSize("font_size")));
            float lineHeight = Mathf.Ceil(gist.GetThemeFont("font").GetHeight(gist.GetThemeFontSize("font_size")));
            int spacing = gist.GetThemeConstant("line_spacing");
            float maximum = 2 * lineHeight + spacing;
            gist.CustomMinimumSize = Vector2.Zero;
            gist.CustomMaximumSize = new(width, maximum);
            gist.Size = new(width, maximum);
            int lines = Math.Clamp(gist.GetLineCount(), 1, 2);
            float gistHeight = lines * lineHeight + (lines - 1) * spacing;
            float footerHeight = Mathf.Ceil(age.GetThemeFont("font").GetHeight(age.GetThemeFontSize("font_size")));
            if (reply != null) footerHeight = Math.Max(footerHeight, reply.GetCombinedMinimumSize().Y);
            open.CustomMinimumSize = new(0, sourceHeight + gistHeight + footerHeight + 6);
            source.Position = new(7, 3); source.Size = new(Math.Max(1, width - 60), sourceHeight);
            read.Position = new(7 + Math.Max(0, width - 56), 3); read.Size = new(56, sourceHeight);
            gist.Position = new(7, 3 + sourceHeight);
            gist.CustomMinimumSize = new(0, gistHeight);
            gist.CustomMaximumSize = new(width, gistHeight);
            gist.Size = new(width, gistHeight);
            age.Position = new(7, 3 + sourceHeight + gistHeight);
            age.Size = new(Math.Max(1, width - (reply == null ? 0 : 82)), footerHeight);
            if (reply != null)
            {
                reply.Position = new(7 + Math.Max(0, width - 80), age.Position.Y);
                reply.Size = new(80, footerHeight);
            }
        }
        open.Resized += LayoutText;
        LayoutText();
        var body = new VBoxContainer { Name = "ReportText", Visible = false };
        root.AddChild(body);
        battleReportRows.Add(notice.Key, (root, source, gist, age, body, LayoutText));
    }

    private void UpdateBattleReportRow(BattleNotice notice)
    {
        var row = battleReportRows[notice.Key];
        string destination = notice.Recipient != null && notice.Recipient != notice.Source ? $" → {notice.Recipient}" : "";
        row.Source.Text = $"{HudClock(notice.TimeUs)} · {notice.Source}{destination}";
        row.Source.TooltipText = row.Source.Text;
        string preview = $"{notice.Title}: {notice.Gist}";
        if (row.Gist.Text != preview) { row.Gist.Text = preview; row.Layout(); }
        row.Gist.TooltipText = "Нажмите, чтобы прочитать доклад полностью";
        bool old = notice.Kind != BattleNoticeKind.Mail && notice.SampleUs is { } sample && Stale(sample);
        row.Age.Text = notice.SampleUs is { } measured ? notice.Kind == BattleNoticeKind.Mail
            ? $"Сведения от {HudClock(measured)} · {HudAge(measured)} назад"
            : $"{(old ? "Последние сведения" : "Замер")} · {HudAge(measured)} назад"
            : $"Событие · {HudAge(notice.TimeUs)} назад";
        row.Age.AddThemeColorOverride("font_color", old ? Red : Muted);
    }

    private void ToggleBattleReport(string key)
    {
        var notice = battleNotices.FirstOrDefault(n => n.Key == key);
        if (notice == null) return;
        PauseBattleFeedAuto();
        bool open = battleReportOpen != key;
        foreach (var row in battleReportRows.Values) row.Body.Hide();
        battleReportOpen = open ? key : null;
        if (!open) return;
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
        if (notice.MailId is { } id && view is { } actor && id <= actor.Inbox.Count)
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
    }

    private void UpdateBattleFeedAuto()
    {
        bool active = battleReportAuto.ButtonPressed;
        battleReportAuto.Text = active ? "Авто ✓" : "Авто";
        battleReportAuto.AccessibilityName = active ? "Автопрокрутка включена" : "Автопрокрутка приостановлена";
        battleReportAuto.TooltipText = active ? "Новые сообщения всегда сверху. Чтение истории приостанавливает автопрокрутку." :
            "Автопрокрутка приостановлена. Нажмите, чтобы вернуться к последним сообщениям и включить её.";
        AtlasUi.Paint(battleReportAuto, active ? AtlasAction.Selected : AtlasAction.Secondary);
    }

    private void PauseBattleFeedAuto()
    {
        battleReportReadingAnchor = null; battleReportReadingRows.Clear();
        battleReportScrollVersion++;
        if (!battleReportAuto.ButtonPressed) return;
        battleReportAuto.SetPressedNoSignal(false); UpdateBattleFeedAuto();
    }

    private void ToggleBattleFeedAuto()
    {
        UpdateBattleFeedAuto();
        if (!battleReportAuto.ButtonPressed) return;
        foreach (var row in battleReportRows.Values) row.Body.Hide();
        battleReportOpen = battleReportHover = battleReportReadingAnchor = null;
        battleReportReadingRows.Clear();
        if (GetViewport().GuiGetFocusOwner() is { } focus && battleReportScroll.IsAncestorOf(focus))
            GetViewport().GuiReleaseFocus();
        battleReportUnread = 0;
        RestoreBattleFeedScroll(true, null, 0);
    }

    private void ReplyBattleReport(BattleNotice notice, int epoch)
    {
        if (epoch != battleReportEpoch || !ReferenceEquals(battleReportEpisode, episode) ||
            view is not { } current || current.Actor != battleReportActor) return;
        string? address = current.Addresses.FirstOrDefault(a => a.CanSend && !a.Group && a.Address == notice.Source)?.Address;
        ShowCommunication(mail: true, initialMailAddress: address);
    }

    private void RestoreBattleFeedReadingAnchor()
    {
        if (battleReportAuto.ButtonPressed || battleReportHost?.IsVisibleInTree() != true ||
            battleReportReadingAnchor == null || !battleReportRows.TryGetValue(battleReportReadingAnchor, out var row)) return;
        float delta = row.Root.GlobalPosition.Y - battleReportScroll.GlobalPosition.Y - battleReportReadingOffset;
        if (Math.Abs(delta) > .5f) battleReportScroll.GetVScrollBar().Value += delta;
    }

    private async void RestoreBattleFeedScroll(bool latest, string? anchor, float offset)
    {
        int epoch = battleReportEpoch, version = ++battleReportScrollVersion;
        await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
        if (epoch != battleReportEpoch || version != battleReportScrollVersion || !GodotObject.IsInstanceValid(battleReportScroll)) return;
        var bar = battleReportScroll.GetVScrollBar();
        if (latest) { bar.Value = 0; if (battleReportHost?.IsVisibleInTree() == true) battleReportUnread = 0; }
        else if (anchor != null && battleReportRows.TryGetValue(anchor, out var row))
            bar.Value += row.Root.GlobalPosition.Y - battleReportScroll.GlobalPosition.Y - offset;
    }
}
