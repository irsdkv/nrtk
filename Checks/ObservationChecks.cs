namespace Nrtk;

static class ObservationChecks
{
    public static void Run()
    {
        string Read(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Scenario", file));
        var build = Scenario.Read<Catalog>(Read("catalog.json")).Get("Гранит", 1);
        var scenario = Scenario.Read<Scenario>(Read("pass.json"));
        var actor = scenario.Actors[0] with { CanDrive = false, CanUsePayload = false, Local = true };
        var other = scenario.Actors[1] with { CanDrive = false, CanUsePayload = false, Local = true };
        var station = build.StandaloneSensor(SensorChannel.Visual) with { Camera = new(100, 1, .5, .1) };
        Point origin = new(20, 80), target = new(40, 80);
        Episode Start(Build observer, Build? source = null, ActorProfile? owner = null,
            ActorProfile? opponent = null, EnvironmentProfile? sky = null, bool wall = false, int seed = 1,
            PersonProfile[]? people = null)
        {
            var setup = scenario with
            {
                Seed = seed, DurationUs = 4_000_000, Actors = [owner ?? actor, opponent ?? other],
                Vehicles = [scenario.Vehicles[0] with { BuildId = observer.Id, Start = new(origin, 0) },
                    scenario.Vehicles[1] with { Start = new(target, 0) }],
                Environment = sky ?? new(), People = people ?? [],
                Sites = wall ? [new("wall", SiteKind.Barrier, new(new(30, 80), 2, 4))] : []
            };
            return Episode.Load(Scenario.Write(new Catalog(2, [observer, source ?? build])), Scenario.Write(setup));
        }

        var clear = Start(station).View(actor.Actor);
        var blocked = Start(station, wall: true).View(actor.Actor);
        var dim = station with { Sensors = [new(SensorChannel.Visual, Quality: .2)] };
        var weak = Start(dim).View(actor.Actor);
        long paid = station.Assembly.Battery.CapacityUj - station.Assembly.SampleUj;
        Check.That(clear.Contact is { ErrorM: .5 } mark && mark.Source == actor.Vehicle &&
            mark.Estimate.DistanceTo(target) is > 0 and <= .5 &&
            clear.Self is { Drive: false, HasPayload: false, ErrorM: .1 } self &&
            self.Pose.Position.DistanceTo(origin) is > 0 and <= .1 &&
            blocked.Contact == null && weak.Contact == null && Start(dim, seed: 14).View(actor.Actor).Contact != null &&
            weak.Self?.EnergyUj == paid &&
            blocked.Self?.EnergyUj == paid && self.EnergyUj == paid,
            "A real camera pays once for a clear, obstructed or weak sample. Both positions must be bounded estimates.");

        var fog = new EnvironmentProfile { Weather = [new(0, 1, 0, 2)] };
        var cloud = new EnvironmentProfile { Weather = [new(0, 0, 1, 0)] };
        var night = new EnvironmentProfile { StartSecond = 0 };
        var heat = station with { Sensors = [new(SensorChannel.Heat)] };
        var thermal = Start(heat).View(actor.Actor).Contact;
        foreach (var sky in new[] { night, fog, cloud })
            Check.That(Start(station, sky: sky).View(actor.Actor).Contact == null &&
                Start(heat, sky: sky).View(actor.Actor).Contact == thermal && thermal != null,
                "Night, fog and low clouds affect video only among these two channels.");
        Check.That(Start(heat, build with { Signature = new(HeatMask: 1) }).View(actor.Actor).Contact == null,
            "A fully masked source produces no heat observation.");

        var delayed = Start(station with
        {
            Sensors = [new(SensorChannel.Visual, RangeM: 1e6, Automatic: new(Detect: 0))]
        }, owner: actor with { Local = false, Interpretation = new() },
            sky: new() { Weather = [new(500_000, 1, 0, 2)] });
        Check.That(delayed.View(actor.Actor).Self == null, "A queued reading conveys no knowledge.");
        var resumed = Episode.Resume(delayed.Snapshot());
        delayed.Advance(1);
        var snapshot = delayed.View(actor.Actor);
        Check.That(snapshot is { SelfReceivedUs: 750_000, Contact: null, Observations.Count: 0 },
            "A 128-byte snapshot cannot deliver the queued 128-byte observation and 128-byte raw portion.");
        delayed.Advance(1);
        var first = delayed.View(actor.Actor);
        Check.That(first.Observations is [{ ByOperator: true, Type: null, SampleUs: 0 }] &&
            first.Contact is { SampleUs: 0 } && first.ContactReceivedUs == 1_250_000 &&
            !Scenario.Write(first).Contains(other.Vehicle) && !Scenario.Write(first).Contains("Signals"),
            "After device failure, the operator processes the captured signal, even if visibility changed in transit.");
        string before = delayed.Snapshot();
        Check.That(first == delayed.View(actor.Actor) && before == delayed.Snapshot(),
            "Rereading the same observation cannot consume randomness.");
        delayed.RunToEnd();
        resumed.RunToEnd();
        var last = delayed.View(actor.Actor);
        Check.That(last.Self?.SampleUs > 0 && last.Contact == first.Contact &&
            last.ContactReceivedUs == first.ContactReceivedUs && delayed.Snapshot() == resumed.Snapshot(),
            "Missed readings must not refresh a stale area; in-flight signals survive a save.");

        using var shift = Start(station with
        {
            Sensors = [new(SensorChannel.Visual, RangeM: 1e6, Automatic: new(Detect: 0))]
        }, owner: actor with { Local = false, Human = true, Interpretation = new() },
            people: [new(actor.Actor, actor.Side, true, false, 0, 0) { Rest = [new(500_000, 1_500_000, true)] }]);
        shift.Advance(2);
        Check.That(shift.View(actor.Actor) is { SelfReceivedUs: 1_750_000, Streams: [{ ReceivedUs: 1_250_000 }],
                Contact: null, Observations.Count: 0 },
            "Delivery updates telemetry but a sleeping operator cannot interpret a signal.");
        using var woken = Episode.Resume(shift.Snapshot());
        shift.Advance(.1);
        Check.That(shift.View(actor.Actor).Contact == null, "Waking cannot reinterpret an earlier failure.");
        shift.Advance(.9);
        woken.Advance(1);
        Check.That(shift.View(actor.Actor).Observations is [{ ByOperator: true, SampleUs: 1_000_000 }] &&
            shift.Snapshot() == woken.Snapshot(), "Only a fresh delivery after waking can be interpreted.");

        var knowledge = new Knowledge(actor.Actor, actor.Vehicle);
        var reading = new Reading(snapshot.Self!, first.Contact, 1);
        var unavailable = reading.Self with
        {
            Sequence = 2, SampleUs = 1_000_000, NavigationAvailable = false,
            Pose = default, AltitudeM = null, NavigationUs = null, Camera = false
        };
        Check.That(knowledge.Receive(reading, 750_000) && !knowledge.Receive(reading, 800_000) &&
            !new Knowledge(other.Actor, other.Vehicle).Receive(reading, 800_000) &&
            knowledge.Receive(new(unavailable, null, 0), 1_750_000) && !knowledge.Receive(reading, 2_000_000) &&
            knowledge.View(2_000_000).Self is { NavigationAvailable: false, Camera: false, NavigationUs: 0 } old &&
            old.Pose == snapshot.Self!.Pose,
            "Loss of navigation retains the previous estimate and timestamp; stale or misrouted packets cannot replace it.");

        var radio = station with { Sensors = [new(SensorChannel.Radio, 1e6)] };
        var radar = build with { Sensors = [new(SensorChannel.Radar, 1e6, 1)] };
        var scan = Start(radio, radar);
        Check.That(scan.View(actor.Actor).Observations is [{ Channel: SensorChannel.Radio }] &&
            scan.View(other.Actor).Contact is { AltitudeM: not null } &&
            Start(radio, radar with { Sensors = [new(SensorChannel.Radar, Band: 2)] }).View(actor.Actor).Contact == null,
            "Active ranging measures a silent object and emits only to compatible receivers.");
        // Both transmitters finish before the next sample. Suppress one return
        // channel in the control case: its queued reading must stay silent.
        var far = other with { Local = false };
        var near = far with { Actor = "Лира", Vehicle = "Борей", Feeds = [] };
        var group = scenario with
        {
            Seed = 1, IntervalUs = 500_000, DurationUs = 2_000_000, Actors = [far, near, actor],
            Vehicles = [new(far.Vehicle, build.Id, 1, new(new(95, 74), 0)),
                new(near.Vehicle, build.Id, 1, new(target, 0)), new(actor.Vehicle, radio.Id, 1, new(origin, 0))],
            Goals = [scenario.Goals[0], scenario.Goals[1] with { Vehicles = [far.Vehicle, near.Vehicle] }]
        };
        Episode Bursts(long? cut = null) =>
            Episode.Load(Scenario.Write(new Catalog(2, [radio, build])), Scenario.Write(group), cut);
        var both = Bursts();
        var queued = Bursts(0);
        both.Advance(.5);
        var split = Episode.Resume(both.Snapshot());
        both.Advance(.5);
        split.Advance(.5);
        queued.Advance(1);
        var received = both.View(actor.Actor).Observations;
        Check.That(received is [{ Channel: SensorChannel.Radio, SampleUs: 0 }, { Channel: SensorChannel.Radio, SampleUs: 0 }] &&
            received.Any(o => o.Area?.Estimate.X > 90) && received.Any(o => o.Area?.Estimate.X < 45) &&
            queued.View(actor.Actor).Observations is [{ Area.Estimate.X: < 45 }] &&
            split.Snapshot() == both.Snapshot(),
            "Each actual emitter is sampled once per interval across save/load; queued data cannot emit.");

        var microphone = build.StandaloneSensor(SensorChannel.Sound) with
        {
            Sensors = [new(SensorChannel.Sound, 1e6, 1, BearingOnly: true), new(SensorChannel.Vibration, 1e6, 1)]
        };
        var motion = Start(microphone, opponent: other with { CanDrive = true });
        Check.That(motion.View(actor.Actor).Observations.Count == 0, "A parked machine produces no drive activity.");
        motion.Advance(2);
        Check.That(motion.View(actor.Actor).Observations is
            [{ Channel: SensorChannel.Sound, Area: null, Sector: 0 }, { Channel: SensorChannel.Vibration, Area: not null }],
            "Only actual movement creates noise and ground vibration, with profile-specific localization.");
        try
        {
            (station with { Sensors = [new(SensorChannel.Heat, Quality: 1.5)] }).Validate();
            throw new InvalidOperationException("A bad sensor profile cannot enter a battle.");
        }
        catch (ArgumentException) { }
    }
}
