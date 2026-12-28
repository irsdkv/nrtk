namespace Nrtk;

// One owner and one assigned vehicle for the episode. No references to mutable world state.
public sealed partial class Knowledge(string actor, string vehicle)
{
    private Telemetry? self;
    private long? selfReceivedUs;

    internal (Telemetry? Sample, long? ReceivedUs) Latest(string source)
    {
        if (source == vehicle) return (self, selfReceivedUs);
        foreach (var peer in peers)
            if (peer.State.Vehicle == source) return (peer.State, peer.ReceivedUs);
        return default;
    }

    public bool Receive(Reading reading, long receivedUs) =>
        ReceiveFiltered(reading.Self.Vehicle == vehicle ? reading.Self : reading.Self.ForPeer(), receivedUs);

    internal bool ReceiveFiltered(Telemetry state, long receivedUs)
    {
        if (Access(state.Vehicle)?.Telemetry != true) return false;
        if (state.LastResult is { } result)
            state = state with { LastResult = result with { CommandId = Message.Number(result.CommandId) } };
        if (state.Vehicle != vehicle) return ReceivePeer(state, receivedUs);
        if (state.Sequence <= self?.Sequence) return false;

        self = KeepNavigation(state, self);
        selfReceivedUs = receivedUs;
        return true;
    }

    private static void NumberVisible(List<Observation> detections)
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
        o.Area is { } area && (area.Environmental != o.Environmental || area.Source != source ||
            area.SampleUs != o.SampleUs || area.ErrorM <= 0);

    internal void Restore(ActorView view, long nowUs)
    {
        if (view.Actor != actor || view.NowUs != nowUs ||
            (view.Self == null) != (view.SelfReceivedUs == null) ||
            view.Self is { } own && (own.Vehicle != vehicle || own.SampleUs > view.SelfReceivedUs || view.SelfReceivedUs > nowUs) ||
            view.Self?.NavigationUs > view.Self?.SampleUs)
            throw new InvalidDataException("Сведения не соответствуют оператору или времени записи.");
        RestoreStreams(view, nowUs);
        RestoreMail(view, nowUs);
        RestoreBrief(view.Brief, nowUs);
        self = view.Self;
        selfReceivedUs = view.SelfReceivedUs;
        var primary = PrimaryStream();
        if (view.Contact != primary?.LastContact || view.ContactReceivedUs != primary?.ContactReceivedUs ||
            !view.Observations.SequenceEqual(primary?.Slice.Observations ?? []))
            throw new InvalidDataException("Наблюдения основной машины не совпадают с полученным потоком.");
    }

    private ReceivedSlice? PrimaryStream() => streams.FirstOrDefault(s => s.Slice.Source == vehicle);

    public ActorView View(long nowUs)
    {
        var primary = PrimaryStream();
        return new(actor, nowUs, self, selfReceivedUs, primary?.LastContact, primary?.ContactReceivedUs)
        {
            Assignment = assignment, Inbox = inbox, Brief = brief, Settings = settings,
            Observations = primary == null ? [] : [.. primary.Slice.Observations],
            Feeds = feeds, Peers = peers, Streams = streams
        };
    }
}
