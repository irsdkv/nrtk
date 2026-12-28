namespace Nrtk;

static class MachineryObservationChecks
{
    public static void Run()
    {
        string Read(string name) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Scenario", name));
        var example = Scenario.Read<Scenario>(Read("pass.json"));
        var catalog = Scenario.Read<Catalog>(Read("catalog.json"));
        var basis = catalog.Get("Гранит", 1);
        var rig = catalog.Get("Гранит", 2);
        var actor = example.Actors[0] with { Local = true, CanDrive = false, CanUsePayload = false };
        var operatorB = example.Actors[1] with { Local = true, CanDrive = false, CanUsePayload = false };
        var sound = new SensorProfile(SensorChannel.Sound, 1e6, 1, .05, Automatic: new(Classify: 1));
        var receiver = basis.StandaloneSensor(SensorChannel.Sound) with
        {
            Sensors = [sound, sound with { Channel = SensorChannel.Vibration }]
        };
        Episode Start(Build source, ActorProfile? listener = null, PartCondition[]? conditions = null,
            bool work = false)
        {
            var setup = example with
            {
                DurationUs = 5_000_000,
                Vehicles = [new(actor.Vehicle, receiver.Id, 1, new(new(20, 80), 0)),
                    new(operatorB.Vehicle, source.Id, source.Version, new(new(40, 80), Math.PI / 2))
                        { Conditions = conditions ?? [] }],
                Actors = [listener ?? actor, work ? operatorB with
                    { CanUsePayload = true, FieldTarget = new(43, 80, 1) } : operatorB],
                Sites = work ? [new("site", SiteKind.Rubble, new(new(43, 80), 1, 2))] : []
            };
            return Episode.Load(Scenario.Write(new Catalog(2, [receiver, source])), Scenario.Write(setup));
        }
        bool Pair(ActorView view, string kind, Point position) => view.Observations.Count == 2 &&
            view.Observations.Select(o => o.Channel).Distinct().Count() == 2 &&
            view.Observations.All(o => o.Type == kind && o.Part == "camera" && o.Area is { } area &&
                area.Source == actor.Vehicle && area.Estimate.DistanceTo(position) <= area.ErrorM);

        string vehicle = operatorB.Vehicle;
        using var idle = Start(basis);
        using var generator = Start(rig);
        var initial = generator.View(actor.Actor);
        Check.That(idle.View(actor.Actor).Observations.IsEmpty &&
            Pair(initial, "Работа генератора", new(36.6, 80)) &&
            !Scenario.Write(initial).Contains(vehicle) && !Scenario.Write(initial).Contains("generator") &&
            initial.Self!.EnergyUj == receiver.Assembly.Battery.CapacityUj - receiver.Assembly.SampleUj,
            "Only the running, connected generator supplies an estimate at its own pose. One physical sample is paid.");
        generator.SetExternalPower(vehicle, false);
        generator.Advance(1);
        var stopped = generator.View(actor.Actor);
        Check.That(stopped.Observations.IsEmpty && stopped.Contact == initial.Contact && stopped.ContactReceivedUs == 0,
            "Stopping generation ends both emissions without refreshing or erasing the last known estimate.");

        using var silent = Start(rig with { Signature = new(Sound: 0, Vibration: 0) });
        using var exhausted = Start(rig, conditions: [new("generator", FuelMl: 0)]);
        using var denied = Start(rig, actor with { Feeds = [new(actor.Vehicle)] });
        Check.That(silent.View(actor.Actor).Observations.IsEmpty && exhausted.View(actor.Actor).Observations.IsEmpty &&
            denied.View(actor.Actor) is { Self: not null, Streams.Length: 0, Contact: null },
            "Configured silence, exhaustion and telemetry-only access all prevent delivery of a position.");

        var raised = rig.Design with { Parts = [.. rig.Design.Parts.Select(p =>
            p.Id == "generator" ? p with { Local = p.Local with { Z = 2 } } : p)] };
        using var above = Start(rig with { Design = raised });
        using var lastFuel = Start(rig, conditions: [new("generator", FuelMl: .01m)]);
        lastFuel.Advance(1);
        Check.That(above.View(actor.Actor).Observations is [{ Channel: SensorChannel.Sound }] &&
            lastFuel.View(actor.Actor) is { Contact.SampleUs: 0, Observations.Count: 0 } &&
            lastFuel.Inspect(vehicle).Sources.Single(s => s.Id == "generator").FuelMl == 0,
            "A suspended generator does not transmit through the ground. An emptied one stops by the next sample.");

        using var remote = Start(rig, actor with { Local = false });
        remote.SetExternalPower(vehicle, false);
        using var saved = Episode.Resume(remote.Snapshot());
        remote.Advance(1);
        saved.Advance(1);
        Check.That(remote.Snapshot() == saved.Snapshot() && Pair(saved.View(actor.Actor), "Работа генератора", new(36.6, 80)) &&
            saved.View(actor.Actor) is { Contact.SampleUs: 0, ContactReceivedUs: 1_000_000 },
            "A delayed sample captured before shutdown is delivered once with its original time and location.");

        var joint = new MechanicalCommand("joint", MechanicalAction.Move, 2);
        using var stalled = Start(rig, conditions: [new("battery", EnergyUj: 0), new("generator", FuelMl: 0)]);
        Check.That(stalled.RequestMechanical(vehicle, joint) == null && generator.RequestMechanical(vehicle, joint) == null,
            "Admit both operations before checking actual power.");
        stalled.Advance(1);
        generator.Advance(1);
        Check.That(stalled.Inspect(vehicle).MechanicalWaiting && stalled.View(actor.Actor).Observations.IsEmpty &&
            Pair(generator.View(actor.Actor), "Работа механизма", new(40.86, 80)),
            "A suspended request stays silent. A turning joint emits at the actual mount.");
        generator.Advance(1);
        Check.That(generator.View(actor.Actor).Observations.IsEmpty,
            "A completed operation no longer emits, even on its completion boundary.");

        using var lowering = Start(rig);
        lowering.SetExternalPower(vehicle, false);
        Check.That(lowering.RequestMechanical(vehicle, new("box", MechanicalAction.Place)) == null,
            "The winch must accept the placement.");
        lowering.Advance(1);
        Check.That(Pair(lowering.View(actor.Actor), "Работа механизма", new(39.05, 80)),
            "Lowering a load creates one source at the winch, not on the load.");

        var tool = basis with
        {
            Effect = new(new("Работа", 3_000_000, 3_000_000, 1), new("Цикл", 1, 1), new(0, 0, WorkReachM: 4)),
            Design = basis.Design with { Connections = [.. basis.Design.Connections.Select(c =>
                c.To == "payload" && c.Service == Service.Control ? c with { Line = "control" } : c)] }
        };
        using var working = Start(tool, work: true);
        working.Advance(2);
        Check.That(Pair(working.View(actor.Actor), "Работа инструмента", new(40, 80)),
            "Continuous work is heard at the active tool, not at the obstacle.");
        working.CutLine(vehicle, "control");
        working.Advance(1);
        Check.That(working.Events.Any(e => e.Kind == "work.interrupted") &&
            working.View(actor.Actor).Observations.IsEmpty, "Interruption silences the tool immediately.");
    }
}
