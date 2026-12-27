namespace Nrtk;

static class StreamDeliveryChecks
{
    public static void Run()
    {
        string Read(string name) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Scenario", name));
        var setup = Scenario.Read<Scenario>(Read("pass.json"));
        var actor = setup.Actors[0];
        string id = actor.Actor;
        var build = Scenario.Read<Catalog>(Read("catalog.json")).Get("Гранит", 1) with
        {
            Sensors = [new(SensorChannel.Visual, 1e6, 1)]
        };
        setup = setup with
        {
            Seed = 1, IntervalUs = 1_500_000, DurationUs = 3_000_000,
            Actors = [actor with { Feeds = [new(actor.Vehicle, Live: true)] }, setup.Actors[1]],
            Vehicles = [setup.Vehicles[0] with { Start = new(new(20, 80), 0) },
                setup.Vehicles[1] with { Start = new(new(40, 80), 0) }]
        };
        Episode Start(long lifetime) => Episode.Load(Scenario.Write(new Catalog(2, [build])),
            Scenario.Write(setup with { Live = new(128, lifetime) }));

        // Each 128-byte transmission takes 250 ms. The second then incurs 500 ms latency.
        var expired = Start(1_000_000);
        var battle = Start(1_000_001);
        var input = battle.View(id);
        expired.Advance(1);
        battle.Advance(1);
        var map = battle.View(id);
        Check.That(expired.View(id).Streams.IsEmpty && map.SelfReceivedUs == 750_000 &&
            map.Streams is [{ ReceivedUs: 1_000_000, Slice.Sequence: 1, LastContact: not null }] &&
            map.Streams[0].LastContact == map.Contact && !Scenario.Write(map).Contains(setup.Actors[1].Vehicle),
            "Only the live portion strictly before its deadline arrives, preserving the estimate without target ID.");
        battle.Advance(.5);
        Check.That(battle.EventsFor(id).Single(e => e.Kind == "decision").Input == input &&
            input.Self == null && input.Streams.IsEmpty,
            "A live map change within a decision interval must not change that decision's input.");

        // The second snapshot and portion are now both in flight.
        battle.SetFeed(id, new(actor.Vehicle, false, true));
        var resumed = Episode.Resume(battle.Snapshot());
        resumed.RunToEnd();
        battle.RunToEnd();
        // With telemetry revoked the third live portion no longer waits behind its snapshot.
        var last = resumed.View(id);
        Check.That(last.Self == map.Self && last.SelfReceivedUs == map.SelfReceivedUs &&
            last.Streams is [{ Slice.Sequence: 3, ReceivedUs: 2_750_000 }] &&
            resumed.Snapshot() == battle.Snapshot(),
            "Revocation at final issuance must survive resume while the other feed keeps updating.");
    }
}
