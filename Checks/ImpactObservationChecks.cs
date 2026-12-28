using System.Text.Json.Nodes;

namespace Nrtk;

static class ImpactObservationChecks
{
    public static void Run()
    {
        string Read(string name) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Scenario", name));
        var pass = Scenario.Read<Scenario>(Read("pass.json"));
        var catalog = Scenario.Read<Catalog>(Read("catalog.json"));
        var basis = catalog.Get("Гранит", 1);
        var actor = pass.Actors[0] with { Local = true, CanDrive = false, CanUsePayload = false };
        var other = pass.Actors[1] with { Local = true, CanDrive = false, CanUsePayload = false };
        string id = actor.Actor, vehicle = actor.Vehicle;
        const string depot = "Склад";
        Point point = new(40, 80);
        var sound = new SensorProfile(SensorChannel.Sound, 1e6, 1, .1, Automatic: new(Classify: 1));
        var mic = basis with { Id = "Приёмник", Sensors = [sound, sound with { Channel = SensorChannel.Vibration }] };
        var hit = new ExternalImpact(depot, 250_000, point, 2, .1, 1);
        var setup = pass with
        {
            DurationUs = 5_000_000, IntervalUs = 500_000, Actors = [actor, other],
            Vehicles = [new(vehicle, mic.Id, 1, new(new(20, 80), 0)), new(other.Vehicle, basis.Id, 1, new(point, 0))],
            Boards = [new(actor.Side, depot, [], [])],
            Terminals = [new(vehicle, vehicle, "radio", 4096, Addresses: [vehicle, id, depot]),
                new(other.Vehicle, other.Vehicle, "radio", 4096, Addresses: [other.Vehicle, other.Actor])],
            Impacts = [hit]
        };
        Episode Start(Scenario s, Build? listener = null) =>
            Episode.Load(Scenario.Write(new Catalog(2, [listener ?? mic, basis])), Scenario.Write(s));
        using var run = Start(setup);
        run.Advance(.5);
        Check.That(run.Events.Count(e => e.Kind == "effect.hit") > 1 && run.View(id).Observations.IsEmpty,
            "A multi-part impact between samples must wait for the next observation.");
        using var resumed = Episode.Resume(run.Snapshot());
        run.Advance(.5);
        resumed.Advance(.5);
        var view = run.View(id);
        Check.That(run.Snapshot() == resumed.Snapshot() && view.Contact == null &&
            view.Streams is [{ ReceivedUs: 1_000_000, Slice.SampleUs: 1_000_000 }] && view.Observations.Count == 2 &&
            view.Observations.Select(o => o.Channel).Distinct().Count() == 2 &&
            view.Observations.All(o => o is { Environmental: true, Type: "Удар", SampleUs: 250_000,
                Part: "camera", Area.Environmental: true } && o.Area.Estimate.DistanceTo(point) <= .1) &&
            !Scenario.Write(view.Observations).Contains(other.Vehicle),
            "Each paid channel sees one original pulse, never a target identity, even through a save.");
        using var missed = Start(setup with { Impacts = [hit with { Chance = 0 }, hit with { Center = new(30, 80) }] });
        missed.Advance(1);
        Check.That(missed.View(id).Observations.IsEmpty && missed.Machines[0].EnergyUj == run.Machines[0].EnergyUj,
            "Misses and empty locations stay quiet; recording an impact costs no extra sample.");
        run.Advance(1);
        Check.That(run.View(id).Observations.IsEmpty, "A brief impact never repeats.");

        using var denied = Start(setup with { Actors = [actor with { Feeds = [new(vehicle)] }, other] });
        denied.Advance(1);
        Check.That(denied.View(id) is { Self: not null, Streams.Length: 0, Observations.Count: 0 },
            "No implicit impact delivery through telemetry.");
        var manual = actor with { Local = false, Interpretation = new(Classify: 1) };
        var remoteSetup = setup with
        {
            Actors = [manual, other],
            Terminals = [setup.Terminals[0] with { Addresses = [vehicle, depot] }, setup.Terminals[1],
                new(id, "", "", 4096, Addresses: [id], Station: new(new(24, 82, 1), actor.Side, new()))],
            Resources = [new("link", 512)], Links = [new("live", vehicle, id, ["link"], 512, 500_000)]
        };
        using var remote = Start(remoteSetup, mic with { Sensors = [sound with { Automatic = new(Detect: 0) }] });
        remote.Advance(2);
        Check.That(remote.View(id).Observations.IsEmpty, "The operator cannot interpret raw data in transit.");
        using var queued = Episode.Resume(remote.Snapshot());
        queued.Advance(.5);
        Check.That(queued.View(id) is { Contact: null, Streams: [{ ReceivedUs: 2_250_000 }],
            Observations: [{ ByOperator: true, Environmental: true, Type: "Удар", SampleUs: 250_000 }] },
            "Only the delivered live sample can produce a remote interpretation.");

        var off = actor with { Directive = new("Выключи датчик camera") };
        using var switched = Start(setup with
        {
            Actors = [off, other], Functions = [new(vehicle, FunctionKind.Camera, id)],
            Permissions = [new(new(id, PermissionKind.Candidate, vehicle, FunctionKind.Camera))],
            Impacts = [hit, hit with { AtUs = 1_250_000 }, hit with { AtUs = 2_250_000 }]
        });
        switched.Advance(1);
        Check.That(switched.View(id) is { Self.Camera: false, Observations.Count: 0 },
            "Disabling the receiver before sampling discards the unpaid pulse.");
        switched.SetDirective(id, new("Включи датчик camera"));
        switched.Advance(1);
        Check.That(switched.View(id) is { Self.Camera: true, Observations.Count: 0 },
            "A disabled receiver cannot record an event for later activation.");
        switched.Advance(1);
        Check.That(switched.View(id).Observations is [{ SampleUs: 2_250_000 }, { SampleUs: 2_250_000 }],
            "Fresh impacts are sensed after reactivation.");

        const string spare = "Смена";
        using var swap = Start(setup with
        {
            IntervalUs = 250_000,
            Impacts = [hit with { AtUs = 3_250_000 }, hit with { AtUs = 4_250_000 }],
            Permissions = [new(new(id, PermissionKind.IssueStock, depot, Scope: spare))],
            People = [new("Мастер", actor.Side, false, true, 1, 1)],
            WorkSites = [new("Пост", actor.Side, 1)],
            WorkOrders = [new("Обмен", "Пост", vehicle, "camera", WorkKind.Replace, 1_000_000, spare)],
            Stock = [new(spare, depot, spare, StockKind.Module, Spare: new(spare, WorkOrder.Model(mic, "camera"), 9))],
            SupplyRoutes = [new(depot, vehicle, true, 1, 750_000, 1_000_000)],
            Deliveries = [new(0, id, new("1", depot, spare, vehicle))]
        });
        swap.Advance(3.25);
        var saved = swap.Snapshot();
        var stale = JsonNode.Parse(saved)!;
        var pending = stale["Units"]![0]!["Impacts"]!.AsArray();
        Check.That(pending.Count == 2, "Both old receiver channels saw the pulse before the exchange.");
        pending[0]!["SampleUs"] = 2_250_000;
        try
        {
            using var invalid = Episode.Resume(stale.ToJsonString());
            throw new Exception("An impact older than the previous sample survived restoration.");
        }
        catch (InvalidDataException) { }
        using var replaced = Episode.Resume(saved);
        replaced.Advance(.75);
        Check.That(replaced.PartState(vehicle, "camera").Serial == spare &&
            replaced.Events.Single(e => e.Kind == "work-end").TimeUs == 3_500_000 &&
            replaced.View(id).Observations.IsEmpty, "A replacement cannot inherit the previous sensor's capture.");
        replaced.Advance(1);
        Check.That(replaced.View(id).Observations is [{ SampleUs: 4_250_000 }, { SampleUs: 4_250_000 }],
            "Only events after the exchange reach the new module.");

        var hazard = new FieldSite("Скрыто", SiteKind.Tripwire, new(point, 1, 1), new(1, 0));
        using var damage = Start(setup with { Impacts = [], Sites = [hazard] });
        using var silent = Start(setup with { Impacts = [], Sites = [hazard with { Hazard = new(0, 1_000) }] });
        Check.That(damage.Events.Any(e => e.Kind == "hazard") && silent.Events.Any(e => e.Kind == "hazard") &&
            damage.View(id).Observations is [{ Type: "Удар", Environmental: true }, { Type: "Удар", Environmental: true }] &&
            !Scenario.Write(damage.View(id).Observations).Contains(hazard.Id) && silent.View(id).Observations.IsEmpty,
            "Only a damaging trigger makes an impact, without identifying the hazard.");

        var rig = catalog.Get("Гранит", 2) with { Id = mic.Id, Version = 1, Sensors = mic.Sensors };
        using var outage = Start(setup, rig);
        outage.Advance(.5);
        outage.SetExternalPower(vehicle, false);
        outage.Advance(1);
        outage.SetExternalPower(vehicle, true);
        outage.Advance(.5);
        Check.That(outage.View(id) is { Self.Camera: true, Observations.Count: 0 } &&
            outage.EventsFor(id).All(e => e.Live == null || e.Live.Observations.IsEmpty),
            "A missed payment cannot be recovered by powering the device later.");

        using var brief = Start(setup with { IntervalUs = 250_000 }, rig);
        brief.Advance(.5);
        brief.SetExternalPower(vehicle, false);
        brief.Advance(.25);
        brief.SetExternalPower(vehicle, true);
        brief.Advance(.25);
        Check.That(brief.View(id) is { Self.Camera: true, Observations.Count: 0 },
            "Even a power interruption entirely between two samples discards the pending signal.");

        using var drop = Start(setup with { Impacts = [] }, rig);
        Check.That(drop.RequestMechanical(vehicle, new("box", MechanicalAction.Release)) == null, "Release the cargo.");
        drop.RunToEnd();
        var contact = drop.Events.Single(e => e.Kind == "contact");
        Check.That(drop.EventsFor(id).Where(e => e.Live != null).SelectMany(e => e.Live!.Observations)
            .Count(o => o.Environmental && o.SampleUs == contact.TimeUs) == 2,
            "The real landing emits once per channel without repeating during rest.");
    }
}
