using System.Text.Json.Serialization;

namespace Nrtk;

// Coordinates in metres, heading in radians from +X toward +Y.
// Event times and message lifetimes are integral model microseconds.
[method: JsonConstructor]
public readonly record struct Point(double X, double Y)
{
    public double DistanceTo(Point other) => double.Hypot(X - other.X, Y - other.Y);
}

[method: JsonConstructor]
public readonly record struct Pose(Point Position, double Heading);

public enum FunctionKind { Drive, Camera, Payload, Controller, Radio }

public sealed partial record Command(long Id, string Actor, string Vehicle, FunctionKind Function,
    Point Target, long IssuedUs, long ExpiresUs);
public sealed record ActionResult(long CommandId, bool Accepted, string Reason, long AtUs);

public sealed partial record Telemetry(string Vehicle, long Sequence, long SampleUs, Pose Pose,
    long EnergyUj, int Charges, bool Drive, bool Camera, bool Payload,
    ActionResult? LastResult, double ErrorM = 0, bool HasBattery = true, bool HasPayload = true);

// Source identifies the observer. A contact is an estimate without a world object ID.
public sealed partial record Contact(string Source, long SampleUs, Point Estimate, double ErrorM);
public sealed partial record Reading(Telemetry Self, Contact? Contact, double Raw);
public sealed partial record ActorView(string Actor, long NowUs, Telemetry? Self,
    long? SelfReceivedUs, Contact? Contact, long? ContactReceivedUs);

public sealed record Entry(long TimeUs, int Order, string Kind, string Source,
    string Detail, long? CommandId, string? Audience, ActorView? Input = null, Command? Request = null);

public sealed class Journal
{
    private readonly List<Entry> entries = [];
    private readonly Dictionary<string, List<Entry>> audience = [];
    public IReadOnlyList<Entry> Entries => entries.AsReadOnly();

    internal void Restore(Entry[] history, long nowUs)
    {
        long previous = 0;
        foreach (var entry in history)
        {
            if (entry.Order != entries.Count + 1 || entry.TimeUs < previous || entry.TimeUs > nowUs)
                throw new InvalidDataException("Нарушен порядок сохранённой истории.");
            previous = entry.TimeUs;
            Append(entry);
        }
    }

    // Hidden events must not leave sequence gaps in the participant's timeline.
    public IReadOnlyList<Entry> For(string actor) =>
        audience.TryGetValue(actor, out var visible) ? visible.AsReadOnly() : [];

    private void Append(Entry entry)
    {
        entries.Add(entry);
        if (entry.Audience is not { } actor) return;
        if (!audience.TryGetValue(actor, out var visible)) audience.Add(actor, visible = []);
        visible.Add(entry with
        {
            Order = visible.Count + 1,
            CommandId = entry.CommandId is long id ? Message.Number(id) : null,
            Request = entry.Request is { } c ? c with { Id = Message.Number(c.Id) } : null
        });
    }

    public void Add(long timeUs, string kind, string source, string detail,
        long? commandId = null, string? audience = null, ActorView? input = null, Command? request = null)
    {
        if (timeUs < 0 || entries.Count > 0 && entries[^1].TimeUs > timeUs)
            throw new ArgumentOutOfRangeException(nameof(timeUs));
        Append(new Entry(timeUs, entries.Count + 1, kind, source, detail, commandId, audience, input, request));
    }
}
