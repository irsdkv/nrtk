namespace Nrtk;

public enum DecisionMode { Interactive, Comparison }

public sealed partial record Scenario
{
    public DecisionMode Mode { get; init; } = DecisionMode.Interactive;
}

public sealed partial record ActorProfile
{
    public ProgramSpec Program { get; init; } = ProgramSpec.Reference;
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

[method: System.Text.Json.Serialization.JsonConstructor]
public readonly record struct CallId(Guid Session, long Cycle, string Actor, int Attempt);
public sealed record ProgramCall(CallId Id, ActorView Input, string? Memory);
public sealed partial record ActorAction;
public sealed record ProgramReply(ActorAction[] Actions, string Reason, string? Memory = null);

public interface IActorProgram
{
    // Never wait for a process here. A valid empty list explicitly chooses no action.
    ValueTask<ProgramReply> DecideAsync(ProgramCall call, CancellationToken token);
}

public sealed record ProgramState(string Actor, string? Memory);
public sealed record ProgramStatus(CallId Id, bool Ready, string? Error);
public sealed record DecisionResult(ProgramCall Call, ProgramReply? Reply);
