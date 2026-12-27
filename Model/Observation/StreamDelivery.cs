namespace Nrtk;

public sealed partial record MessageContent
{
    public ObservationSlice? Live { get; init; }
}

public sealed partial class Episode
{
    public void SetFeed(string actor, Feed feed)
    {
        EnsureBoundary();
        KnowledgeOf(actor).SetFeed(feed);
        journal.Add(NowUs, "intervention", actor,
            $"Доступ к {feed.Source} · телеметрия {(feed.Telemetry ? "да" : "нет")} · наблюдения {(feed.Live ? "да" : "нет")}",
            audience: actor);
    }

    private void SubmitReading(BattleUnit u, Reading reading)
    {
        var source = u.Vehicle;
        var state = reading.Self with { Nodes = terminals.Inspect(source), Control = u.Control };
        var radio = u.Build.Radio;
        ObservationSlice? live = null;
        foreach (var receiver in Scenario.Actors)
        {
            if (KnowledgeOf(receiver.Actor).Access(source) is not { } access) continue;
            bool local = Local(receiver.Actor, source);
            string actor = receiver.Actor;
            if (access.Telemetry)
            {
                // Only the assigned operator's snapshot carries the original signal for interpretation.
                var own = state.LastResult is { } result && !delivery.SentBy(actor, result.CommandId)
                    ? state with { LastResult = null } : state;
                var snapshot = receiver.Vehicle == source ? reading with { Self = own } : new Reading(state.ForPeer(), null, 0);
                delivery.Send(source, actor, new(Reading: snapshot), radio.ReadingBytes, radio.LifetimeUs,
                    replaceKey: source, local: local);
            }
            if (!access.Live) continue;
            if (live == null)
            {
                var observations = new List<Observation>(reading.Detections);
                Knowledge.NumberVisible(observations);
                live = new(source, state.Sequence, state.SampleUs, [.. observations]);
            }
            delivery.Send(source, actor, new() { Live = live }, Scenario.Live.Bytes, Scenario.Live.LifetimeUs,
                local: local);
        }
    }
}
