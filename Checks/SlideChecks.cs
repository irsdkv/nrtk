namespace Nrtk;

static class SlideChecks
{
    private static readonly MechanicalCommand Unload = new("cargo", MechanicalAction.Release);
    private static readonly Pose Start = new(new(30, 80), Math.PI / 2);

    public static void Run()
    {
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
