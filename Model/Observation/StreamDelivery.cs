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
        units.Single(u => u.Actor.Actor == actor).Knowledge.SetFeed(feed);
        journal.Add(NowUs, "intervention", actor,
            $"Доступ к {feed.Source} · телеметрия {(feed.Telemetry ? "да" : "нет")} · наблюдения {(feed.Live ? "да" : "нет")}",
            audience: actor);
    }

    private void SubmitReading(BattleUnit u, Reading reading)
    {
        var source = u.Actor.Vehicle;
        var state = reading.Self with { Nodes = terminals.Inspect(source), Control = u.Control };
        var radio = u.Build.Radio;
        ObservationSlice? live = null;
        foreach (var receiver in units)
        {
            if (receiver.Knowledge.Access(source) is not { } access) continue;
            bool local = receiver == u && receiver.Actor.Local;
            string actor = receiver.Actor.Actor;
            if (access.Telemetry)
            {
                // Only the assigned operator's snapshot carries the original signal for interpretation.
                var snapshot = receiver == u ? reading with { Self = state } : new Reading(state with { LastResult = null, Control = Assignments.Initial }, null, 0);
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
