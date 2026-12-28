namespace Nrtk;

static class KnowledgeChecks
{
    public static void Run()
    {
        var profile = new ActorProfile("A", "observer", "machine", default, false, false, 100, false)
        {
            Feeds = [new("peer", Live: true), new("second", Live: true)]
        };
        var k = new Knowledge(profile);
        var mark = new Contact("peer", 8, new(2, 4), 3);
        var state = new Telemetry("peer", 2, 10, new(new(4, 7), 1), 80, 0, true, true, false, null);
        var privateState = state with { Control = Assignments.Initial, LastResult = new(1, true, "ok", 10) };
        var slice = new ObservationSlice("peer", 2, 10, [new(SensorChannel.Visual, 8, false, null, mark, null, 0)]);
        Check.That(k.Receive(new(privateState, mark, .5), 20) && k.ReceiveLive(slice, 20) != null &&
            k.Receive(new(state with { Vehicle = "second" }, null, 0), 21) &&
            k.ReceiveLive(slice with { Source = "second", Observations = [] }, 21) != null,
            "Two sensors do not share sequence numbers or grant access to the assigned vehicle.");
        var frozen = k.View(21);
        var storedPeer = Scenario.Read<PeerTelemetry>(Scenario.Write(new { State = privateState, ReceivedUs = 20 }));
        Check.That(frozen.Peers[0].State is { Control: null, LastResult: null } &&
            storedPeer.State == frozen.Peers[0].State,
            "Direct readings and saved peer reports must hide authority and command results.");
        k.SetFeed(new("peer", false, true));
        var newer = state with { Sequence = 3, SampleUs = 30, EnergyUj = 70 };
        Check.That(!k.Receive(new(newer, null, 0), 35) &&
            k.ReceiveLive(slice with { Sequence = 3, SampleUs = 30, Observations = [] }, 35) != null &&
            frozen is { Self: null, Contact: null, Streams.Length: 2, Peers.Length: 2 } &&
            frozen.Streams[0].Slice == slice && frozen.Feeds.Any(f => f.Source == "peer" && f.Telemetry),
            "Revoking one feed must leave another active and a captured input unchanged.");
        var saved = k.View(36);
        var restored = new Knowledge(profile);
        restored.Restore(Scenario.Read<ActorView>(Scenario.Write(saved)), 36);
        Check.That(restored.View(36) == saved && !restored.Receive(new(newer, null, 0), 37) &&
            restored.ReceiveLive(slice, 38) == null && restored.View(38).Streams[0] is
                { Slice.Sequence: 3, ContactReceivedUs: 20, ReceivedUs: 35 } current &&
            current.LastContact == mark && restored.View(38).Peers[0].State == state,
            "A late old portion or current denial cannot erase, refresh or roll back an acquired fact after resume.");
        restored.SetFeed(new("peer"));
        Check.That(!restored.Receive(new(state with { Sequence = 1 }, null, 0), 39) &&
            restored.Receive(new(newer, null, 0), 40) &&
            restored.ReceiveLive(slice with { Sequence = 4 }, 41) == null && restored.View(41).Peers[0].State == newer,
            "Restoring telemetry resumes with newer samples only, independently of live observations.");
    }
}
