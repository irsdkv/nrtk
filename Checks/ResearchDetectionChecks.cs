using System.Text;
using System.Text.Json.Nodes;

namespace Nrtk;

static class ResearchDetectionChecks
{
    public static void Run()
    {
        string Read(string name) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Scenario", name));
        var setup = Scenario.Read<Scenario>(Read("pass.json"));
        var build = Scenario.Read<Catalog>(Read("catalog.json")).Get("Гранит", 1);
        var sensor = build.StandaloneSensor(SensorChannel.Visual) with
        {
            Camera = new(double.MaxValue, 1, 100, .1),
            Sensors = [new(SensorChannel.Visual, Automatic: new(1, 0, 0))]
        };
        var blind = build with { Sensors = [new(SensorChannel.Visual, Automatic: new(0))] };
        var observer = setup.Actors[0] with
        {
            CanDrive = false, CanUsePayload = false, Local = true,
            Feeds = [new(setup.Actors[0].Vehicle, Live: true)]
        };
        var other = setup.Actors[1] with { CanDrive = false, CanUsePayload = false, Local = true };
        var scenario = setup with
        {
            Seed = 1, IntervalUs = 500_000, DurationUs = 4_000_000, PlayerSide = null,
            Actors = [observer, other],
            Vehicles = [setup.Vehicles[0] with { BuildId = sensor.Id, Start = new(new(20, 80), 0) },
                setup.Vehicles[1] with { Start = new(new(40, 80), 0) }],
            Environment = new() { Weather = [new(500_000, 1, 0, 2)] }
        };
        Episode Start(Scenario? plan = null, Build? device = null) => Episode.Load(
            Scenario.Write(new Catalog(2, [device ?? sensor, blind])), Scenario.Write(plan ?? scenario));

        using var run = Start();
        var detected = run.ResearchDetection(other.Vehicle);
        Check.That(detected is { CoverageSinceUs: 0, CompleteHistory: true, Fresh: true,
                Last: { SampleUs: 0, ProcessedUs: 0, ByOperator: false, TypeKnown: false, AreaKnown: false, BearingKnown: false } } &&
            run.View(observer.Actor).Observations is [{ Area: null, Type: null, Sector: null }] &&
            run.ResearchDetection(observer.Vehicle) is { Last: null, CoverageSinceUs: 0 },
            "Successful signal-only processing detects the actual opposing vehicle, even without a public type or location.");
        run.Paused = true;
        run.Advance(20);
        Check.That(run.ResearchDetection(other.Vehicle) == detected && run.NowUs == 0,
            "Paused wall time and researcher reads cannot age or resample a detection.");
        run.Paused = false;
        run.Advance(1);
        Check.That(run.ResearchDetection(other.Vehicle) is { Fresh: false, Last.SampleUs: 0 },
            "A missed next sample makes the prior success historical; processing age cannot imply continuous visibility.");
        using var restored = Episode.Resume(run.Snapshot());
        Check.That(restored.ResearchDetection(other.Vehicle) == run.ResearchDetection(other.Vehicle) &&
            restored.Snapshot() == run.Snapshot(), "Save/load preserves exact evidence and its historical age.");

        var legacy = JsonNode.Parse(run.Snapshot())!.AsObject();
        legacy.Remove("Detection");
        using var old = Episode.Resume(legacy.ToJsonString());
        Check.That(old.ResearchDetection(other.Vehicle) is
                { CoverageSinceUs: 1_000_000, CompleteHistory: false, Last: null, Fresh: false },
            "Legacy archives report an unavailable prefix, never infer a negative from an identity-free old contact.");
        run.RunToEnd();
        restored.RunToEnd();
        Check.That(run.Snapshot() == restored.Snapshot(), "Detection metadata preserves deterministic continuation.");

        var allClear = scenario with { Environment = new() };
        using var player = Start(allClear with { PlayerSide = observer.Side });
        using var researcher = Start(allClear);
        try { _ = player.ResearchDetection(other.Vehicle); throw new Exception("Opponent detection escaped researcher access."); }
        catch (InvalidOperationException) { }
        player.Advance(1);
        researcher.Advance(1);
        var latest = researcher.ResearchDetection(other.Vehicle);
        var late = new Signal(SensorChannel.Visual, 0, 1, "Источник", default, default, 1, false, false)
        { TargetVehicle = other.Vehicle };
        var reportOnly = new Observation(SensorChannel.Visual, 0, true, null, null, null, 0);
        researcher.RecordResearchDetection(observer.Vehicle, late, reportOnly);
        researcher.RecordResearchDetection(observer.Vehicle, late with { TargetVehicle = observer.Vehicle }, reportOnly);
        researcher.RecordResearchDetection(observer.Vehicle, late with { Environmental = true }, reportOnly);
        Check.That(latest is { Last.SampleUs: 1_000_000 } && researcher.ResearchDetection(other.Vehicle) == latest &&
            researcher.ResearchDetection(observer.Vehicle).Last == null,
            "Delayed old interpretation cannot roll back or refresh a newer sample; own or environmental signals cannot spot a machine.");
        Check.That(player.View(observer.Actor) == researcher.View(observer.Actor) &&
            player.View(other.Actor) == researcher.View(other.Actor) &&
            player.EventsFor(observer.Actor).SequenceEqual(researcher.EventsFor(observer.Actor)) &&
            player.EventsFor(other.Actor).SequenceEqual(researcher.EventsFor(other.Actor)),
            "Research evidence changes neither player views, known contacts, decisions nor their event history.");
        using var report = new MemoryStream();
        player.WriteReport(report);
        string exported = Encoding.UTF8.GetString(report.ToArray());
        Check.That(!exported.Contains("TargetVehicle") && !exported.Contains("Detection") &&
            !player.Snapshot().Contains("TargetVehicle") &&
            !Scenario.Write(researcher.View(observer.Actor)).Contains(other.Vehicle) &&
            !Scenario.Write(researcher.EventsFor(observer.Actor)).Contains(other.Vehicle),
            "Target provenance never enters actor inputs, visible event slices or player exports.");

        Delayed(Start, scenario, sensor, observer, other);
        Identity(Start, allClear, observer, other);
        AcceptedInterpretationOnly();
    }

    private static void Delayed(Func<Scenario?, Build?, Episode> start, Scenario scenario, Build sensor,
        ActorProfile observer, ActorProfile other)
    {
        var operatorSensor = sensor with { Sensors = [new(SensorChannel.Visual, Automatic: new(0))] };
        var plan = scenario with
        {
            Actors = [observer with { Local = false, Interpretation = new(1, 0, 0) }, other]
        };
        using var delayed = start(plan, operatorSensor);
        Check.That(delayed.ResearchDetection(other.Vehicle).Last == null,
            "Available raw data and a failed automatic branch do not count as detection.");
        using var resumed = Episode.Resume(delayed.Snapshot());
        var legacy = JsonNode.Parse(delayed.Snapshot())!.AsObject();
        legacy.Remove("Detection");
        using var old = Episode.Resume(legacy.ToJsonString());
        using var oldAgain = Episode.Resume(old.Snapshot());
        Check.That(old.ResearchDetection(other.Vehicle) is { CoverageSinceUs: 0, CompleteHistory: false } &&
            oldAgain.ResearchDetection(other.Vehicle).CompleteHistory == false,
            "A legacy checkpoint at time zero still has incomplete provenance, including raw already in flight.");
        using var playerRaw = start(plan with { PlayerSide = observer.Side }, operatorSensor);
        Check.That(!playerRaw.Snapshot().Contains("TargetVehicle"),
            "Even in-flight private raw portions in a player archive retain no world target identity.");
        delayed.Advance(1.5);
        resumed.Advance(1.5);
        Check.That(delayed.ResearchDetection(other.Vehicle) is { Fresh: false,
                Last: { SampleUs: 0, ProcessedUs: 1_250_000, ByOperator: true } } &&
            delayed.ResearchDetection(other.Vehicle) == resumed.ResearchDetection(other.Vehicle),
            "Only successful interpretation of delivered raw detects a source; delayed delivery keeps the original sample age.");
        using var expired = start(plan with { Live = new(LifetimeUs: 1_000_000) }, operatorSensor);
        expired.Advance(1.5);
        Check.That(expired.ResearchDetection(other.Vehicle).Last == null,
            "Expired raw portions cannot produce a researcher detection.");
    }

    private static void Identity(Func<Scenario?, Build?, Episode> start, Scenario scenario,
        ActorProfile observer, ActorProfile other)
    {
        // An opaque barrier blocks one real source. The other source is the same
        // model and close enough for the public uncertainty areas to overlap.
        string visible = "Соседняя машина";
        var plan = scenario with
        {
            Actors = [observer, other, other with { Actor = "Соседний актор", Vehicle = visible }],
            Vehicles = [.. scenario.Vehicles,
                scenario.Vehicles[1] with { Vehicle = visible, Start = new(new(40, 95), 0) }],
            Goals = [scenario.Goals[0], scenario.Goals[1] with { Vehicles = [other.Vehicle, visible] }],
            Sites = [new("Преграда", SiteKind.Barrier, new(new(30, 80), 2, 4))]
        };
        using var run = start(plan, null);
        Check.That(run.ResearchDetection(other.Vehicle).Last == null &&
            run.ResearchDetection(visible) is { Fresh: true, Last.SampleUs: 0 },
            "A nearby same-type source cannot mark the occluded vehicle: identity comes from the actual producing signal.");
    }

    private static void AcceptedInterpretationOnly()
    {
        var profile = new ActorProfile("A", "observer", "machine", default, false, false, 100, true)
        {
            Feeds = [new("machine", Live: true)], Interpretation = new()
        };
        var knowledge = new Knowledge(profile);
        var raw = new Signal(SensorChannel.Visual, 0, 1, "Источник", default, default, 1, false, false)
        { TargetVehicle = "opponent" };
        int processed = 0;
        var slice = new ObservationSlice("machine", 2, 0, []);
        void Detected(Signal signal, Observation report) => processed++;
        Check.That(knowledge.ReceiveLive(slice, 10, [raw], profile.Interpretation, new(1), Detected) != null && processed == 1 &&
            knowledge.ReceiveLive(slice with { Sequence = 1 }, 20, [raw], profile.Interpretation, new(1), Detected) == null &&
            knowledge.ReceiveLive(slice, 20, [raw], profile.Interpretation, new(1), Detected) == null && processed == 1,
            "Late or duplicate observation portions cannot produce an extra detection or interpretation attempt.");
        knowledge.SetFeed(new("machine", Live: false));
        Check.That(knowledge.ReceiveLive(slice with { Sequence = 3 }, 30, [raw], profile.Interpretation, new(1), Detected) == null &&
            processed == 1, "Revoked raw access cannot create a detection.");
    }
}
