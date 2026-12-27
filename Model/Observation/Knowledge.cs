using System.Collections.Immutable;

namespace Nrtk;

// One owner and one assigned vehicle for the episode. No references to mutable world state.
public sealed partial class Knowledge(string actor, string vehicle)
{
    private Telemetry? self;
    private long? selfReceivedUs;
    private Contact? contact;
    private long? contactReceivedUs;

    private ImmutableList<Observation> observations = [];

    public bool Receive(Reading reading, long receivedUs, Processing? interpretation = null, Random? random = null)
    {
        if (Access(reading.Self.Vehicle)?.Telemetry != true) return false;
        if (reading.Self.Vehicle != vehicle)
            return ReceivePeer(reading.Self, receivedUs);
        if (reading.Self.Sequence <= self?.Sequence)
            return false;

        var detections = new List<Observation>(reading.Detections);
        if (interpretation != null)
        {
            ArgumentNullException.ThrowIfNull(random);
            for (int i = 0; i < reading.Signals.Length; i++)
                if (reading.Signals[i].Process(vehicle, i, true, interpretation, random) is { } interpreted)
                    detections.Add(interpreted);
        }
        NumberVisible(detections);
        observations = [.. detections];
        self = KeepNavigation(reading.Self, self);
        if (self.LastResult is { } result)
            self = self with { LastResult = result with { CommandId = Message.Number(result.CommandId) } };
        selfReceivedUs = receivedUs;
        // A missed detection doesn't refresh or invalidate the last known position.
        var best = reading.Contact;
        foreach (var report in detections)
            if (report.Area is { } mark && (best == null || mark.SampleUs > best.SampleUs)) best = mark;
        if (best is { } detection && (contact == null || detection.SampleUs > contact.SampleUs))
        {
            contact = detection;
            contactReceivedUs = receivedUs;
        }
        return true;
    }

    internal static void NumberVisible(List<Observation> detections)
    {
        // Hidden misses must not leave gaps in the actor's measurement numbers.
        var visible = new Dictionary<int, int>();
        for (int i = 0; i < detections.Count; i++)
        {
            int measurement = detections[i].Measurement;
            visible.TryAdd(measurement, visible.Count);
            detections[i] = detections[i] with { Measurement = visible[measurement] };
        }
    }

    private static Telemetry KeepNavigation(Telemetry latest, Telemetry? previous) =>
        latest.NavigationAvailable || previous == null ? latest : latest with
        {
            Pose = previous.Pose, AltitudeM = previous.AltitudeM, ErrorM = previous.ErrorM,
            NavigationUs = previous.NavigationUs
        };

    private static bool Invalid(Observation o, string source, long sampleUs) =>
        o == null || o.SampleUs > sampleUs || o.SampleUs < 0 || o.Sector is < 0 or > 7 ||
        o.Area is { } area && (area.Source != source || area.SampleUs != o.SampleUs || area.ErrorM <= 0);

    internal void Restore(ActorView view, long nowUs)
    {
        if (view.Actor != actor || view.NowUs != nowUs ||
            (view.Self == null) != (view.SelfReceivedUs == null) ||
            (view.Contact == null) != (view.ContactReceivedUs == null) ||
            view.Self is { } own && (own.Vehicle != vehicle || own.SampleUs > view.SelfReceivedUs || view.SelfReceivedUs > nowUs) ||
            view.Self?.NavigationUs > view.Self?.SampleUs ||
            view.Observations.Any(o => view.Self == null || Invalid(o, vehicle, view.Self.SampleUs)) ||
            view.Contact is { } mark && (mark.Source != vehicle || mark.SampleUs > view.ContactReceivedUs || view.ContactReceivedUs > nowUs))
            throw new InvalidDataException("Сведения не соответствуют оператору или времени записи.");
        RestoreStreams(view, nowUs);
        RestoreMail(view, nowUs);
        RestoreBrief(view.Brief, nowUs);
        observations = view.Observations;
        self = view.Self;
        selfReceivedUs = view.SelfReceivedUs;
        contact = view.Contact;
        contactReceivedUs = view.ContactReceivedUs;
    }

    public ActorView View(long nowUs) => new(actor, nowUs, self, selfReceivedUs, contact, contactReceivedUs)
    {
        Assignment = assignment, Inbox = inbox, Brief = brief, Settings = settings,
        Observations = observations, Feeds = feeds, Peers = peers, Streams = streams
    };
}
