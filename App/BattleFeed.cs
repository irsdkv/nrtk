using Godot;

namespace Nrtk;

public partial class Battle
{
    private Control? battleReportHost;
    private Label battleReportScope = null!;
    private Button battleReportAuto = null!, battleReportCommon = null!;
    private HBoxContainer battleReportTeams = null!;
    private ReportColumn battleReportActorColumn = null!, battleReportRed = null!, battleReportBlue = null!;
    private ScrollContainer battleReportReader = null!;
    private VBoxContainer battleReportReaderContent = null!;
    private Label battleReportReaderSource = null!;
    private readonly List<BattleNotice> battleNotices = [];
    private readonly Dictionary<string, ReportRow> battleReportRows = [];
    private Episode? battleReportEpisode;
    private string? battleReportActor, battleReportOpen, battleReportHover, battleReportCommonKey;
    private int battleReportCursor, battleMailCursor, battleReportEpoch, battleReportUnread;
    private long battleReportSecond = -1;
    private bool battleReportWasVisible;
    private bool ResearchBattleFeed => view == null && episode.PlayerSide == null;
    private int BattleFeedUnread => battleReportUnread;
    private bool BattleFeedKeyboardActive => battleReportHost?.IsVisibleInTree() == true &&
        GetViewport().GuiGetFocusOwner() is { } focus && battleReportHost.IsAncestorOf(focus);
    private IEnumerable<ReportColumn> BattleReportColumns => ResearchBattleFeed
        ? [battleReportRed, battleReportBlue] : [battleReportActorColumn];

    private void ReleaseBattleFeedFocusOutside(InputEvent input)
    {
        if (BattleFeedKeyboardActive && input is InputEventMouseButton { Pressed: true } pointer &&
            !battleReportHost!.GetGlobalRect().HasPoint(pointer.Position)) GetViewport().GuiReleaseFocus();
    }

    // The shell alone owns the host rectangle. These controls fill its available space.
    private void SetupBattleFeed(Control host)
    {
        battleReportHost = host;
        var layout = new VBoxContainer { Name = "BattleReports", SizeFlagsHorizontal = SizeFlags.ExpandFill };
        host.AddChild(layout); layout.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        layout.AddThemeConstantOverride("separation", 3);
        var header = new Control { Name = "ReportHeader", CustomMinimumSize = new(0, 20), MouseFilter = MouseFilterEnum.Ignore };
        layout.AddChild(header);
        battleReportScope = AtlasUi.Text("", 11, Muted, true);
        battleReportScope.ClipText = true;
        battleReportScope.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
        header.AddChild(battleReportScope);
        battleReportAuto = AtlasUi.ActionButton("Авто", ToggleBattleFeedAuto, AtlasAction.Selected);
        battleReportAuto.ToggleMode = true; battleReportAuto.SetPressedNoSignal(true);
        UpdateBattleFeedAuto();
        battleReportAuto.AddThemeFontSizeOverride("font_size", 11);
        battleReportAuto.CustomMinimumSize = new(60, 20); header.AddChild(battleReportAuto);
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
            float left = journal.Position.X - 8, width = battleReportAuto.GetCombinedMinimumSize().X;
            battleReportAuto.Position = new(left - width, 0); battleReportAuto.Size = new(width, 20);
            battleReportScope.Position = Vector2.Zero;
            battleReportScope.CustomMaximumSize = new(Math.Max(1, battleReportAuto.Position.X - 8), 20);
            battleReportScope.Size = battleReportScope.CustomMaximumSize;
        }
        header.Resized += LayoutHeader; LayoutHeader();
        battleReportCommon = AtlasUi.ActionButton("", () =>
        {
            if (battleReportCommonKey is { } key) ToggleBattleReport(key);
        }, AtlasAction.Secondary);
        battleReportCommon.Name = "CommonReport"; battleReportCommon.CustomMinimumSize = new(0, 20);
        battleReportCommon.AddThemeFontSizeOverride("font_size", 11);
        battleReportCommon.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
        battleReportCommon.Alignment = HorizontalAlignment.Left; battleReportCommon.ClipText = true;
        layout.AddChild(battleReportCommon);
        battleReportActorColumn = CreateBattleReportColumn(layout, "ActorReports", null, Muted);
        battleReportTeams = new HBoxContainer { Name = "TeamReports", SizeFlagsVertical = SizeFlags.ExpandFill };
        battleReportTeams.AddThemeConstantOverride("separation", 6); layout.AddChild(battleReportTeams);
        battleReportRed = CreateBattleReportColumn(battleReportTeams, "RedReports", "Красные", new("b43e36"));
        battleReportBlue = CreateBattleReportColumn(battleReportTeams, "BlueReports", "Синие", new("235b99"));
        SetupBattleReportReader(layout);
        host.Resized += RefreshBattleReportPresentation;
        RefreshBattleFeed();
    }

    private void RefreshBattleFeed()
    {
        if (battleReportHost == null) return;
        bool lostResearchPermission = CheckBattleResearchSource();
        var entries = Entries;
        bool visible = battleReportHost.IsVisibleInTree();
        bool newEpisode = !ReferenceEquals(battleReportEpisode, episode);
        bool reset = newEpisode || battleReportActor != view?.Actor || lostResearchPermission;
        if (reset)
        {
            CloseBattleReportReader();
            battleReportEpisode = episode; battleReportActor = view?.Actor; battleReportEpoch++;
            foreach (var column in new[] { battleReportActorColumn, battleReportRed, battleReportBlue }) ClearBattleReportReading(column);
            if (newEpisode) { battleReportAuto.SetPressedNoSignal(true); UpdateBattleFeedAuto(); }
            battleReportCursor = Math.Max(0, entries.Count - PageSize * 2);
            battleMailCursor = Math.Max(0, (view?.Inbox.Count ?? 0) - 8);
            battleNotices.Clear();
            if (ResearchBattleFeed) battleNotices.AddRange(battleResearchCandidates);
            battleReportOpen = battleReportHover = battleReportCommonKey = null; battleReportUnread = 0;
            foreach (var row in battleReportRows.Values) { row.Root.Hide(); row.Root.QueueFree(); }
            battleReportRows.Clear();
            foreach (var column in new[] { battleReportActorColumn, battleReportRed, battleReportBlue }) column.Scroll.ScrollVertical = 0;
            battleReportActorColumn.Empty.Text = view == null
                ? "Лента пуста. Откройте «Журнал», чтобы посмотреть историю боя."
                : "Полученных сообщений и докладов пока нет.";
        }
        if (!visible)
        {
            bool pending = (view?.Inbox.Count ?? 0) > battleMailCursor;
            for (int i = Math.Max(battleReportCursor, entries.Count - 8); !pending && i < entries.Count; i++)
                pending = ResearchBattleFeed ? CommandNotice(entries[i]) != null :
                    BattleFeedText.Event(entries[i], view == null) != null;
            if (pending) battleReportUnread = Math.Max(1, battleReportUnread);
            battleReportWasVisible = false; return;
        }
        bool resumed = !battleReportWasVisible; battleReportWasVisible = true;
        if (resumed)
        {
            if (!ResearchBattleFeed) battleReportCursor = Math.Max(battleReportCursor, entries.Count - PageSize * 2);
            battleMailCursor = Math.Max(battleMailCursor, (view?.Inbox.Count ?? 0) - 8);
        }
        bool following = battleReportAuto.ButtonPressed;
        foreach (var column in BattleReportColumns)
        {
            if (following) column.Scroll.GetVScrollBar().Value = 0;
            else CaptureBattleReportReading(column);
        }
        if (following) battleReportUnread = 0;
        bool changed = reset;
        if (ResearchBattleFeed) changed |= ReadBattleResearchFeed(entries, reset || resumed, following);
        else for (int end = Math.Min(entries.Count, battleReportCursor + PageSize * 2); battleReportCursor < end;)
        {
            var notice = BattleFeedText.Event(entries[battleReportCursor++], view == null);
            if (notice != null) changed |= AddBattleNotice(notice, following);
        }
        if (view is { } actor)
        {
            for (int end = Math.Min(actor.Inbox.Count, battleMailCursor + 8); battleMailCursor < end;)
                changed |= AddBattleNotice(BattleFeedText.Mail(actor.Inbox[battleMailCursor++], actor.Actor), following);
            // Late actor views seed only already-received streams and snapshots, never world state.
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
        if (changed) battleNotices.Sort((a, b) => a.TimeUs != b.TimeUs ? b.TimeUs.CompareTo(a.TimeUs) :
            (a.Order ?? int.MaxValue) != (b.Order ?? int.MaxValue) ?
                (b.Order ?? int.MaxValue).CompareTo(a.Order ?? int.MaxValue) : string.CompareOrdinal(b.Key, a.Key));
        RefreshBattleReportPresentation();
        // A full-width reader protects the selected report and leaves hidden columns alone.
        if (ResearchBattleFeed && battleReportReader.Visible) return;
        if (changed) RenderBattleReportRows();
        if (changed || battleReportSecond != episode.NowUs / 1_000_000)
        {
            battleReportSecond = episode.NowUs / 1_000_000;
            foreach (var notice in battleNotices)
                if (battleReportRows.ContainsKey(notice.Key)) UpdateBattleReportRow(notice);
        }
    }

    private void RenderBattleReportRows()
    {
        foreach (var key in battleReportRows.Keys.Where(key => !battleNotices.Any(n => n.Key == key)).ToArray())
        {
            battleReportRows[key].Root.Hide(); battleReportRows[key].Root.QueueFree(); battleReportRows.Remove(key);
        }
        foreach (var column in BattleReportColumns)
        {
            var notices = battleNotices.Where(n => !ResearchBattleFeed || n.Lane == column.Lane).ToArray();
            column.Empty.Visible = notices.Length == 0;
            for (int i = 0; i < notices.Length; i++)
            {
                var notice = notices[i];
                if (!battleReportRows.ContainsKey(notice.Key)) CreateBattleReportRow(notice, column);
                column.List.MoveChild(battleReportRows[notice.Key].Root, i + 1);
            }
            RestoreBattleFeedScroll(column, battleReportAuto.ButtonPressed);
        }
    }

    private bool AddBattleNotice(BattleNotice notice, bool following)
    {
        if (battleNotices.Any(n => n.Key == notice.Key)) return false;
        // Recovery reads newest first: an older sample must not replace a newer known group.
        if (ResearchBattleFeed && notice.Group != null && battleNotices.Any(n => n.Group == notice.Group &&
            (n.TimeUs > notice.TimeUs || n.TimeUs == notice.TimeUs && (n.Order ?? -1) > (notice.Order ?? -1)))) return false;
        if (notice.Group != null) battleNotices.RemoveAll(n => n.Group == notice.Group && !ProtectedBattleReport(n.Key));
        battleNotices.Add(notice);
        foreach (var kind in Enum.GetValues<BattleNoticeKind>())
            foreach (var lane in ResearchBattleFeed ? Enum.GetValues<BattleFeedLane>() : [BattleFeedLane.Common])
            {
                int limit = ResearchBattleFeed ? lane == BattleFeedLane.Common ? 2 : 4 : 8;
                var ordinary = battleNotices.Where(n => n.Kind == kind && (!ResearchBattleFeed || n.Lane == lane) &&
                    !ProtectedBattleReport(n.Key)).OrderBy(n => n.TimeUs).ThenBy(n => n.Order ?? int.MaxValue).ToArray();
                foreach (var old in ordinary.Take(Math.Max(0, ordinary.Length - limit))) battleNotices.Remove(old);
            }
        if ((!following || battleReportHost?.IsVisibleInTree() != true) && notice.Kind != BattleNoticeKind.Observation)
            battleReportUnread = Math.Min(99, battleReportUnread + 1);
        return true;
    }

    private bool ProtectedBattleReport(string key)
    {
        if (key == battleReportOpen || key == battleReportHover || !battleReportAuto.ButtonPressed && key == battleReportCommonKey ||
            BattleReportColumns.Any(c => c.Anchor == key || c.ReadingRows.Contains(key))) return true;
        var focus = GetViewport().GuiGetFocusOwner();
        return focus != null && battleReportRows.TryGetValue(key, out var row) && row.Root.IsAncestorOf(focus);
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

    private void ClearBattleReportReading(ReportColumn column)
    {
        column.Anchor = null; column.ReadingRows.Clear(); column.ScrollVersion++;
    }

    private void PauseBattleFeedAuto(ReportColumn? moved = null)
    {
        if (moved != null) ClearBattleReportReading(moved);
        if (!battleReportAuto.ButtonPressed) return;
        battleReportAuto.SetPressedNoSignal(false); UpdateBattleFeedAuto();
        foreach (var column in BattleReportColumns)
        {
            ClearBattleReportReading(column);
            if (column != moved) CaptureBattleReportReading(column);
        }
    }

    private void ToggleBattleFeedAuto()
    {
        UpdateBattleFeedAuto();
        if (!battleReportAuto.ButtonPressed)
        {
            foreach (var column in BattleReportColumns) CaptureBattleReportReading(column);
            return;
        }
        CloseBattleReportReader();
        foreach (var row in battleReportRows.Values) row.Body.Hide();
        battleReportOpen = battleReportHover = battleReportCommonKey = null;
        foreach (var column in BattleReportColumns) ClearBattleReportReading(column);
        if (GetViewport().GuiGetFocusOwner() is { } focus && battleReportHost!.IsAncestorOf(focus) && focus != battleReportAuto)
            GetViewport().GuiReleaseFocus();
        battleReportUnread = 0; RefreshBattleFeed(); RenderBattleReportRows();
        foreach (var notice in battleNotices) if (battleReportRows.ContainsKey(notice.Key)) UpdateBattleReportRow(notice);
        foreach (var column in BattleReportColumns) RestoreBattleFeedScroll(column, true);
    }

    private void ReplyBattleReport(BattleNotice notice, int epoch)
    {
        if (epoch != battleReportEpoch || !ReferenceEquals(battleReportEpisode, episode) ||
            view is not { } current || current.Actor != battleReportActor) return;
        string? address = current.Addresses.FirstOrDefault(a => a.CanSend && !a.Group && a.Address == notice.Source)?.Address;
        ShowCommunication(mail: true, initialMailAddress: address);
    }

    private void CaptureBattleReportReading(ReportColumn column)
    {
        if (!column.Root.IsVisibleInTree() || column.Anchor != null) return;
        var viewport = column.Scroll.GetGlobalRect();
        var visible = battleNotices.Where(n => battleReportRows.TryGetValue(n.Key, out var row) && row.Column == column &&
            row.Root.GetGlobalRect().Intersects(viewport)).Take(64).ToArray();
        column.Anchor = visible.FirstOrDefault()?.Key;
        column.Offset = column.Anchor is { } key ? battleReportRows[key].Root.GlobalPosition.Y - viewport.Position.Y : 0;
        column.ReadingRows.Clear(); foreach (var notice in visible) column.ReadingRows.Add(notice.Key);
    }

    private void RestoreBattleFeedReadingAnchor(ReportColumn column)
    {
        if (battleReportAuto.ButtonPressed || !column.Root.IsVisibleInTree() || column.Anchor == null ||
            !battleReportRows.TryGetValue(column.Anchor, out var row)) return;
        float delta = row.Root.GlobalPosition.Y - column.Scroll.GlobalPosition.Y - column.Offset;
        if (Math.Abs(delta) > .5f) column.Scroll.GetVScrollBar().Value += delta;
    }

    private async void RestoreBattleFeedScroll(ReportColumn column, bool latest)
    {
        int epoch = battleReportEpoch, version = ++column.ScrollVersion;
        await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
        if (epoch != battleReportEpoch || version != column.ScrollVersion || !GodotObject.IsInstanceValid(column.Scroll)) return;
        if (latest) column.Scroll.GetVScrollBar().Value = 0;
        else RestoreBattleFeedReadingAnchor(column);
    }
}
