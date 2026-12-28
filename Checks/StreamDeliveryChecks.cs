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
            Actors = [actor with { Feeds = [new(actor.Vehicle, Live: true)] }, setup.Actors[1] with { Feeds = [] }],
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
        Check.That(expired.View(id) is { SelfReceivedUs: 750_000, Streams.Length: 0, Contact: null, Observations.Count: 0 } && !expired.Events.Any(e => e.Live != null) &&
            map.SelfReceivedUs == 750_000 &&
            map.Streams is [{ ReceivedUs: 1_000_000, Slice.Sequence: 1, LastContact: not null }] &&
            map.Streams[0].LastContact == map.Contact && !Scenario.Write(map).Contains(setup.Actors[1].Vehicle),
            "Only the live portion strictly before its deadline arrives, preserving the estimate without target ID.");
        battle.Advance(.5);
        Check.That(battle.EventsFor(id).Single(e => e.Kind == "decision").Input == input &&
            input.Self == null && input.Streams.IsEmpty,
            "A live map change within a decision interval must not change that decision's input.");

        // The second snapshot and portion are now both in flight.
        using var revoked = Episode.Resume(battle.Snapshot());
        revoked.SetFeed(id, new(actor.Vehicle, true, false));
        revoked.RunToEnd();
        var stale = revoked.View(id);
        Check.That(stale.Self?.Sequence == 3 && stale.Contact == map.Contact &&
            stale.ContactReceivedUs == map.ContactReceivedUs && stale.Observations.SequenceEqual(map.Observations) &&
            revoked.EventsFor(id).Single(e => e.Live != null).Live == map.Streams[0].Slice,
            "Withdrawing access in flight preserves the first receipt and prevents a second.");
        battle.SetFeed(id, new(actor.Vehicle, false, true));
        var resumed = Episode.Resume(battle.Snapshot());
        resumed.RunToEnd();
        battle.RunToEnd();
        // With telemetry revoked the third live portion no longer waits behind its snapshot.
        var last = resumed.View(id);
        Check.That(last.Self == map.Self && last.SelfReceivedUs == map.SelfReceivedUs &&
            last.Streams is [{ Slice.Sequence: 3, ReceivedUs: 2_750_000 }] &&
            last.ContactReceivedUs == 2_750_000 && last.Contact?.SampleUs == 2_000_000 &&
            resumed.Snapshot() == battle.Snapshot(),
            "Revocation at final issuance must survive resume while the other feed keeps updating.");
        using var saved = Episode.Resume(resumed.Snapshot());
        var received = saved.EventsFor(id).Where(e => e.Live != null).ToArray();
        Check.That(received is [{ TimeUs: 1_000_000 }, { TimeUs: 2_000_000, Live.Sequence: 2 }, { TimeUs: 2_750_000 }] &&
            received[0].Live == map.Streams[0].Slice && received[2].Live == last.Streams[0].Slice &&
            saved.Events.Where(e => e.Live != null).Select(e => e.Live).SequenceEqual(received.Select(e => e.Live)) &&
            !saved.EventsFor(setup.Actors[1].Actor).Any(e => e.Live != null),
            "Keep both accepted portions between decisions, including the one overwritten before the save.");
        IndependentFeeds(setup, build);
        ControlPrivacy(setup, build);
    }

    private static void IndependentFeeds(Scenario setup, Build build)
    {
        var actor = setup.Actors[0] with { CanDrive = false, Interpretation = new() };
        foreach (bool local in new[] { false, true })
        {
            Episode Start(Feed feed) => Episode.Load(Scenario.Write(new Catalog(2, [build])),
                Scenario.Write(setup with
                {
                    Actors = [actor with { Local = local, Feeds = [feed] }, setup.Actors[1]],
                    Live = new(RawBytes: 64)
                }));
            using var denied = Start(new(actor.Vehicle, true, false));
            denied.RunToEnd();
            Check.That(denied.View(actor.Actor) is { Self: not null, Observations.Count: 0, Contact: null, Streams.Length: 0 } &&
                denied.EventsFor(actor.Actor).Where(e => e.Kind == "decision").All(e =>
                    e.Request == null && e.Input is { Contact: null, Observations.Count: 0 }),
                "Primary telemetry alone cannot reveal detections, interpret raw signals or trigger a payload order.");

            using var live = Start(new(actor.Vehicle, false, true));
            live.Advance(1.5);
            using var saved = Episode.Resume(live.Snapshot());
            var view = live.View(actor.Actor);
            Check.That(view.Self == null && view.Contact != null && view == saved.View(actor.Actor) &&
                view.Observations is [{ ByOperator: false, Part: "camera" }, { ByOperator: true, Part: "camera" }] &&
                view.Observations[0].Measurement == view.Observations[1].Measurement &&
                view.ContactReceivedUs == (local ? 1_000_000 : 875_000),
                "A live-only receiver can interpret the same capture, paying for the raw portion only over the link.");
        }
    }

    private static void ControlPrivacy(Scenario setup, Build build)
    {
        var local = setup.Actors[0] with { Local = true, Feeds = [] };
        var reader = local with { Actor = "reader", Vehicle = "remote", Local = false,
            Feeds = [new(local.Vehicle)] };
        var trial = setup with
        {
            IntervalUs = 1_000_000, DurationUs = 4_000_000,
            Actors = [local, setup.Actors[1] with { Local = true }, reader],
            Vehicles = [.. setup.Vehicles, new(reader.Vehicle, build.Id, 1, new(new(20, 90), 0))],
            Goals = [setup.Goals[0] with { Vehicles = [local.Vehicle] }, setup.Goals[1]],
            Resources = [new("radio", 512)],
            Links = [new("own", reader.Vehicle, reader.Actor, ["radio"], 512, 0),
                new("peer", local.Vehicle, reader.Actor, ["radio"], 512, 0)]
        };
        var battle = Episode.Load(Scenario.Write(new Catalog(2, [build])), Scenario.Write(trial));
        battle.Advance(1);
        battle.SetControl(local.Vehicle, FunctionKind.Drive, false);
        battle.SetControl(reader.Vehicle, FunctionKind.Drive, false);
        battle.Advance(2);
        var view = battle.View(reader.Actor);
        Check.That(battle.View(local.Actor).Self is { Control.Drive: { Number: 2, Active: false }, LastResult: not null } &&
            view.Self?.Control?.Drive == new ControlGrant(2, false),
            "Local and remote operators both receive the sampled assignment of their own machine.");
        Check.That(view.Peers is [{ State: { SampleUs: 2_000_000, Control: null, LastResult: null } }],
            "A shared reading cannot assert an initial assignment or reveal a private command result.");
        battle.SetFeed(reader.Actor, new(local.Vehicle, false));
        var resumed = Episode.Resume(battle.Snapshot());
        resumed.RunToEnd();
        Check.That(resumed.View(reader.Actor).Peers.Single() == view.Peers.Single(),
            "Revocation while the next sample is in flight retains exactly the public fields across resume.");
    }
}
