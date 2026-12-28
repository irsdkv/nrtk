namespace Nrtk;

static class FieldObservationChecks
{
    public static void Run()
    {
        string Read(string name) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Scenario", name));
        var example = Scenario.Read<Scenario>(Read("pass.json"));
        var basis = Scenario.Read<Catalog>(Read("catalog.json")).Get("Гранит", 1);
        var actor = example.Actors[0] with { Local = true, CanDrive = false };
        var other = example.Actors[1] with { Local = true, CanDrive = false, CanUsePayload = false };
        var camera = new SensorProfile(SensorChannel.Visual, 1e6, 1, .5, Automatic: new(Classify: 1));
        var wall = new FieldSite("secret-wall", SiteKind.Rubble, new(new(30, 80), 1, 4));
        var net = new FieldSite("secret-net", SiteKind.Net, new(new(35, 80), 1, 2));
        FieldSite[] sites = [wall, net, new("secret-hazard", SiteKind.Tripwire, new(new(25, 80), 1, 1), new(1, 0))];

        Episode Start(SensorProfile sensor, ActorProfile? owner = null, EnvironmentProfile? sky = null,
            FieldSite[]? obstacles = null)
        {
            var setup = example with
            {
                DurationUs = 3_000_000, Sites = obstacles ?? sites, Environment = sky ?? new(),
                Actors = [owner ?? actor, other],
                Vehicles = [example.Vehicles[0] with { Start = new(new(20, 80), 0) },
                    example.Vehicles[1] with { Start = new(new(40, 80), 0) }]
            };
            var build = basis with { Sensors = [sensor] };
            return Episode.Load(Scenario.Write(new Catalog(2, [build])), Scenario.Write(setup));
        }

        using var local = Start(camera);
        var view = local.View(actor.Actor);
        Check.That(view is { Contact: null, Streams: [{ LastContact: null }], Observations:
                [{ Environmental: true, Part: "camera", Type: "Завал", Area: { Environmental: true } }] } &&
            view.Observations[0].Area is { ErrorM: .5 } area && area.Source == actor.Vehicle &&
            area.Estimate.DistanceTo(wall.Body.Center) is > 0 and <= .5 &&
            !Scenario.Write(view).Contains("secret-") && !view.Knows(area with { Environmental = false }),
            "Detect the actual intervening rubble, without the site ID, the hidden hazard or the covered objects.");
        local.RunToEnd();
        Check.That(local.Machines[0].Charges == basis.Assembly.Charges && local.EventsFor(actor.Actor)
            .Where(e => e.Kind == "decision").All(e => e.Request == null),
            "An armed operator must not fire on an environmental estimate.");

        var night = new EnvironmentProfile { StartSecond = 0 };
        using var dark = Start(camera, sky: night);
        using var distant = Start(camera with { RangeM = 5 });
        using var radar = Start(camera with { Channel = SensorChannel.Radar }, sky: night);
        Check.That(dark.View(actor.Actor).Observations.Count == 0 && distant.View(actor.Actor).Observations.Count == 0 &&
            radar.View(actor.Actor).Observations is [{ Environmental: true, Type: "Завал", Area.AltitudeM: not null }],
            "A dark or distant site provides no video; an active measurement in range still observes the obstacle.");

        var remote = actor with { Local = false, Interpretation = new(), CanUsePayload = false };
        using var denied = Start(camera, remote with { Feeds = [new(actor.Vehicle)] });
        denied.RunToEnd();
        Check.That(denied.View(actor.Actor) is { Self: not null, Observations.Count: 0, Streams.Length: 0 },
            "Telemetry alone never reveals an obstacle or permits remote interpretation.");
        using var delayed = Start(camera with { Automatic = new(Detect: 0) }, remote);
        delayed.Advance(1);
        Check.That(delayed.View(actor.Actor).Observations.Count == 0, "Raw observation is still in transit.");
        using var copy = Episode.Resume(delayed.Snapshot());
        delayed.Advance(1);
        copy.Advance(1);
        var manual = copy.View(actor.Actor);
        Check.That(copy.Snapshot() == delayed.Snapshot() && manual is { Contact: null,
            Streams: [{ ReceivedUs: 1_250_000 }], Observations:
                [{ SampleUs: 0, ByOperator: true, Environmental: true, Type: null, Area.Environmental: true }] },
            "An unclassified area remains environmental through delayed operator interpretation and resume.");

        var recipient = actor with { Actor = "Штаб" };
        var inbox = new Knowledge(recipient);
        var forwarded = manual.Observations.Single().Area!;
        inbox.ReceiveMail(new(1, actor.Actor, [recipient.Actor], delayed.NowUs, 4_000_000, 64,
            new(Text: "Отметка", Forwarded: forwarded)), 2_500_000);
        var restored = new Knowledge(recipient);
        restored.Restore(Scenario.Read<ActorView>(Scenario.Write(inbox.View(3_000_000))), 3_000_000);
        Check.That(restored.View(3_000_000) is { Contact: null, Inbox: [{ Forwarded.Environmental: true }] } mail &&
            mail.Knows(forwarded) && !mail.Knows(forwarded with { Environmental = false }),
            "A forwarded estimate survives without becoming a target or losing its original time and error.");

        var side = wall with { Kind = SiteKind.Barrier, Body = new(new(30, 85), 1, 2) };
        using var mixed = Start(camera, actor with { CanUsePayload = false }, obstacles: [side]);
        var first = mixed.View(actor.Actor);
        Check.That(first.Contact is { Environmental: false } && first.Observations.Any(o => o.Type == "Заслон"),
            "A real contact and an environmental area can coexist.");
        var knowledge = new Knowledge(actor);
        knowledge.ReceiveLive(first.Streams.Single().Slice, 0);
        knowledge.ReceiveLive(local.View(actor.Actor).Streams.Single().Slice, local.NowUs);
        var retained = knowledge.View(local.NowUs);
        Check.That(retained.Contact == first.Contact && retained.ContactReceivedUs == 0 &&
            retained.Observations is [{ Environmental: true }], "A later obstacle cannot replace or refresh a contact.");
        mixed.Fields.Remove(mixed.Fields.ActiveSites.Single());
        mixed.Advance(1);
        Check.That(mixed.View(actor.Actor).Observations is [{ Environmental: false }],
            "A removed site is no longer observable.");

        using var uncovered = Start(camera with { Channel = SensorChannel.Lidar });
        uncovered.Fields.Remove(uncovered.Fields.ActiveSites.First(s => s.Kind == SiteKind.Rubble));
        uncovered.Advance(1);
        Check.That(uncovered.View(actor.Actor).Observations is [{ Type: "Сетка", Environmental: true }],
            "An exposed net becomes detectable without revealing the intervening tripwire.");
    }
}
