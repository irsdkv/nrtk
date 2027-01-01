using System.Collections.Immutable;
using System.Text.Json.Serialization;

namespace Nrtk;

public sealed record Feed(string Source, bool Telemetry = true, bool Live = false)
{
    // Only the team overview generated for a scripted lead is redundant
    // when the team is reorganized under independent commanders.
    [JsonInclude, JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    internal bool LeadOverviewOnly { get; init; }
}
public sealed record LiveProfile(int Bytes = 128, long LifetimeUs = 1_500_000, int RawBytes = 128)
{
    public int PortionBytes(bool raw) => raw ? checked(Bytes + RawBytes) : Bytes;
}
public sealed record PeerTelemetry(Telemetry State, long ReceivedUs)
{
    // Unaddressed samples, including older saves, carry only public status.
    public Telemetry State { get; } = State.ForPeer();
    [JsonInclude, JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    internal string? Recipient { get; }

    [JsonConstructor]
    internal PeerTelemetry(Telemetry state, long receivedUs, string? recipient = null) : this(state, receivedUs)
    {
        if (recipient == null) return;
        Recipient = recipient;
        State = state;
    }
}

public sealed record ObservationSlice(string Source, long Sequence, long SampleUs,
    ImmutableArray<Observation> Observations)
{
    public bool Equals(ObservationSlice? other) => other != null && Source == other.Source &&
        Sequence == other.Sequence && SampleUs == other.SampleUs && Observations.SequenceEqual(other.Observations);

    public override int GetHashCode() => HashCode.Combine(Source, Sequence, SampleUs);
}

public sealed record ReceivedSlice(ObservationSlice Slice, long ReceivedUs,
    Contact? LastContact = null, long? ContactReceivedUs = null);

public sealed partial record Scenario
{
    public LiveProfile Live { get; init; } = new();
}

public sealed partial record ActorProfile
{
    public Feed[] Feeds { get; init; } = [];
}

public sealed partial record ActorView
{
    public ImmutableArray<Feed> Feeds { get; init; } = [];
    public ImmutableArray<PeerTelemetry> Peers
    {
        get;
        init
        {
            foreach (var peer in value)
                if (peer?.Recipient is { } recipient && recipient != Actor)
                    throw new InvalidDataException("Снимок управления адресован другому актору.");
            field = value;
        }
    } = [];
    public ImmutableArray<ReceivedSlice> Streams { get; init; } = [];
}

public sealed partial class Knowledge
{
    private ImmutableArray<Feed> feeds = [new(vehicle)];
    private ImmutableArray<PeerTelemetry> peers = [];
    private ImmutableArray<ReceivedSlice> streams = [];

    public Knowledge(ActorProfile profile) : this(profile.Actor, profile.Vehicle)
    {
        brief = Organization.Initial(profile);
        settings = new(profile.Flight, profile.CruiseAltitudeM, profile.FieldTarget, profile.Briefing);
        assignment = new(profile.Side, profile.Vehicle, profile.Destination, profile.Local, profile.MaxAgeUs);
        feeds = profile.Vehicle.Length == 0 || profile.Feeds.Any(f => f.Source == profile.Vehicle)
            ? [.. profile.Feeds] : [new(profile.Vehicle), .. profile.Feeds];
    }

    internal static void Validate(Scenario scenario)
    {
        if (scenario.Live.Bytes <= 0 || scenario.Live.RawBytes <= 0 ||
            scenario.Live.Bytes > int.MaxValue - scenario.Live.RawBytes || scenario.Live.LifetimeUs <= 0 ||
            scenario.Live.LifetimeUs > long.MaxValue - scenario.DurationUs)
            throw new InvalidDataException("Проверьте объём и срок доставки порций наблюдения.");
        foreach (var actor in scenario.Actors)
            if (actor.Feeds.Any(f => f == null ||
                !scenario.Vehicles.Any(v => v.Vehicle == f.Source && scenario.SideOf(v.Vehicle) == actor.Side)) ||
                actor.Feeds.DistinctBy(f => f.Source).Count() != actor.Feeds.Length)
                throw new InvalidDataException($"Проверьте источники данных для {actor.Actor}.");
    }

    internal Feed? Access(string source) => feeds.FirstOrDefault(f => f.Source == source);

    internal void SetFeed(Feed feed)
    {
        var current = Access(feed.Source) ?? throw new ArgumentException("Неизвестный источник данных.");
        feeds = feeds.Replace(current, feed);
    }

    private bool ReceivePeer(Telemetry state, long receivedUs)
    {
        var previous = peers.FirstOrDefault(p => p.State.Vehicle == state.Vehicle);
        if (state.Sequence <= previous?.State.Sequence) return false;
        var next = new PeerTelemetry(KeepNavigation(state, previous?.State), receivedUs,
            state.Control != null ? actor : null);
        peers = previous == null ? peers.Add(next) : peers.Replace(previous, next);
        return true;
    }

    internal ObservationSlice? ReceiveLive(ObservationSlice slice, long receivedUs, Signal[]? signals = null,
        Processing? interpretation = null, Random? random = null, Action<Signal, Observation>? detected = null)
    {
        if (Access(slice.Source)?.Live != true) return null;
        var previous = streams.FirstOrDefault(s => s.Slice.Source == slice.Source);
        if (slice.Sequence <= previous?.Slice.Sequence) return null;

        // Keep original measurement indices until both branches have run. Late or
        // revoked portions must not consume another recognition attempt.
        var detections = new List<Observation>(slice.Observations);
        if (slice.Source == vehicle && signals != null && interpretation != null)
        {
            ArgumentNullException.ThrowIfNull(random);
            for (int i = 0; i < signals.Length; ++i)
                if (signals[i].Process(vehicle, i, true, interpretation, random) is { } report)
                {
                    detections.Add(report);
                    detected?.Invoke(signals[i], report);
                }
        }
        NumberVisible(detections);
        slice = slice with { Observations = [.. detections] };
        var latest = Contact.LatestTarget(slice.Observations);
        var next = latest != null && (previous?.LastContact == null || latest.SampleUs > previous.LastContact.SampleUs)
            ? new ReceivedSlice(slice, receivedUs, latest, receivedUs)
            : new ReceivedSlice(slice, receivedUs, previous?.LastContact, previous?.ContactReceivedUs);
        streams = previous == null ? streams.Add(next) : streams.Replace(previous, next);
        return slice;
    }

    private void RestoreStreams(ActorView view, long nowUs)
    {
        // A revoked source still owns its last delivered value. Check its identity, not today's grant.
        if (view.Feeds.Any(f => f == null) ||
            !view.Feeds.Select(f => f.Source).SequenceEqual(feeds.Select(f => f.Source)) ||
            view.Peers.Any(p => p?.State == null || p.State.Vehicle == vehicle || Access(p.State.Vehicle) == null ||
                p.State.Sequence <= 0 || p.State.SampleUs < 0 || p.State.SampleUs > p.ReceivedUs ||
                p.State.NavigationUs > p.State.SampleUs || p.ReceivedUs > nowUs) ||
            view.Peers.DistinctBy(p => p.State.Vehicle).Count() != view.Peers.Length ||
            view.Streams.Any(s => s?.Slice == null || Access(s.Slice.Source) == null ||
                s.Slice.Sequence <= 0 || s.Slice.SampleUs < 0 || s.Slice.SampleUs > s.ReceivedUs ||
                s.ReceivedUs > nowUs || s.Slice.Observations.Any(o => Invalid(o, s.Slice.Source, s.Slice.SampleUs)) ||
                (s.LastContact == null) != (s.ContactReceivedUs == null) || s.ContactReceivedUs > s.ReceivedUs ||
                s.LastContact is { } c && (c.Environmental || c.Source != s.Slice.Source ||
                    c.SampleUs > s.ContactReceivedUs || c.ErrorM <= 0)) ||
            view.Streams.DistinctBy(s => s.Slice.Source).Count() != view.Streams.Length)
            throw new InvalidDataException("Проверьте источники и время получения сохранённых данных.");
        feeds = view.Feeds;
        peers = view.Peers;
        streams = view.Streams;
    }
}
