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

public enum FunctionKind { Drive, Camera, Payload, Controller, Radio, Mechanics }

public sealed partial record Command(long Id, string Actor, string Vehicle, FunctionKind Function,
    Point Target, long IssuedUs, long ExpiresUs);
public sealed record ActionResult(long CommandId, bool Accepted, string Reason, long AtUs,
    string? Part = null, string? Load = null);

public sealed partial record Telemetry(string Vehicle, long Sequence, long SampleUs, Pose Pose,
    long EnergyUj, int Charges, bool Drive, bool Camera, bool Payload,
    ActionResult? LastResult, double ErrorM = 0, bool HasBattery = true, bool HasPayload = true);

// Source identifies the observer. A contact is an estimate without a world object ID.
public sealed partial record Contact(string Source, long SampleUs, Point Estimate, double ErrorM);
public sealed partial record Reading(Telemetry Self, Contact? Contact, double Raw);
public sealed partial record ActorView(string Actor, long NowUs, Telemetry? Self,
    long? SelfReceivedUs, Contact? Contact, long? ContactReceivedUs);
