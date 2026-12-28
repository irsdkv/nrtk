namespace Nrtk;

static class LedgeChecks
{
    private sealed class Orders(Point target, GroundOrder mode, bool retreat) : IActorProgram
    {
        public ValueTask<ProgramReply> DecideAsync(ProgramCall call, CancellationToken token)
        {
            Request? command = call.Id.Cycle switch
            {
                1 => new(FunctionKind.Drive, target) { Ground = mode },
                4 when retreat => new(FunctionKind.Drive, new(64, 98)) { Ground = GroundOrder.Reverse },
                _ => null
            };
            return ValueTask.FromResult(new ProgramReply(command == null ? [] : [new() { Command = command }], "Уступ"));
        }
    }

    public static void Run()
    {
        string Read(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Scenario", file));
        var sample = Scenario.Read<Scenario>(Read("pass.json"));
        var original = Scenario.Read<Catalog>(Read("catalog.json")).Builds[0];
        // Align the equipment over the contact point and keep the drive viable
        // for a reverse order after the fall. Use the usual mass and power.
        var frame = original.Design;
        var parts = frame.Parts.Where(p => p.Parent != null || p == frame.Root).Select(p => p with
        {
            Profile = p.Profile with
            {
                Ports = [.. p.Profile.Ports.Select(port => port with { At = port.At with { X = 0, Y = 0 } })],
                Resistance = p.Profile.Resistance with { Contact = new(.001, 0) }
            }
        }).ToArray();
        var build = original with { Design = frame with { Parts = parts }, Drive = original.Drive with { MinRadiusM = 2 } };
        var pilot = sample.Actors[0] with { Local = true, Program = new("edge", "1", External: true) };
        Episode Start(Pose pose, Orders orders, long duration = 1_200_001)
        {
            var setup = sample with
            {
                DurationUs = duration,
                Actors = [pilot, sample.Actors[1] with { Local = true, CanDrive = false, CanUsePayload = false }],
                Vehicles = [sample.Vehicles[0] with { Start = pose }, sample.Vehicles[1]]
            };
            var battle = Episode.Load(Scenario.Write(new Catalog(2, [build])), Scenario.Write(setup));
            battle.Bind(pilot.Actor, orders);
            return battle;
        }

        foreach (bool reverse in new[] { false, true })
        {
            double x = reverse ? 68 : 62;
            using var edge = Start(new(new(x, 98), 0), new(new(reverse ? 62 : 68, 98),
                reverse ? GroundOrder.Reverse : GroundOrder.Go, false));
            edge.RunToEnd();
            var at = edge.Machines[0];
            Check.That(Math.Abs(at.Z + .1962) < 1e-9 && Math.Abs(Math.Abs(at.Pose.Position.X - x) - .600003) < 1e-8 &&
                build.Assembly.Battery.CapacityUj - at.EnergyUj == 40_000_000 + 2 * build.Assembly.SampleUj + 364,
                "From rest on either lip pay for just one microsecond before gravity takes over.");
        }

        using var stop = Start(new(new(61.7, 98), 0), new(new(62, 98), GroundOrder.Go, false));
        stop.RunToEnd();
        Check.That(stop.Machines[0] is { Pose.Position.X: 62, Z: 0, Ground: GroundOrder.Stop },
            "A waypoint on the lip does not command movement beyond it.");

        using var inward = Start(new(new(62, 96), Math.PI / 2), new(new(66, 98), GroundOrder.Go, false));
        using var outward = Start(new(new(62, 96), Math.PI / 2), new(new(58, 98), GroundOrder.Go, false));
        inward.RunToEnd();
        outward.RunToEnd();
        var corner = inward.Machines[0];
        Check.That(corner.Z is < -.196 and > -.197 && corner.Pose.Position.X is > 62 and < 62.001 &&
            corner.Pose.Position.Y is > 96.599 and < 96.601 && outward.Machines[0] is { Z: 0, Pose.Position.X: < 62 },
            "Only the arc entering the opening should fall, retaining the tangent speed and no further yaw.");

        var orders = new Orders(new(72, 98), GroundOrder.Go, true);
        using var rolling = Start(new(new(60.5, 98), 0), orders, 4_500_000);
        rolling.Advance(2);
        var falling = rolling.Machines[0];
        Check.That(Math.Abs(falling.Z + 1.22625) < 1e-8 && Math.Abs(falling.Pose.Position.X - 63.5) < 1e-8,
            "Gravity starts at the exact crossing and retains the incoming horizontal speed.");
        using var resumed = Episode.Resume(rolling.Snapshot());
        resumed.Bind(pilot.Actor, orders);
        rolling.Advance(2);
        Check.That(rolling.Events.Any(e => e.Kind == "contact" && Math.Abs(e.TimeUs - 2_138_551) <= 1) &&
            Math.Abs(rolling.Machines[0].Z + 2) < 1e-7 && Math.Abs(rolling.Machines[0].Pose.Position.X - 68) < 1e-8,
            "Stop on the lower side of the opposite wall.");
        rolling.RunToEnd();
        resumed.RunToEnd();
        Check.That(rolling.Snapshot() == resumed.Snapshot() && Math.Abs(rolling.Machines[0].Z + 2) < 1e-7 &&
            Math.Abs(rolling.Machines[0].Pose.Position.X - 66.5) < 1e-7,
            "A checkpoint in free fall must preserve the impact and the later reverse off the wall.");

        var terrain = new Terrain();
        // The far wall intercepts a fast fall before the floor. After losing
        // horizontal velocity the assembly must still descend along the wall.
        var side = new BattleUnit(pilot.Side, sample.Vehicles[0], build, terrain)
            { Position = new(67, 98, -.25), Velocity = new(10, 0, -1), Contact = new(Falling: true) };
        var journal = new Journal();
        long now = 0;
        void AdvanceFall(long interval)
        {
            while (true)
            {
                side.Path = Contacts.Fall(side, interval);
                long cut = Contacts.Limit([side], terrain, interval, []);
                if (cut == interval) break;
                interval = cut;
            }
            now += interval;
            (side.Position, side.Velocity) = (side.Path.End, side.Path.After);
            Contacts.Resolve([side], terrain, now, journal, []);
            Contacts.Refresh([side], terrain, []);
        }
        AdvanceFall(500_000);
        Check.That(now == 100_000 && side.Contact.Falling && side.Velocity == default &&
            Math.Abs(side.Z + .39905) < 1e-8, "First wall contact ends only the incoming motion.");
        AdvanceFall(700_000);
        Check.That(!side.Contact.Falling && Math.Abs(side.Z + 2) < 1e-7,
            "A wall cannot hold equipment in midair.");
        var aircraft = new BattleUnit(pilot.Side, sample.Vehicles[0], build with { Flight = FlightProfile.Heavy }, terrain)
            { Position = new(62, 98, 0), Velocity = new(4, 0, 0) };
        Flight.Enter(aircraft, AirMode.Wing, aircraft.Velocity, new(90, 98), 0);
        Flight.Touchdown(aircraft, aircraft.Velocity);
        Contacts.Refresh([aircraft], terrain, []);
        Check.That(aircraft.Flight is { Mode: AirMode.Wing, Passive: true, Rolling: false } && !aircraft.Contact.Falling,
            "An eligible wing rolling off the lip can glide without a new thrust order.");
    }
}
