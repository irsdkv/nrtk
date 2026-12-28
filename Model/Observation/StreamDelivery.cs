namespace Nrtk;

public sealed partial record MessageContent
{
    public ObservationSlice? Live { get; init; }
    [System.Text.Json.Serialization.JsonInclude] internal Signal[]? Signals { get; init; }
}

public sealed partial class Episode
{
    public void SetFeed(string actor, Feed feed)
    {
        EnsureBoundary();
        controls.EnsureUnmanaged(actor, feed.Source, PermissionKind.Telemetry, PermissionKind.Live);
        KnowledgeOf(actor).SetFeed(feed);
        journal.Add(NowUs, "intervention", actor,
            $"Доступ к {feed.Source} · телеметрия {(feed.Telemetry ? "да" : "нет")} · наблюдения {(feed.Live ? "да" : "нет")}",
            audience: actor);
    }

    private Telemetry Filter(string actor, Telemetry state)
    {
        if (state.Control == null) return state.ForPeer();
        var visible = controls.Visible(actor, state.Vehicle, state.Control);
        if (visible == null) return state.ForPeer();
        return state with
        {
            Control = visible,
            Mechanisms = visible.Mechanics.Actor == actor && visible.Mechanics == Unit(state.Vehicle).Control.Mechanics
                ? state.Mechanisms : [],
            Guidance = visible.Drive.Actor == actor && visible.Drive == Unit(state.Vehicle).Control.Drive
                ? state.Guidance : null,
            LastResult = state.LastResult is { } result &&
                delivery.CommandFunction(actor, state.Vehicle, result) is { } function &&
                controls.Allowed(new(actor, PermissionKind.Candidate, state.Vehicle, function)) ? result : null
        };
    }

    private void SubmitReading(BattleUnit u, Reading reading)
    {
        var source = u.Vehicle;
        var state = reading.Self with
        {
            Nodes = terminals.Inspect(source), Control = u.Control,
            Mechanisms = u.Control.Mechanics.Active ? [.. u.Mechanisms()] : []
        };
        var radio = u.Build.Radio;
        ObservationSlice? live = null;
        foreach (var receiver in Scenario.Actors)
        {
            if (staff.Absent(receiver.Actor) || KnowledgeOf(receiver.Actor).Access(source) is not { } access) continue;
            bool local = Local(receiver.Actor, source);
            string actor = receiver.Actor;
            if (access.Telemetry)
            {
                var visible = Filter(actor, state);
                delivery.Send(source, actor, new(Reading: new(visible, null, 0)), radio.ReadingBytes, radio.LifetimeUs,
                    replaceKey: source, local: local);
            }
            if (!access.Live) continue;
            live ??= new(source, state.Sequence, state.SampleUs, [.. reading.Detections]);
            bool raw = receiver.Vehicle == source && receiver.Interpretation != null;
            delivery.Send(source, actor, new() { Live = live, Signals = raw ? reading.Signals : null },
                Scenario.Live.PortionBytes(raw), Scenario.Live.LifetimeUs, local: local);
        }
    }
}
