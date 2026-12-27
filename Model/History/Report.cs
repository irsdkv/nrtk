using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;

namespace Nrtk;

public sealed partial class Episode
{
    // Bump when simulation rules change, independently of the archive format.
    private const string ModelVersion = "nrtk-1";
    private static double GroupWaitSeconds => DecisionCycle.Limit.TotalSeconds;
    private string RunDescription => FormattableString.Invariant(
        $"модель {ModelVersion} · {(Cycle.Mode == DecisionMode.Comparison ? "сравнение" : "интерактивная игра")} · ожидание группы до {GroupWaitSeconds} с");

    public void WriteReport(Stream stream)
    {
        if (PlayerSide != null)
        {
            JsonSerializer.Serialize(stream, new
            {
                NowUs, ModelVersion, Cycle.Mode, GroupWaitSeconds, PlayerSide,
                Results = Results.Where(result => result.Side == PlayerSide)
            }, ReportOptions);
            return;
        }
        var run = new
        {
            NowUs, Scenario.Map, Scenario.Seed, CutReturnUs, ModelVersion, Cycle.Mode, GroupWaitSeconds,
            Programs = actors.ToDictionary(p => p.Key, p => p.Value.Program),
            Inboxes = knowledge.ToDictionary(p => p.Key, p => p.Value.View(NowUs).Inbox),
            Results, Machines, Events
        };
        JsonSerializer.Serialize(stream, run, ReportOptions);
    }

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
