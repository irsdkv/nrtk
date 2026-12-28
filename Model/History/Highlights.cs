using System.Text.Json.Serialization;

namespace Nrtk;

// The index contains counts and small bookmarks, never actor inputs or replies.
// Order is the one-based position in the research journal, including time ties.
public sealed record Highlight(int Order, long TimeUs, string Kind, string Source, string Detail,
    long? CommandId, long? Cycle);

public sealed partial class Episode
{
    public Highlight? LastFeedExpiry(string sender) =>
        PlayerSide == null ? journal.Index.LastFeedExpiry(sender) : null;
}

internal sealed class JournalIndex
{
    public const int RecentLimit = 8;

    // Only interrupted attempts need history. The current start, even when
    // loading an older archive, belongs to the model clock.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public CaptureNotice[]? InterruptedCaptures { get; set; }

    public void RecordReset(long since, long nowUs) =>
        InterruptedCaptures = [.. (InterruptedCaptures ?? []).TakeLast(RecentLimit - 2),
            new(since, CaptureStage.Started), new(nowUs, CaptureStage.Reset)];

    public Dictionary<string, List<GoalEvidence>> Changes { get; init; } = [];
    public Dictionary<string, int> Counts { get; init; } = [];
    public Dictionary<string, int> Actions { get; init; } = [];
    public Dictionary<string, int> Missed { get; init; } = [];
    public Dictionary<string, Dictionary<string, Sample>> Samples { get; init; } = [];

    public sealed record Sample(Highlight First, Highlight Last);

    public void Observe(Entry e)
    {
        Counts[e.Kind] = Counts.GetValueOrDefault(e.Kind) + 1;
        // Keep the last few delivered changes per reader. Opening a report
        // must not scan three days of compressed event pages.
        if (e.Change != null && e.Audience is { } actor)
        {
            if (!Changes.TryGetValue(actor, out var recent)) Changes[actor] = recent = [];
            if (recent.Count == RecentLimit) recent.RemoveAt(0);
            recent.Add(e.Change);
        }
        if (e.Kind == "decision")
        {
            if (e.Decision?.Reply is { } reply)
            {
                if (reply.Actions.Length == 0) return;
                Actions[e.Source] = Actions.GetValueOrDefault(e.Source) + reply.Actions.Length;
            }
            else Missed[e.Source] = Missed.GetValueOrDefault(e.Source) + 1;
        }
        else if (e.Kind is not ("intervention" or "compute-wait" or "program-error" or "assignment" or "task" or
            "person-lost" or "accepted" or "refused" or "action-refused" or "control-refused" or
            "handover-refused" or "unconfirmed" or "interrupted" or "sample.missed" or "depleted" or
            "contact" or "hazard" or "effect.hit" or "effect.miss" or "effect.recovered" or "launch" or
            "mechanics" or "work.done" or "work.interrupted" or "drop.release" or "carrier.spent" or
            "effect.interrupted" or "zone.start" or "zone.end" or "position" or "flag" or "end" or
            "service-impact" or "service-report" or "stock" or "stock-request" or "stock-received" or
            "work-wait" or "work-start" or "work-handover" or "work-end" or "work-cancel" or
            "supply-trip" or "terminal.failed")) return;

        string group = e.Kind == "decision" && e.Decision?.Reply == null ? "missed" : e.Kind;
        Remember(e, group, e.Source);
    }

    // A single area hit can disable several platforms and drives before reaching the last part.
    internal void RecordPlatformLoss(Entry hit, string vehicle) => Remember(hit, "effect.hit/platform", vehicle);
    internal void RecordDriveLoss(Entry hit, string vehicle) => Remember(hit, "effect.hit/drive", vehicle);

    // A relay is the event source, but the feed belongs to the original sender.
    private const string FeedExpiry = "expired/feed";
    internal void RecordFeedExpiry(Entry expiry, string sender) => Remember(expiry, FeedExpiry, sender);
    internal Highlight? LastFeedExpiry(string sender) =>
        Samples.GetValueOrDefault(FeedExpiry)?.GetValueOrDefault(sender)?.Last;

    private void Remember(Entry e, string group, string key)
    {
        if (!Samples.TryGetValue(group, out var sources)) Samples[group] = sources = [];
        var mark = new Highlight(e.Order, e.TimeUs, e.Kind, e.Source, e.Detail, e.CommandId, e.Decision?.Cycle);
        sources[key] = new(sources.GetValueOrDefault(key)?.First ?? mark, mark);
    }

    public Highlight[] Highlights() => Samples.Values.SelectMany(s => s.Values)
        .SelectMany(s => new[] { s.First, s.Last }).DistinctBy(h => h.Order).OrderBy(h => h.Order).ToArray();
}
