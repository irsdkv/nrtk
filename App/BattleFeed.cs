using Godot;

namespace Nrtk;

public partial class Battle
{
    private Control? battleReportHost;
    private Label battleReportScope = null!, battleReportEmpty = null!;
    private Button battleReportNew = null!;
    private ScrollContainer battleReportScroll = null!;
    private VBoxContainer battleReportList = null!;
    private readonly List<BattleNotice> battleNotices = [];
    private readonly Dictionary<string, (VBoxContainer Root, Label Source, Label Gist, Label Age, VBoxContainer Body)> battleReportRows = [];
    private Episode? battleReportEpisode;
    private string? battleReportActor, battleReportOpen, battleReportHover;
    private int battleReportCursor, battleMailCursor, battleReportEpoch, battleReportUnread;
    private long battleReportSecond = -1;
    private bool battleReportWasVisible;
    private int BattleFeedUnread => battleReportUnread;

    // Called only when the compact card releases the host. The shell owns its rectangle and visibility.
    private void SetupBattleFeed(Control host)
    {
        battleReportHost = host;
        var layout = new VBoxContainer { Name = "BattleReports", SizeFlagsHorizontal = SizeFlags.ExpandFill };
        host.AddChild(layout); layout.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        layout.AddThemeConstantOverride("separation", 3);
        var header = new HBoxContainer(); layout.AddChild(header);
        battleReportScope = AtlasUi.Text("", 12, Muted, true);
        battleReportScope.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        battleReportScope.ClipText = true;
        battleReportScope.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
        header.AddChild(battleReportScope);
        battleReportNew = AtlasUi.ActionButton("Новые ↓", FollowBattleFeed, AtlasAction.Link);
        battleReportNew.AddThemeFontSizeOverride("font_size", 12);
        header.AddChild(battleReportNew);
        var journal = AtlasUi.ActionButton("Журнал ›", () =>
        {
            detailed = true; deskExpanded = true; ShowPage(Page.Guide); ResetFeed();
        }, AtlasAction.Link);
        journal.AddThemeFontSizeOverride("font_size", 12); header.AddChild(journal);
        battleReportScroll = new ScrollContainer
        {
            Name = "BattleReportsScroll", HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled,
            SizeFlagsVertical = SizeFlags.ExpandFill, FollowFocus = false
        };
        layout.AddChild(battleReportScroll);
        AtlasUi.StyleDetails(battleReportScroll, "Доклады и сообщения боя");
        battleReportList = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        battleReportList.AddThemeConstantOverride("separation", 4);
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
        bool reset = !ReferenceEquals(battleReportEpisode, episode) || battleReportActor != view?.Actor;
        if (reset)
        {
            battleReportEpisode = episode; battleReportActor = view?.Actor; battleReportEpoch++;
            battleReportCursor = Math.Max(0, entries.Count - PageSize * 2);
            battleMailCursor = Math.Max(0, (view?.Inbox.Count ?? 0) - 8);
            battleNotices.Clear(); battleReportOpen = battleReportHover = null; battleReportUnread = 0;
            foreach (var row in battleReportRows.Values) { row.Root.Hide(); row.Root.QueueFree(); }
            battleReportRows.Clear(); battleReportScroll.ScrollVertical = 0;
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
        var focus = GetViewport().GuiGetFocusOwner();
        bool following = battleReportOpen == null && battleReportHover == null && (focus == null || !battleReportScroll.IsAncestorOf(focus)) &&
            (reset || bar.Value >= bar.MaxValue - bar.Page - 8);
        string? anchor = battleNotices.FirstOrDefault(n => battleReportRows.TryGetValue(n.Key, out var row) &&
            row.Root.GetGlobalRect().End.Y > battleReportScroll.GlobalPosition.Y)?.Key;
        float anchorOffset = anchor != null ? battleReportRows[anchor].Root.GlobalPosition.Y - battleReportScroll.GlobalPosition.Y : 0;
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
        battleReportNew.Visible = battleReportUnread > 0;
        if (changed)
        {
            battleNotices.Sort((a, b) => a.TimeUs != b.TimeUs ? a.TimeUs.CompareTo(b.TimeUs) :
                (a.Order ?? int.MaxValue) != (b.Order ?? int.MaxValue) ?
                    (a.Order ?? int.MaxValue).CompareTo(b.Order ?? int.MaxValue) : string.CompareOrdinal(a.Key, b.Key));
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
        if (key == battleReportOpen || key == battleReportHover) return true;
        var focus = GetViewport().GuiGetFocusOwner();
        return focus != null && battleReportRows.TryGetValue(key, out var row) && row.Root.IsAncestorOf(focus);
    }

    private void CreateBattleReportRow(BattleNotice notice)
    {
        var root = new VBoxContainer { Name = "ReportRow", SizeFlagsHorizontal = SizeFlags.ExpandFill };
        root.AddThemeConstantOverride("separation", 2);
        battleReportList.AddChild(root);
        int epoch = battleReportEpoch;
        var open = AtlasUi.ActionButton("", () => { if (epoch == battleReportEpoch) ToggleBattleReport(notice.Key); }, AtlasAction.Secondary);
        open.MouseEntered += () => { if (epoch == battleReportEpoch) battleReportHover = notice.Key; };
        open.MouseExited += () => { if (epoch == battleReportEpoch && battleReportHover == notice.Key) battleReportHover = null; };
        open.Name = "OpenReport"; open.CustomMinimumSize = new(0, 76);
        open.AccessibilityName = $"{notice.Source} · {notice.Title}: {notice.Gist}";
        root.AddChild(open);
        var margin = new MarginContainer { MouseFilter = MouseFilterEnum.Ignore };
        open.AddChild(margin); margin.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        foreach (var edge in new[] { "left", "right" }) margin.AddThemeConstantOverride("margin_" + edge, 7);
        var text = new VBoxContainer { MouseFilter = MouseFilterEnum.Ignore };
        text.AddThemeConstantOverride("separation", 0); margin.AddChild(text);
        Label Caption(int size, Color color, bool strong = false)
        {
            var label = AtlasUi.Text("", size, color, strong);
            label.MouseFilter = MouseFilterEnum.Ignore; label.ClipText = true;
            label.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
            text.AddChild(label); return label;
        }
        var source = Caption(12, Teal, true);
        var gist = Caption(15, Ink); gist.AutowrapMode = TextServer.AutowrapMode.WordSmart; gist.MaxLinesVisible = 2;
        var age = Caption(11, Muted);
        var body = new VBoxContainer { Name = "ReportText", Visible = false };
        root.AddChild(body);
        battleReportRows.Add(notice.Key, (root, source, gist, age, body));
    }

    private void UpdateBattleReportRow(BattleNotice notice)
    {
        var row = battleReportRows[notice.Key];
        string destination = view == null && notice.Recipient != null ? $" → {notice.Recipient}" : "";
        row.Source.Text = $"{HudClock(notice.TimeUs)} · {notice.Source}{destination}";
        row.Source.TooltipText = row.Source.Text;
        row.Gist.Text = $"{notice.Title}: {notice.Gist}";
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
        text.AddThemeFontSizeOverride("normal_font_size", 14); text.AddThemeColorOverride("default_color", Ink);
        StyleTextSelection(text); body.AddChild(text);
        text.AddText($"{notice.Source} · получено/зафиксировано {At(notice.TimeUs)}\n");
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
            string? owner = battleReportActor;
            var reply = AtlasUi.ActionButton("Ответить…", () =>
            {
                if (epoch != battleReportEpoch || !ReferenceEquals(battleReportEpisode, episode) ||
                    view is not { } current || current.Actor != owner || owner == null) return;
                string? address = current.Addresses.FirstOrDefault(a => a.CanSend && !a.Group && a.Address == notice.Source)?.Address;
                ShowCommunication(mail: true, initialMailAddress: address);
            }, AtlasAction.Link);
            reply.Disabled = owner == null; actions.AddChild(reply);
            reply.TooltipText = owner == null ? "Для письма выберите участника в «Чьи сведения»." :
                "Открыть почту этого участника. Ничего не отправляется; существующий черновик сохраняется.";
        }
        if (notice.Order is { } eventOrder)
            actions.AddChild(AtlasUi.ActionButton("Журнал  ›", () =>
            {
                if (epoch == battleReportEpoch && eventOrder <= Entries.Count) OpenDeskEvent(Entries[eventOrder - 1]);
            }, AtlasAction.Link));
        body.Show();
    }

    private void FollowBattleFeed()
    {
        battleReportUnread = 0; battleReportNew.Hide();
        RestoreBattleFeedScroll(true, null, 0);
    }

    private void RestoreBattleFeedScroll(bool bottom, string? anchor, float offset)
    {
        int epoch = battleReportEpoch;
        Callable.From(() =>
        {
            if (epoch != battleReportEpoch || !GodotObject.IsInstanceValid(battleReportScroll)) return;
            var bar = battleReportScroll.GetVScrollBar();
            if (bottom) { bar.Value = bar.MaxValue; if (battleReportHost?.IsVisibleInTree() == true) battleReportUnread = 0; }
            else if (anchor != null && battleReportRows.TryGetValue(anchor, out var row))
                bar.Value += row.Root.GlobalPosition.Y - battleReportScroll.GlobalPosition.Y - offset;
        }).CallDeferred();
    }
}
