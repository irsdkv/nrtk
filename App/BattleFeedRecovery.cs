namespace Nrtk;

public partial class Battle
{
    // Only already-authorized researcher display records survive a POV change.
    // Never an ActorView, private actor timeline, UI node, or persisted history.
    private readonly List<BattleNotice> battleResearchCandidates = [];
    private Episode? battleResearchSource;
    private int battleResearchLiveCursor, battleResearchLookback, battleResearchBoundary;
    private bool battleResearchRecovering;

    private void RefreshPendingBattleResearchFeed()
    {
        if (HasSession && ResearchBattleFeed && sheet == null && battleReportHost?.IsVisibleInTree() == true &&
            (battleResearchRecovering || battleResearchLiveCursor < episode.Events.Count)) RefreshBattleFeed();
    }

    private bool CheckBattleResearchSource()
    {
        if (ReferenceEquals(battleResearchSource, episode) && episode.PlayerSide == null) return false;
        bool lostPermission = battleResearchSource != null && episode.PlayerSide != null;
        battleResearchCandidates.Clear();
        battleResearchLiveCursor = battleResearchLookback = battleResearchBoundary = 0;
        battleResearchRecovering = false;
        battleResearchSource = episode.PlayerSide == null ? episode : null;
        return lostPermission;
    }

    private bool ReadBattleResearchFeed(IReadOnlyList<Entry> entries, bool resumed, bool following)
    {
        if (!episode.Scenario.CommandModel)
        {
            battleReportCursor = battleResearchLiveCursor = entries.Count;
            return false;
        }
        // This method is called only for a visible, explicitly selected researcher.
        if (!battleResearchRecovering && resumed && entries.Count > battleResearchLiveCursor)
        {
            battleResearchBoundary = battleResearchLiveCursor;
            battleResearchLookback = entries.Count;
            battleResearchLiveCursor = entries.Count;
            battleResearchRecovering = true;
        }
        bool changed = false;
        int budget = PageSize * 2;
        bool Read(Entry entry)
        {
            var notice = CommandNotice(entry);
            return notice != null && AddBattleNotice(notice with
            {
                Lane = BattleFeedTeams.For(episode.Scenario, entry),
                SourceCaption = BattleFeedTeams.SourceCaption(episode.Scenario, entry)
            }, following);
        }
        // New arrivals take priority over historical recovery, sharing the same fixed budget.
        while (budget > 0 && battleResearchLiveCursor < entries.Count)
        {
            changed |= Read(entries[battleResearchLiveCursor++]); budget--;
        }
        bool Covered() => new[] { BattleFeedLane.Red, BattleFeedLane.Blue }.All(lane =>
            battleNotices.Count(n => n.Lane == lane && n.Order is { } order && order > battleResearchBoundary) >= 4);
        while (budget > 0 && battleResearchRecovering && battleResearchLookback > battleResearchBoundary && !Covered())
        {
            changed |= Read(entries[--battleResearchLookback]); budget--;
        }
        if (battleResearchRecovering && (Covered() || battleResearchLookback <= battleResearchBoundary))
            battleResearchRecovering = false;
        battleReportCursor = battleResearchLiveCursor;

        if (!changed) return false;
        battleResearchCandidates.Clear();
        var grouped = new HashSet<string>();
        foreach (var notice in battleNotices.OrderByDescending(n => n.TimeUs).ThenByDescending(n => n.Order ?? int.MaxValue))
        {
            if (notice.Group != null && !grouped.Add(notice.Group)) continue;
            int limit = notice.Lane == BattleFeedLane.Common ? 2 : 4;
            if (battleResearchCandidates.Count(n => n.Lane == notice.Lane && n.Kind == notice.Kind) < limit)
                battleResearchCandidates.Add(notice with { Live = null });
        }
        return changed;
    }
}
