using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;

namespace Nrtk;

public sealed partial class Episode
{
    // Bump when simulation rules change, independently of the archive format.
    private const string ModelVersion = "nrtk-3";
    private static double GroupWaitSeconds => DecisionCycle.Limit.TotalSeconds;
    public string RunDescription => Cycle.Mode == DecisionMode.Comparison
        ? FormattableString.Invariant($"модель {ModelVersion} · сравнение · порог {(Scenario.CommandModel ? "обычных программ " : "")}{GroupWaitSeconds} с, ждём всех")
        : FormattableString.Invariant($"модель {ModelVersion} · интерактивная игра · ожидание группы{(Scenario.CommandModel ? " обычных программ" : "")} до {GroupWaitSeconds} с");

    public void WriteSummary(Stream stream) => WriteReport(stream, full: false);
    public void WriteReport(Stream stream) => WriteReport(stream, full: true);

    private void WriteReport(Stream stream, bool full)
    {
        if (PlayerSide != null)
        {
            JsonSerializer.Serialize(stream, new
            {
                NowUs, ModelVersion, Cycle.Mode, GroupWaitSeconds, PlayerSide,
                Results
            }, ReportOptions);
            return;
        }
        var summary = ResearchResults();
        var run = new
        {
            NowUs, Scenario.Map, Scenario.Seed, CutReturnUs, ModelVersion, Cycle.Mode, GroupWaitSeconds,
            Programs = actors.ToDictionary(p => p.Key, p => p.Value.Program),
            Scenario, Catalog = Installed(), Scenario.DurationUs, EndedEarly,
            Results, Machines, People, Inventory, Jobs, Trips, Preparations, Fields = Fields.Capture(),
            Effects = effects, Terminals = terminals.Capture(), Serials = works.Capture().Serials,
            summary.Candidates, summary.NodeJobs, summary.Sides, summary.Equipment, summary.Consumed, summary.Messages, summary.Highlights,
            summary.Actions, summary.Missed, EventCount = Events.Count, EventCounts = journal.Index.Counts,
            Inboxes = full ? knowledge.ToDictionary(p => p.Key, p => p.Value.View(NowUs).Inbox) : null,
            Events = full ? Events : null
        };
        JsonSerializer.Serialize(stream, run, full ? ReportOptions : SummaryOptions);
    }

    private static readonly JsonSerializerOptions SummaryOptions = new()
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        Converters = { new JsonStringEnumConverter() },
        // Preserve required nulls such as the root part's parent and mount.
        TypeInfoResolver = new DefaultJsonTypeInfoResolver { Modifiers = { type =>
        {
            foreach (var p in type.Properties)
                if (p.Name is "Events" or "Inboxes") p.ShouldSerialize = (_, value) => value != null;
        } } }
    };

    private static readonly JsonSerializerOptions ReportOptions = new()
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        Converters = { new JsonStringEnumConverter<FunctionKind>(), new JsonStringEnumConverter<DecisionMode>() },
        TypeInfoResolver = new DefaultJsonTypeInfoResolver { Modifiers = { UseInboxPrefix } }
    };

    // Inboxes are append-only. Only this export replaces the mail in each
    // input with its exact prefix length, including ties at the same time.
    private static void UseInboxPrefix(JsonTypeInfo type)
    {
        if (type.Type != typeof(ActorView)) return;
        type.Properties.Remove(type.Properties.Single(p => p.Name == nameof(ActorView.Inbox)));
        var prefix = type.CreateJsonPropertyInfo(typeof(int), "InboxCount");
        prefix.Get = actor => ((ActorView)actor).Inbox.Count;
        type.Properties.Add(prefix);
    }
}
