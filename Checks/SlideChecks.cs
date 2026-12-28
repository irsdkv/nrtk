namespace Nrtk;

static class SlideChecks
{
    private static readonly MechanicalCommand Unload = new("cargo", MechanicalAction.Release);
    private static readonly Pose Start = new(new(30, 80), Math.PI / 2);

    public static void Run()
    {
        MovingContact();
        foreach (var p in FieldCatalog.All.Where(p => p.Kit is KitKind.Cargo or KitKind.Rescue))
        {
            var build = FieldCatalog.Create(p);
            var d = build.Design;
            var rail = d.Get("slide").Profile.Joint!;
            var cargo = d.Get("cargo");
            var terrain = new Terrain();
            var assembly = new AssemblyRuntime("test", d);
            var m = new Mechanics(assembly, Start, terrain);
            double z = m.World(Start, cargo.Id).Z;
            var wall = new Obstacle(new(Start.Position.X - rail.Max, Start.Position.Y), .05, .1, z);
            Check.That(m.Request(Unload, Start, true, [wall]) != null && !m.RequiresStop &&
                assembly.Design.OnBoard("cargo"), $"{p.Name}: reject an obstructed lateral sweep.");
            string? error = m.Request(Unload, Start, true, []);
            Check.That(error == null && m.RequiresStop && m.Requests["slide"] == rail.Watts,
                $"{p.Name}: start a powered slide. {error}");
            long us = m.LimitInterval(60_000_000, Start, _ => true, []);
            var result = m.Advance(us, Start, _ => true, []);
            var released = m.World(Start, cargo.Id);
            Check.That(us == Math.Ceiling(rail.Max / rail.Rate * 1e6) && !m.RequiresStop &&
                !assembly.Design.OnBoard(cargo.Id) && m.LooseBodies.Count == 1 &&
                released.Z == z && Math.Abs(Start.Position.X - released.X - rail.Max) < 1e-8 &&
                Math.Abs(d.LoadKg - assembly.Design.LoadKg - cargo.Profile.MassKg) < 1e-8,
                $"{p.Name}: full travel, then separation at actual height. {result}");
        }
        foreach (var p in FieldCatalog.All.Where(p => p.Kit == KitKind.Drop && p.Frame == FrameKind.Copter))
            Deliver(FieldCatalog.Create(p));
        foreach (string id in new[] { "bobr", "air-velykyi-banderyk", "air-malloy-t150", "air-alpin-2" })
            Deliver(FieldCatalog.Create(FieldCatalog.All.Single(p => p.SourceId == id && p.Kit == KitKind.Cargo)));
    }

    private sealed class Approach(bool retreat) : IActorProgram
    {
        public ValueTask<ProgramReply> DecideAsync(ProgramCall call, CancellationToken token)
        {
            Request? order = call.Id.Cycle switch
            {
                1 => new(FunctionKind.Drive, new(40, 70)),
                2 when retreat => new(FunctionKind.Drive, new(40, 90)) { Ground = GroundOrder.Reverse },
                _ => null
            };
            return ValueTask.FromResult(new ProgramReply(order == null ? [] : [new() { Command = order }], "Движение"));
        }
    }

    private static void MovingContact()
    {
        string Read(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Scenario", file));
        var sample = Scenario.Read<Scenario>(Read("pass.json"));
        var truck = Scenario.Read<Catalog>(Read("catalog.json")).Builds[0];
        var bobr = FieldCatalog.Create(FieldCatalog.All.Single(p => p.SourceId == "bobr" && p.Kit == KitKind.Cargo));
        var cargo = bobr.Design.Get("cargo").Profile;
        var joint = bobr.Design.Get("slide").Profile.Joint!;
        double radius = double.Hypot(cargo.LengthM, cargo.WidthM) / 2;
        var a = sample.Actors[0] with { Local = true, CanDrive = false, CanUsePayload = false };
        var b = sample.Actors[1] with { Local = true, CanDrive = true, CanUsePayload = false,
            Program = new("move", "1", External: true) };
        var first = new Placement(a.Vehicle, bobr.Id, bobr.Version, new(new(40, 80), 0));
        Episode Begin(bool reversed = false, bool retreat = false, bool pair = false)
        {
            var second = pair
                ? first with { Vehicle = b.Vehicle, Start = new(new(40, 80 + 2 * joint.Max + radius), Math.PI) }
                : new Placement(b.Vehicle, truck.Id, truck.Version, new(new(40, retreat ? 85.45 : 85.54), -Math.PI / 2));
            var setup = sample with
            {
                DurationUs = 4_000_000, Actors = [a, pair ? b with { CanDrive = false } : b],
                Vehicles = reversed ? [second, first] : [first, second],
                Goals = [.. sample.Goals.Select(g => g with { Function = FunctionKind.Camera })]
            };
            var run = Episode.Load(Scenario.Write(new Catalog(2, [bobr, truck])), Scenario.Write(setup));
            run.Bind(b.Actor, new Approach(retreat));
            Check.That(run.RequestMechanical(a.Vehicle, Unload) == null &&
                (!pair || run.RequestMechanical(b.Vehicle, Unload) == null), "The slide route starts clear.");
            return run;
        }

        using var run = Begin();
        run.Advance(2);
        var before = run.Snapshot();
        using var replay = Episode.Resume(before);
        replay.Bind(b.Actor, new Approach(false));
        using var idle = Episode.Resume(before);
        idle.Bind(b.Actor, new Approach(false));
        Check.That(idle.RequestMechanical(a.Vehicle, new("cargo", MechanicalAction.Cancel)) == null, "Idle control.");
        using var reversed = Begin(reversed: true);
        run.Advance(1);
        using var held = Episode.Resume(run.Snapshot());
        held.Bind(b.Actor, new Approach(false));
        foreach (var test in new[] { run, replay, idle, reversed, held }) test.RunToEnd();
        Check.That(run.Snapshot() == replay.Snapshot() && run.Snapshot() == held.Snapshot(),
            "Replay before and during sustained pressure without extra hits.");
        long Energy(Episode test) => test.Machines.Single(m => m.Vehicle == a.Vehicle).EnergyUj;
        double Slide(Episode test, string vehicle) => test.Inspect(vehicle).Design.Get("slide").Offset;
        const long hit = 2_032_218;
        double m = bobr.Design.ReferenceKg + bobr.Design.LoadKg;
        double n = truck.Design.ReferenceKg + truck.Design.LoadKg;
        double severity = m * n / (m + n) * 3.5 * 3.5;
        foreach (var test in new[] { run, reversed })
        {
            var hits = test.Events.Where(e => e.Kind == "contact").ToArray();
            var at = test.Machines.Single(x => x.Vehicle == b.Vehicle).Pose.Position;
            var state = test.Inspect(a.Vehicle);
            Check.That(hits.Length == 2 && hits.All(h => h.TimeUs == hit) &&
                test.Events.Single(e => e.Kind == "mechanics").TimeUs == hit &&
                state.Mechanics.Active == null && state.Design.OnBoard("cargo") &&
                Math.Abs(at.Y - 80 - Slide(test, a.Vehicle) - radius - 1) < 1e-8 &&
                Energy(idle) - Energy(test) == (hit - 2_000_000) * joint.Watts,
                "Clip both trajectories to first contact and pay the slide only until then.");
            foreach (var (vehicle, part) in new[] { (a.Vehicle, cargo), (b.Vehicle, truck.Design.Root.Profile) })
            {
                var status = test.PartState(vehicle, vehicle == a.Vehicle ? "cargo" : "hull");
                double damage = part.Resistance.Durability - status.Durability;
                Check.That(Math.Abs(damage - part.Resistance.Contact.Damage(severity)) < 1e-7,
                    "Both receivers see the incoming 3 m/s drive plus 0.5 m/s slide.");
            }
        }

        // The bumper is inside the remaining stroke at t=2, but moves away faster.
        using var away = Begin(retreat: true);
        away.Advance(2);
        var bumper = away.Machines.Single(x => x.Vehicle == b.Vehicle).Pose.Position.Y - 1;
        Check.That(bumper > 81 + radius && bumper < 81.05 + radius, "The next tenth of travel needs clearance.");
        away.RunToEnd();
        Check.That(!away.Events.Any(e => e.Kind == "contact" && e.Source == b.Vehicle) &&
            !away.Inspect(a.Vehicle).Design.OnBoard("cargo"), "No obstruction from a vacated pose.");

        using var pair = Begin(pair: true);
        pair.RunToEnd();
        Check.That(pair.Events.Count(e => e.Kind == "contact") == 2 &&
            new[] { a.Vehicle, b.Vehicle }.All(id => pair.Inspect(id).Design.OnBoard("cargo") &&
                Math.Abs(Slide(pair, id) - (joint.Max - radius / 2)) < 1e-8),
            "Two opposing powered slides stop symmetrically before either can release.");
    }

    private sealed class Pilot(bool interrupt = false, PayloadProfile? load = null) : IActorProgram
    {
        public ValueTask<ProgramReply> DecideAsync(ProgramCall call, CancellationToken token)
        {
            if (load != null && call.Id.Cycle == 5)
                return ValueTask.FromResult(new ProgramReply([new() { Command = new(FunctionKind.Payload, Start.Position)
                    { Part = load.Part, Load = load.Effect.Load.Name } }], "Сброс с зависшего аппарата"));
            FlightOrder? order = call.Id.Cycle switch
            {
                1 => new(AirMode.Hover, 0, 2, LaunchAction.Vertical),
                3 => new(AirMode.Hover, 0, 0),
                7 when interrupt => new(AirMode.Hover, 0, 1),
                _ => null
            };
            return ValueTask.FromResult(new ProgramReply(order == null ? [] :
                [new() { Command = new(FunctionKind.Drive, Start.Position) { Flight = order } }], "Выгрузка"));
        }
    }

    private static void Deliver(Build build)
    {
        var sample = Scenario.Read<Scenario>(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Scenario", "pass.json")));
        bool air = build.Flight != null;
        var drop = build.PayloadOptions().SingleOrDefault(o => o.Effect.Delivery.Mode == DeliveryMode.Drop);
        var design = build.Design;
        build = build with { Design = design with
        {
            Connections = [.. design.Connections.Select(c => c.To == "slide" && c.Service == Service.Power
                ? c with { Line = "rail" } : c)]
        } };
        var pilot = sample.Actors[0] with { Local = true, CanDrive = air, CanUsePayload = drop != null,
            Program = new("delivery", "1", External: true) };
        var setup = sample with
        {
            DurationUs = 15_000_000,
            Actors = [pilot, sample.Actors[1] with { Local = true, CanDrive = false, CanUsePayload = false }],
            Vehicles = [sample.Vehicles[0] with { BuildId = build.Id, Version = build.Version, Start = Start },
                        sample.Vehicles[1] with { BuildId = build.Id, Version = build.Version }],
            Goals = [.. sample.Goals.Select(g => g with { Function = FunctionKind.Camera })]
        };
        using var run = Episode.Load(Scenario.Write(new Catalog(2, [build])), Scenario.Write(setup));
        string id = pilot.Vehicle;
        var script = new Pilot(load: drop);
        run.Bind(pilot.Actor, script);
        if (air)
        {
            run.Advance(2);
            Check.That(run.RequestMechanical(id, Unload) != null, "Climbing prevents release.");
            run.Advance(3);
            Check.That(run.Machines[0] is { Z: > 1, Flight: { Mode: AirMode.Hover, Climb: 0 } },
                $"{build.Id}: hover at the delivery point. {run.Machines[0].Flight}");
        }
        if (drop != null)
        {
            run.RunToEnd();
            Check.That(run.Machines[0] is { Z: > 1, Flight.Mode: AirMode.Hover } &&
                run.Machines[0].Charges == drop.Charges - 1 && run.Loose(id).Length == 1 &&
                run.Events.Count(e => e.Kind == "drop.release") == 1, $"{build.Id}: paid drop from stationary hover.");
            return;
        }
        var before = run.Snapshot();
        var error = run.RequestMechanical(id, Unload);
        Check.That(error == null, $"{build.Id}: {error}");
        run.Advance(1);
        var mid = run.Snapshot();
        var moving = run.Inspect(id);
        Check.That(Math.Abs(moving.Design.Get("slide").Offset - .5) < 1e-8 && moving.Design.OnBoard("cargo"),
            $"{build.Id}: attached during travel. {moving.Design.Get("slide").Offset}");
        using var baseline = Episode.Resume(before);
        baseline.Bind(pilot.Actor, script);
        baseline.Advance(1);
        Check.That(Math.Abs(baseline.Machines[0].EnergyUj - run.Machines[0].EnergyUj - 30_000_000) <= 1,
            $"{build.Id}: one second of motor draw in addition to normal operation.");
        using var interrupted = Episode.Resume(mid);
        interrupted.Bind(pilot.Actor, new Pilot(true));
        if (!air) interrupted.CutLine(id, "rail");
        interrupted.Advance(2);
        var paused = interrupted.Inspect(id);
        Check.That(paused.Design.OnBoard("cargo") && interrupted.Loose(id).Length == 0 &&
            (air ? paused.Mechanics.Active == null && interrupted.Machines[0].Z > run.Machines[0].Z
                 : paused.MechanicalWaiting && paused.Design.Get("slide").Offset == moving.Design.Get("slide").Offset),
            $"{build.Id}: stop before separation on movement or power loss.");

        using var cancelled = Episode.Resume(mid);
        cancelled.Bind(pilot.Actor, script);
        Check.That(cancelled.RequestMechanical(id, new("cargo", MechanicalAction.Cancel)) == null, "Cancel the slide.");
        cancelled.Advance(3);
        var held = cancelled.Inspect(id);
        Check.That(held.Mechanics.Active == null && held.Design.OnBoard("cargo") &&
            held.Design.Get("slide").Offset == moving.Design.Get("slide").Offset, "Keep the load where stopped.");
        using var resumed = Episode.Resume(mid);
        resumed.Bind(pilot.Actor, script);
        run.RunToEnd();
        resumed.RunToEnd();
        Check.That(run.Snapshot() == resumed.Snapshot() && run.Loose(id).Single().BaseZ < 1e-8 &&
            run.Inspect(id).Mechanics.Active == null && (!air || run.Machines[0].Z > 1),
            $"{build.Id}: unload once, land and resume identically.");
    }
}
