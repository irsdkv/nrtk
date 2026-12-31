using System.Text.Json;
using System.Text.Json.Serialization;

namespace Nrtk;

internal sealed record TerraTool(string Name, string Description, JsonElement Parameters,
    bool Research = false, bool Mutates = false);

internal sealed record TerraToolFailure(bool Ok, bool Applied, object Error);

internal interface ITerraToolModule
{
    IReadOnlyList<TerraTool> Tools { get; }
    object Invoke(TerraToolContext context, string name, JsonElement args);
}

// A context exists only while the model thread services a request. CLI callbacks
// enqueue requests; they never receive this context or access the live episode.
internal sealed class TerraToolContext(Episode episode, string actor, ActorView view,
    bool preparing, List<ActorAction> staged, TerraPreparation? preparation = null,
    CommandDecisionWindow? decisionWindow = null, IReadOnlyList<ActorAction>? preparedRequests = null)
{
    public Episode Episode { get; } = episode;
    public string Actor { get; } = actor;
    public ActorView View { get; } = view;
    public bool Preparing { get; } = preparing;
    public TerraPreparation? Preparation { get; } = preparation;
    public CommandDecisionWindow? DecisionWindow { get; } = decisionWindow;
    public IReadOnlyList<ActorAction> PreparedRequests { get; } = preparedRequests ?? [];
    public IReadOnlyList<ActorAction> StagedRequests => staged;
    public void Stage(ActorAction action) => staged.Add(action);
}

internal static class TerraToolJson
{
    internal const int ResponseBytes = 8192;
    internal static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter(allowIntegerValues: false) },
        RespectRequiredConstructorParameters = true,
        RespectNullableAnnotations = true,
        AllowDuplicateProperties = false,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
    };

    public static T Get<T>(JsonElement args) => args.Deserialize<T>(Options)
        ?? throw new JsonException("Не заданы параметры инструмента.");

    public static JsonElement Schema(string json) => JsonSerializer.Deserialize<JsonElement>(json);

    public static object Success(object? result = null, bool applied = false) =>
        new { ok = true, applied, result };

    public static object Error(string code, string field, string message, string suggestion, string help) =>
        new TerraToolFailure(false, false, new { code, field, message, suggestion, help });
}
