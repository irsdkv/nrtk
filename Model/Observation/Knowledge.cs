namespace Nrtk;

// One owner and one assigned vehicle for the episode. No references to mutable world state.
public sealed class Knowledge(string actor, string vehicle)
{
    private Telemetry? self;
    private long? selfReceivedUs;
    private Contact? contact;
    private long? contactReceivedUs;

    private IReadOnlyList<Observation> observations = [];

    public bool Receive(Reading reading, long receivedUs, Processing? interpretation = null, Random? random = null)
    {
        if (reading.Self.Vehicle != vehicle || reading.Self.Sequence <= self?.Sequence)
            return false;

        var detections = new List<Observation>(reading.Detections);
        if (interpretation != null)
        {
            ArgumentNullException.ThrowIfNull(random);
            for (int i = 0; i < reading.Signals.Length; i++)
                if (reading.Signals[i].Process(vehicle, i, true, interpretation, random) is { } interpreted)
                    detections.Add(interpreted);
        }
        // Hidden misses must not leave gaps in the actor's measurement numbers.
        var visible = new Dictionary<int, int>();
        for (int i = 0; i < detections.Count; i++)
        {
            int measurement = detections[i].Measurement;
            visible.TryAdd(measurement, visible.Count);
            detections[i] = detections[i] with { Measurement = visible[measurement] };
        }
        observations = detections.AsReadOnly();
        var latest = reading.Self;
        if (!latest.NavigationAvailable && self != null)
            latest = latest with
            {
                Pose = self.Pose, AltitudeM = self.AltitudeM, ErrorM = self.ErrorM, NavigationUs = self.NavigationUs
            };
        self = latest;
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

    internal void Restore(ActorView view, long nowUs)
    {
        if (view.Actor != actor || view.NowUs != nowUs ||
            (view.Self == null) != (view.SelfReceivedUs == null) ||
            (view.Contact == null) != (view.ContactReceivedUs == null) ||
            view.Self is { } own && (own.Vehicle != vehicle || own.SampleUs > view.SelfReceivedUs || view.SelfReceivedUs > nowUs) ||
            view.Self?.NavigationUs > view.Self?.SampleUs ||
            view.Observations.Any(o => o == null || view.Self == null || o.SampleUs > view.Self.SampleUs ||
                o.SampleUs < 0 || o.Sector is < 0 or > 7 || o.Area is { } area &&
                (area.Source != vehicle || area.SampleUs != o.SampleUs || area.ErrorM <= 0)) ||
            view.Contact is { } mark && (mark.Source != vehicle || mark.SampleUs > view.ContactReceivedUs || view.ContactReceivedUs > nowUs))
            throw new InvalidDataException("Сведения не соответствуют оператору или времени записи.");
        observations = Array.AsReadOnly(view.Observations.ToArray());
        self = view.Self;
        selfReceivedUs = view.SelfReceivedUs;
        contact = view.Contact;
        contactReceivedUs = view.ContactReceivedUs;
    }

    public ActorView View(long nowUs) => new(actor, nowUs, self, selfReceivedUs, contact, contactReceivedUs)
    {
        Observations = observations
    };
}
