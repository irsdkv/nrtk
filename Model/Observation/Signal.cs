using System.Collections.Immutable;
using System.Text.Json.Serialization;

namespace Nrtk;

public sealed partial record Telemetry
{
    public bool NavigationAvailable { get; init; } = true;
    public long? NavigationUs { get; init; }
    public double? AltitudeM { get; init; }
}

public sealed partial record Contact
{
    public double? AltitudeM { get; init; }
    public bool Environmental { get; init; }

    internal static Contact? LatestTarget(IEnumerable<Observation> reports) =>
        reports.Select(o => o.Area).OfType<Contact>().Where(c => !c.Environmental).MaxBy(c => c.SampleUs);
}

// Measurement is a local index within a single snapshot, shared by both branches.
public sealed record Observation(SensorChannel Channel, long SampleUs, bool ByOperator, string? Type,
    Contact? Area, int? Sector, int Measurement, string? Part = null, bool Environmental = false);

public sealed partial record ActorView
{
    public ImmutableList<Observation> Observations { get; init; } = [];

    // Decision inputs retain value equality across save/load, including the measured rows.
    public bool Equals(ActorView? other) => other != null && Actor == other.Actor && NowUs == other.NowUs &&
        Self == other.Self && SelfReceivedUs == other.SelfReceivedUs && Contact == other.Contact &&
        ContactReceivedUs == other.ContactReceivedUs && Observations.SequenceEqual(other.Observations) &&
        Feeds.SequenceEqual(other.Feeds) && Peers.SequenceEqual(other.Peers) && Streams.SequenceEqual(other.Streams) &&
        Assignment == other.Assignment && Addresses.SequenceEqual(other.Addresses) &&
        Inbox.SequenceEqual(other.Inbox) && BoardEquals(other) && Brief == other.Brief &&
        Stock == other.Stock && MailLifetimeUs == other.MailLifetimeUs &&
        Map == other.Map && Objective == other.Objective && DecisionIntervalUs == other.DecisionIntervalUs &&
        Settings == other.Settings && ControlEquals(other) && Feedback.SequenceEqual(other.Feedback) &&
        TravelProfiles.SequenceEqual(other.TravelProfiles) && CommandReports.SequenceEqual(other.CommandReports) && OperatorViewEquals(other) &&
        CommandOrganization == other.CommandOrganization;

    public override int GetHashCode() => HashCode.Combine(Actor, NowUs, Self, SelfReceivedUs, Contact, ContactReceivedUs);
}

public sealed partial record Reading
{
    // Simulation-only context for a delayed interpretation. No world object references.
    [JsonInclude] internal Signal[] Signals { get; init; } = [];
    [JsonInclude] internal Observation[] Detections { get; init; } = [];

    public bool Equals(Reading? other) => other != null && Self == other.Self && Contact == other.Contact &&
        Raw == other.Raw && Signals.SequenceEqual(other.Signals) && Detections.SequenceEqual(other.Detections);

    public override int GetHashCode() => HashCode.Combine(Self, Contact, Raw);
}

internal sealed record Signal(SensorChannel Channel, long SampleUs, double Raw, string Kind,
    Transform3 Source, Transform3 Receiver, double ErrorM, bool BearingOnly, bool Altitude, string? Part = null,
    bool DetectionOnly = false, bool Environmental = false)
{
    // World provenance belongs to the sampled signal, never to an actor's report.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? TargetVehicle { get; init; }

    public static bool Succeeds(double probability, Random random) =>
        probability >= 1 || probability > 0 && random.NextDouble() < probability;

    public static Point Estimate(Point position, double errorM, Random random)
    {
        double angle = Math.Tau * random.NextDouble();
        double radius = errorM * Math.Sqrt(random.NextDouble());
        return new(position.X + radius * Math.Cos(angle), position.Y + radius * Math.Sin(angle));
    }

    public Observation? Process(string vehicle, int index, bool byOperator, Processing profile, Random random)
    {
        if (!Succeeds(Raw * profile.Detect, random)) return null;
        string? type = Succeeds(profile.Classify * Raw, random) ? Kind : null;
        Contact? area = null;
        int? sector = null;
        if (!DetectionOnly && Succeeds(profile.Locate, random))
        {
            if (BearingOnly)
            {
                double bearing = Math.Atan2(Source.Y - Receiver.Y, Source.X - Receiver.X);
                sector = ((int)Math.Round(bearing * 8 / Math.Tau) + 8) % 8;
            }
            else
            {
                var estimate = Estimate(new(Source.X, Source.Y), ErrorM, random);
                area = new(vehicle, SampleUs, estimate, ErrorM)
                {
                    Environmental = Environmental,
                    AltitudeM = Altitude ? Source.Z + (2 * random.NextDouble() - 1) * ErrorM : null
                };
            }
        }
        return new(Channel, SampleUs, byOperator, type, area, sector, index, Part, Environmental);
    }
}
