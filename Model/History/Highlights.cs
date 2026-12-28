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

    // A slot may be repaired or receive another serial. These are historical hits, not a serial history.
    public IEnumerable<(string Name, string Slot, Highlight Hit)> ResearchPayloadLosses(string vehicle)
    {
        if (PlayerSide != null || !Finished) yield break;
        var unit = Unit(vehicle);
        if (!unit.Ready || !unit.Design.Providers(FunctionKind.Payload).Any(p => unit.Design.Installed(p.Id))) yield break;
        foreach (var part in unit.Design.Parts)
        {
            if (part.Profile.Kind != PartKind.Platform && !part.Profile.Functions.Contains(FunctionKind.Payload)) continue;
            if (!unit.Payload.Destroyed(part.Id) || !unit.Design.Installed(part.Id)) continue;
            if (journal.Index.PayloadLoss(vehicle, part) is not { } loss) continue;
            yield return (part.Profile.Name, part.Id, loss.First);
            if (loss.Last.Order != loss.First.Order) yield return (part.Profile.Name, part.Id, loss.Last);
        }
    }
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

    // A vehicle has one platform and drive, but several independent payload slots can be hit.
    private const string Platform = "effect.hit/platform", Drive = "effect.hit/drive", Module = "effect.hit/payload/";
    internal void RecordPlatformLoss(Entry hit, string vehicle) => Remember(hit, Platform, vehicle);
    internal void RecordDriveLoss(Entry hit, string vehicle) => Remember(hit, Drive, vehicle);
    internal void RecordPayloadLoss(Entry hit, string vehicle, string slot) => Remember(hit, Module + slot, vehicle);

    internal Sample? PayloadLoss(string vehicle, Part part)
    {
        string group = part.Profile.Kind == PartKind.Platform ? Platform :
            part.Profile.Functions.Contains(FunctionKind.Drive) ? Drive : Module + part.Id;
        return Samples.GetValueOrDefault(group)?.GetValueOrDefault(vehicle);
    }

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
