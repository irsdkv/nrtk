namespace Nrtk;

static class GroundCommandChecks
{
    private sealed class Orders(Func<long, Request?> order) : IActorProgram
    {
        public ValueTask<ProgramReply> DecideAsync(ProgramCall call, CancellationToken token) =>
            ValueTask.FromResult(new ProgramReply(order(call.Id.Cycle) is { } request
                ? [new() { Command = request }] : [], "Управление движением"));
    }

    public static void Run()
    {
        string Read(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Scenario", file));
        var scenario = Scenario.Read<Scenario>(Read("pass.json"));
        var build = Scenario.Read<Catalog>(Read("catalog.json")).Get("Гранит", 1);
        var pilot = scenario.Actors[0] with { Local = true, Program = new("ground", "1", External: true) };
        var setup = scenario with
        {
            DurationUs = 8_000_000,
            Actors = [pilot, scenario.Actors[1] with { Local = true, CanDrive = false, CanUsePayload = false }],
            Vehicles = [scenario.Vehicles[0] with { Start = new(new(40, 80), 0) }, scenario.Vehicles[1]]
        };
        Episode Start(Orders orders, string? snapshot = null, bool remote = false, Build? model = null)
        {
            var trial = remote ? setup with { Actors = [pilot with { Local = false }, setup.Actors[1]] } : setup;
            var battle = snapshot == null
                ? Episode.Load(Scenario.Write(new Catalog(2, [model ?? build])), Scenario.Write(trial))
                : Episode.Resume(snapshot);
            battle.Bind(pilot.Actor, orders);
            return battle;
        }

        var driver = pilot with { Program = ProgramSpec.Reference, CanUsePayload = false, Destination = new(60, 80) };
        var player = setup with { PlayerSide = driver.Side, DurationUs = 14_000_000, Actors = [driver, setup.Actors[1]] };
        using var guided = Episode.Load(Scenario.Write(new Catalog(2, [build])), Scenario.Write(player));
        guided.Advance(2);
        guided.SetDirective(driver.Actor, new("Задним ходом к точке 20 80"));
        guided.Advance(2);
        Check.That(guided.View(driver.Actor).Self is { Ground: GroundOrder.Reverse, Pose.Heading: 0 },
            "The reference operator can back up without turning.");
        guided.SetDirective(driver.Actor, new("К точке 20 80"));
        guided.Advance(2);
        Check.That(guided.View(driver.Actor).Self?.Ground == GroundOrder.Go,
            "Changing direction at the same waypoint is a new order.");
        guided.SetDirective(driver.Actor, new("Остановись"));
        guided.Advance(2);
        Check.That(guided.View(driver.Actor).Self is { Ground: GroundOrder.Stop, Drive: true, Guidance: null },
            "Stopping cancels the route with the motor on.");
        guided.SetDirective(driver.Actor, new("Выключи привод"));
        guided.Advance(2);
        using var restart = Episode.Resume(guided.Snapshot());
        restart.Advance(1);
        Check.That(restart.View(driver.Actor).Self is { Ground: GroundOrder.Off, Drive: false } &&
            restart.EventsFor(driver.Actor).Count(e => e.Request != null) == 5, "Stay off across a save without repeats.");
        restart.SetDirective(driver.Actor, new("К точке 20 80"));
        restart.Advance(2);
        Check.That(restart.View(driver.Actor).Self is { Ground: GroundOrder.Go, Drive: true },
            "An explicit waypoint can restart the drive.");

        var reverse = new Request(FunctionKind.Drive, new(20, 80)) { Ground = GroundOrder.Reverse };
        var stop = new Request(FunctionKind.Drive, default) { Ground = GroundOrder.Stop };
        var off = stop with { Ground = GroundOrder.Off };
        var go = new Request(FunctionKind.Drive, new(36, 80)) { Ground = GroundOrder.Go };

        // A short route into a stationary neighbour never reaches its predicted endpoint.
        var close = setup with { Vehicles = [setup.Vehicles[0], setup.Vehicles[1] with { Start = new(new(42, 80), 0) }] };
        using var held = Episode.Load(Scenario.Write(new Catalog(2, [build])), Scenario.Write(close));
        held.Bind(pilot.Actor, new Orders(cycle => cycle == 1 ? go with { Target = new(40.0001, 80) } : null));
        held.Advance(1.001);
        Check.That(held.NowUs == 1_000_001 && held.Machines[0] is { Pose.Position.X: 40, Ground: GroundOrder.Go },
            "After first contact a held drive must not subdivide the clock at a fictitious arrival.");

        var steer = new Orders(cycle => cycle == 1 ? go with { Target = new(44, 88) } : null);
        using var wheels = Start(steer, model: build with { Drive = build.Drive with { MinRadiusM = 4 } });
        wheels.Advance(2);
        Check.That(wheels.Machines[0] is { Pose.Position.X: > 40, Pose.Position.Y: > 80, Pose.Heading: > 0 and < 1.5 },
            "An accepted route turns a moving chassis.");
        using var duringBend = Start(steer, wheels.Snapshot());
        wheels.RunToEnd();
        duringBend.RunToEnd();
        Check.That(wheels.Machines[0] is { Pose.Position.X: 44, Pose.Position.Y: 88, Ground: GroundOrder.Stop } &&
            wheels.Snapshot() == duringBend.Snapshot(), "A checkpoint during a bend preserves the drive, path and energy.");

        var program = new Orders(cycle => cycle switch { 1 => reverse, 3 => stop, 4 => off, 6 => go, _ => null });
        using var run = Start(program);
        run.Advance(2);
        var moving = run.Machines[0];
        var sample = run.View(pilot.Actor).Self!;
        Check.That(moving is { Pose.Heading: 0, Pose.Position.X: < 40, Ground: GroundOrder.Reverse } &&
            sample.Ground == GroundOrder.Reverse && sample.Guidance == reverse.Target &&
            sample.ForPeer() is { Ground: GroundOrder.Reverse, Guidance: null, LastResult: null, Control: null },
            "Reverse backs up without turning. A peer sees the drive mode but no private waypoint.");
        using var resumed = Start(program, run.Snapshot());
        run.Advance(1);
        var stopped = run.Machines[0];
        Check.That(stopped is { Ground: GroundOrder.Stop, Guidance: null, Drive: true } &&
            stopped.Pose.Position.X < moving.Pose.Position.X, "Stop cancels the continued reverse route.");
        run.Advance(1);
        var idle = run.Machines[0];
        Check.That(idle is { Ground: GroundOrder.Off, Guidance: null, Drive: false } && idle.Pose == stopped.Pose &&
            stopped.EnergyUj - idle.EnergyUj == build.Drive.IdleWatts * 1e6 + build.Assembly.SampleUj &&
            run.View(pilot.Actor).Self?.Ground == GroundOrder.Stop,
            "The powered stop pays idle and sensor cost. A later switch cannot rewrite the sampled status.");
        using var poweredDown = Start(program, run.Snapshot());
        run.Advance(1);
        Check.That(run.Machines[0].Pose == stopped.Pose && idle.EnergyUj - run.Machines[0].EnergyUj == build.Assembly.SampleUj &&
            run.View(pilot.Actor).Self is { Ground: GroundOrder.Off, Drive: false, Camera: true },
            "Switching off releases only drive demand.");
        run.Advance(1);
        Check.That(run.Machines[0] is { Ground: GroundOrder.Go, Drive: true } && run.Machines[0].Guidance == go.Target,
            "An explicit new order can re-enable the drive without resurrecting the old route.");
        run.RunToEnd();
        resumed.RunToEnd();
        poweredDown.RunToEnd();
        Check.That(run.Machines[0] is { Ground: GroundOrder.Stop, Guidance: null } &&
            run.Machines[0].Pose.Position == go.Target && resumed.Snapshot() == run.Snapshot() &&
            poweredDown.Snapshot() == run.Snapshot(), "Both reverse and powered-off checkpoints continue exactly.");

        // The drive reserves up to 460 W before this low-priority radio.
        var radioLast = build.Design.Parts.Select(p => p.Id == "radio"
            ? p with { Profile = p.Profile with { Power = new(Priority: 11) } } : p).ToArray();
        var shared = build with
        {
            Design = build.Design with { Parts = radioLast },
            Assembly = build.Assembly with { Battery = build.Assembly.Battery with { OutputWatts = 460 } }
        };
        var switchOn = new Orders(cycle => cycle switch { 1 => off, 2 => go, _ => null });
        using var bus = Start(switchOn, model: shared);
        Check.That(bus.Inspect(pilot.Vehicle).Unavailable[FunctionKind.Radio] != null, "The drive owns the bus.");
        bus.Advance(1);
        Check.That(bus.Inspect(pilot.Vehicle).Unavailable[FunctionKind.Radio] == null,
            "Off releases previously reserved output for another device.");
        var weak = build with { Assembly = build.Assembly with { Battery = build.Assembly.Battery with { OutputWatts = 30 } } };
        using var failed = Start(switchOn, model: weak);
        failed.Advance(2);
        Check.That(failed.Events.Any(e => e.Kind == "refused" && e.TimeUs == 2_000_000) &&
            failed.Machines[0] is { Ground: GroundOrder.Off, Guidance: null },
            "An unpowered Go cannot replace the accepted off state.");

        var delayed = new Orders(cycle => cycle switch { 1 => reverse, 2 => off, _ => null });
        using var airwaves = Start(delayed, remote: true);
        airwaves.Advance(2);
        var before = airwaves.Machines[0];
        airwaves.SetControl(pilot.Vehicle, FunctionKind.Drive, false);
        using var changed = Start(delayed, airwaves.Snapshot());
        changed.Advance(2);
        Check.That(before.Ground == GroundOrder.Reverse && changed.Machines[0].Ground == GroundOrder.Reverse &&
            changed.Machines[0].Pose.Position.X < before.Pose.Position.X &&
            changed.Events.Any(e => e.Kind == "refused" && e.Detail.Contains("Назначение")),
            "Revocation refuses the in-flight Off order and leaves the accepted reverse route running.");

        using var mixed = Start(new(cycle => cycle == 1 ? reverse with { Flight = new(AirMode.Hover, 0, 0) } : null));
        mixed.Advance(1);
        Check.That(mixed.Events.Any(e => e.Kind == "refused") && mixed.Machines[0].Ground == GroundOrder.Stop,
            "A ground order cannot also select a flight mode.");
        using var aircraft = Start(new(cycle => cycle == 1 ? off : null), model: build with { Flight = FlightProfile.Light });
        aircraft.Advance(1);
        Check.That(aircraft.Machines[0].Ground == null && aircraft.Events.Any(e => e.Kind == "refused"),
            "Ground switch commands cannot disable flight.");
    }
}
