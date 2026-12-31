using System.Text.Json.Serialization;

namespace Nrtk;

public enum DecisionMode { Interactive, Comparison }

public sealed partial record Scenario
{
    public DecisionMode Mode { get; init; } = DecisionMode.Interactive;
    // Null permits unrestricted research. Help, readiness and changes paging
    // never consume this optional pre-battle budget.
    public int? CommandPreparationResearchCalls { get; init; }
    public PreparedCommandActions[] CommandPreparedActions { get; init; } = [];
    public CommandPreparationMessage[] CommandPreparationMessages { get; init; } = [];
}

public sealed record PreparedCommandActions(string Actor, ActorAction[] Actions,
    long? PlayerRevision = null, long? MandatoryRevision = null);
public sealed record CommandPreparationMessage(long Number, string Sender, string Recipient, string Kind, string Text);

public sealed partial record ActorProfile
{
    public ProgramSpec Program { get; init; } = ProgramSpec.Reference;

    // A saved identity is not an executable path or permission to run a file.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? OpponentFileSha256 { get; init; }
}

// A null initial state declares a stateless program. An empty string is a state.
public sealed record ProgramSpec(string Id, string Version, bool External = false, bool AcceptsText = true,
    string? InitialMemory = null, int? MaxInputBytes = null)
{
    public static readonly ProgramSpec Reference = new("reference", "1", InitialMemory: "{}");

    public void Validate()
    {
        if (string.IsNullOrWhiteSpace(Id) || string.IsNullOrWhiteSpace(Version) || MaxInputBytes <= 0)
            throw new InvalidDataException("Проверьте имя, версию и предел входных данных программы.");
    }
}

[method: JsonConstructor]
public readonly record struct CallId(Guid Session, long Cycle, string Actor, int Attempt);
public sealed record ProgramCall(CallId Id, ActorView Input, string? Memory);
public sealed partial record ActorAction;
public sealed record ProgramReply(ActorAction[] Actions, string Reason, string? Memory = null);

public interface IActorProgram
{
    string? FileSha256 => null;

    // Only a bound in-process implementation can opt in. An external program's
    // serialized specification cannot remove its execution deadline.
    bool WaitWithoutDeadline => false;

    // Never wait for a process here. A valid empty list explicitly chooses no action.
    ValueTask<ProgramReply> DecideAsync(ProgramCall call, CancellationToken token);
}

public sealed record ProgramState(string Actor, string? Memory);
public sealed record ProgramStatus(CallId Id, bool Ready, string? Error);
public sealed record DecisionResult(ProgramCall Call, ProgramReply? Reply);

public sealed partial class Episode
{
    public void RecordCommandSessionError(string actor, string message, bool disconnected = false)
    {
        Actor(actor);
        journal.Add(NowUs, disconnected ? "command-session-disconnected" : "command-session-error",
            actor, message, audience: actor);
    }

    public void RecordPreparedCommandReconsideration(string actor)
    {
        Actor(actor);
        journal.Add(NowUs, "command-prepared-reconsider", actor,
            "Обязательные вводные изменились после подготовки. Первоначальные запросы не отправлены; требуется пересмотр.", audience: actor);
    }
}
