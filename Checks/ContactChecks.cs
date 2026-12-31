namespace Nrtk;

static class ContactChecks
{
    public static void Run()
    {
        string Read(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Scenario", file));
        var scenario = Scenario.Read<Scenario>(Read("pass.json"));
        var build = Scenario.Read<Catalog>(Read("catalog.json")).Builds.First(b => b.Id == scenario.Vehicles[0].BuildId);
        var terrain = new Terrain();
        var journal = new Journal();
        BattleUnit Unit(string name, double x, double z = 0) =>
            new(scenario.Actors[0].Side, scenario.Vehicles[0] with { Vehicle = name },
                build, terrain) { Position = new(x, 80, z) };
        long now = 0;
        int impacts = 0;
        long Step(BattleUnit[] units, long us, Obstacle[] obstacles, Func<BattleUnit, double>? speed = null)
        {
            while (true)
            {
                foreach (var u in units)
                {
                    if (u.Target != null)
                    {
                        u.Motion = GroundMotion.Propose(u.Pose, u.Target, terrain, build.Drive, 500, us,
                            u.Design, obstacles);
                        u.Path = GroundMotion.Path(u.Position, u.Motion, terrain);
                        us = u.Motion.IntervalUs;
                        continue;
                    }
                    double dx = speed?.Invoke(u) ?? 0;
                    var v = new Transform3(dx, 0, 0);
                    u.Path = u.Contact.Falling ? Contacts.Fall(u, us) :
                        new(u.Position, u.Position with { X = u.Position.X + dx * us / 1e6 }, v, v, us);
                    us = Math.Min(us, u.Path.IntervalUs);
                }
                long cut = Contacts.Limit(units, terrain, us, obstacles);
                if (cut == us) break;
                us = cut;
            }
            foreach (var u in units) (u.Position, u.Velocity) = (u.Path.End, u.Path.After);
            now += us;
            Contacts.Resolve(units, terrain, now, journal, obstacles, (_, _) => impacts++);
            Contacts.Refresh(units, terrain, obstacles);
            return us;
        }

        // Both moving units could pass all the way through the stationary
        // one in this span. The two hits must see the same initial velocity.
        var left = Unit("left", 26);
        var center = Unit("center", 30);
        var right = Unit("right", 34);
        double Approach(BattleUnit u) => u == left ? 2 : u == right ? -2 : 0;
        double Health(BattleUnit u) => u.Payload.Capture().Parts[u.Design.Root.Id].Durability;
        double before = Health(center);
        double damage = build.Design.Root.Profile.Resistance.Contact.Damage(2 * center.Mass);
        Check.That(Step([left, center, right], 5_000_000, [], Approach) == 1_000_000 &&
            left.Position.X == 28 && right.Position.X == 32 && left.Velocity == default &&
            Math.Abs(Health(center) - (before - 2 * damage)) < 1e-9 &&
            Math.Abs(Health(left) - (before - damage)) < 1e-9 && Health(left) == Health(right) &&
            journal.Entries.Count == 3 && impacts == 2, "Stop at the simultaneous swept contact and apply each receiver's total once.");
        center.Contact = Scenario.Read<ContactState>(Scenario.Write(center.Contact));
        Check.That(Step([right, center, left], 500_000, [], Approach) == 500_000 &&
            left.Position.X == 28 && journal.Entries.Count == 3 && impacts == 2, "Pressure against an existing contact cannot repeat damage.");
        foreach (long us in new long[] { 250, 1250 }) // 0.5 mm and 2.5 mm at 2 m/s
        {
            Step([left, center, right], us, [], u => -Approach(u));
            Check.That(Step([right, center, left], us, [], Approach) == us && journal.Entries.Count == 3 &&
                Math.Abs(left.Position.X - 28) < 1e-10 && Math.Abs(right.Position.X - 32) < 1e-10,
                "Sub-3 mm chatter keeps the contact open, without moving the physical stop.");
        }
        Step([left, center, right], 2000, [], u => -Approach(u)); // 4 mm
        Step([right, center, left], 2000, [], Approach);
        Check.That(journal.Entries.Count == 6 && impacts == 4 && Math.Abs(Health(center) - (before - 4 * damage)) < 1e-9,
            "After separation a new encounter must register, independent of traversal order.");

        var rider = Unit("rider", 22);
        rider.Target = new(40, 80);
        Obstacle barrier = new(new(26, 80), 1, 2);
        Step([rider], 2_000_000, [barrier]);
        int held = journal.Entries.Count;
        Step([rider], 500_000, [barrier]);
        Check.That(rider.Position.X == 24 && held == 7 && rider.Motion.Watts == build.Drive.IdleWatts && journal.Entries.Count == held && rider.Target != null,
            "A blocked request waits without passing through the barrier or striking again.");
        Step([rider], 500_000, []);
        Check.That(rider.Position.X > 24 && rider.Contact.Touches == null, "Removal releases the same request.");

        var falling = Unit("drop", 22, 2);
        Obstacle wall = new(new(24, 80), 1, 6), support = new(new(22, 80), 1, 2);
        Contacts.Refresh([falling], terrain, [wall, support]);
        Check.That(!falling.Contact.Falling, "A solid top can support a stopped assembly.");
        var up = new Transform3(0, 0, 1);
        falling.Path = new(falling.Position, falling.Position with { Z = 2.1 }, up, up, 100_000);
        Check.That(Contacts.Limit([falling], terrain, 100_000, [support with { Height = 2 + 1e-10 }]) == 100_000 &&
            falling.Hits.Count == 0, "A tiny overlap with the support must not block lift-off.");
        Contacts.Refresh([falling], terrain, [wall]);
        var whole = Contacts.Fall(falling, 500_000);
        Step([falling], 200_000, [wall]);
        falling.Contact = Scenario.Read<ContactState>(Scenario.Write(falling.Contact));
        Step([falling], 300_000, [wall]);
        Check.That(falling.Contact.Falling && Math.Abs(falling.Z - whole.End.Z) < 1e-9 &&
            Math.Abs(falling.Velocity.Z - whole.After.Z) < 1e-9 && journal.Entries.Count == held,
            "Removing the last support starts an uninterrupted fall even when touching a wall.");
        long last = Step([falling], 500_000, [wall]);
        Check.That(last is >= 138550 and <= 138552 && Math.Abs(falling.Z) < 1e-7 &&
            Math.Abs(falling.Path.After.Z + Math.Sqrt(2 * 9.81 * 2)) < 1e-5 &&
            !falling.Contact.Falling && falling.Contact.Blocked && journal.Entries.Count == held + 1,
            "A two-metre fall must use actual time and pre-impact speed. Only the drive touches the floor.");

        // A swept stop can leave a tiny overlap inside the contact tolerance.
        foreach (double overlap in new[] { 0, 1e-10 })
        foreach (bool reverse in new[] { false, true })
        {
            var rear = Unit("rear", 26);
            var front = Unit("front", 30);
            BattleUnit[] pair = reverse ? [front, rear] : [rear, front];
            Step(pair, 1_000_000, [], u => u == rear ? 2 : 0);
            int contacts = journal.Entries.Count;
            front.Position = front.Position with { X = front.Position.X - overlap };
            rear.Watts = front.Watts = 200;
            Check.That(Step(pair, 500_000, [], u => u == rear ? 2 : 1) == 500_000 &&
                rear.Position.X == 28 && rear.Watts == build.Drive.IdleWatts &&
                front.Position.X == 30.5 - overlap && front.Watts == 200 && journal.Entries.Count == contacts,
                "Hold and idle only the pressing drive. The departing one must move independently in either order.");
        }

        // A few ulps of separation can put an existing hit just beyond the
        // relative start threshold when the common proposal is only 2 us.
        // This pair lies on a flat patch, including its tangential paths.
        double microFront = Math.BitIncrement(Math.BitIncrement(70d));
        BattleUnit[] MicroPair(Transform3 rearSpeed, Transform3 frontSpeed, long us,
            bool retained = true, double? frontX = null)
        {
            var a = Unit("micro-rear", 68);
            var b = Unit("micro-front", frontX ?? microFront);
            if (retained)
            {
                a.Contact = new(Touches: [new(a.Design.Root.Id, "body", b.Vehicle, b.Design.Root.Id, null)]);
                b.Contact = new(Touches: [new(b.Design.Root.Id, "body", a.Vehicle, a.Design.Root.Id, null)]);
            }
            foreach (var (u, v) in new[] { (a, rearSpeed), (b, frontSpeed) })
            {
                u.Watts = 200;
                u.Path = new(u.Position, u.Position with
                {
                    X = u.Position.X + v.X * us / 1e6,
                    Y = u.Position.Y + v.Y * us / 1e6
                }, v, v, us);
            }
            return [a, b];
        }
        foreach (long microUs in new long[] { 2, 29 })
        foreach (double frontSpeed in new[] { 0d, 1d, -2d })
        foreach (bool reverseOrder in new[] { false, true })
        {
            var pair = MicroPair(new(2, 0, 0), new(frontSpeed, 0, 0), microUs,
                frontX: microUs == 2 ? microFront : 70 + 7e-14);
            var a = pair[0]; var b = pair[1];
            if (reverseOrder) Array.Reverse(pair);
            int entries = journal.Entries.Count;
            double health = Health(a);
            Check.That(Contacts.Limit(pair, terrain, microUs, []) == microUs &&
                a.Path.End == a.Position && a.Path.After == default && a.Watts == build.Drive.IdleWatts &&
                (frontSpeed > 0 ? b.Path.End.X > b.Position.X && b.Watts == 200 && b.Path.After.X == frontSpeed :
                    b.Path.End == b.Position && b.Path.After == default),
                "A retained sub-clock inward request idles; an independent departure keeps its own path and velocity.");
            foreach (var u in pair) (u.Position, u.Velocity) = (u.Path.End, u.Path.After);
            Contacts.Resolve(pair, terrain, now += microUs, journal, []);
            Check.That(Health(a) == health && journal.Entries.Count == entries,
                "Holding the same sub-clock contact cannot create another impact or damage episode.");
        }
        foreach (var v in new[] { new Transform3(-2, 0, 0), new Transform3(0, -2, 0) })
        {
            var pair = MicroPair(v, default, 2);
            long freeCut = Contacts.Limit(pair, terrain, 2, []);
            Check.That(freeCut == 2 &&
                pair[0].Path.End != pair[0].Position && pair[0].Path.After == v && pair[0].Watts == 200,
                "A retained touch does not hold a reversed or tangential request.");
        }
        var slow = MicroPair(new(1e-8, 0, 0), default, 10_000_000, frontX: 70 + 5e-8);
        long slowCut = Contacts.Limit(slow, terrain, 10_000_000, []);
        Check.That(slowCut is > 4_900_000 and < 5_100_000 && slow[0].Watts == 200 &&
            slow[0].Path.Before.X == 1e-8,
            "A retained contact inside geometric tolerance still permits a very slow real later approach.");
        var fresh = MicroPair(new(2, 0, 0), default, 2, retained: false);
        int freshEntries = journal.Entries.Count;
        double freshHealth = Health(fresh[0]);
        Check.That(Step(fresh, 2, [], u => u == fresh[0] ? 2 : 0) == 1 &&
            fresh.All(u => u.Velocity == default) && Health(fresh[0]) < freshHealth &&
            journal.Entries.Count == freshEntries + 2,
            "Without a retained key, a true sub-clock impact keeps the first reaction and damage.");

        var wing = new BattleUnit(scenario.Actors[0].Side, scenario.Vehicles[0],
            build with { Flight = FlightProfile.Heavy }, terrain)
        {
            Position = new(22, 80, 5), Velocity = new(4, 0, -1)
        };
        Flight.Enter(wing, AirMode.Wing, wing.Velocity, new(60, 80), 0, passive: true);
        Contacts.Refresh([wing], terrain, []);
        Check.That(wing.Flight?.Airborne == true && !wing.Contact.Falling, "Passive glide is a valid airborne mode.");
        wing.Payload.Receive(wing.Design.Root, 0, 100, now);
        Contacts.Refresh([wing], terrain, []);
        Check.That(wing.Flight == null && wing.Contact.Falling &&
            Contacts.Fall(wing, 100_000).Before == new Transform3(4, 0, -1),
            "Airframe loss starts a fall with the actual incoming velocity.");
        wing.Payload.Recover(now + 100, wing.Vehicle, journal);
        now += 100;
        Contacts.Refresh([wing], terrain, []);
        wing.Power = wing.Allocate();
        var glide = Flight.Propose(wing, terrain, 100_000);
        Check.That(wing.Flight is { Passive: true } && !wing.Contact.Falling && glide.Watts == 0 &&
            glide.Path.End.X == 22.5 && glide.Path.End.Z < 5 && wing.Inspect().Guidance == null,
            "An intact aligned wing recovers only a passive glide, with no thrust request.");
        wing.Payload.Receive(wing.Design.Root, 0, 100, now);
        Contacts.Refresh([wing], terrain, []);
        wing.Velocity = new(0, 4, -1);
        wing.Payload.Recover(now + 100, wing.Vehicle, journal);
        now += 100;
        Contacts.Refresh([wing], terrain, []);
        Check.That(wing.Flight == null && wing.Contact.Falling,
            "A repaired wing with sideways speed cannot enter a glide.");

        foreach (bool blocked in new[] { false, true })
        {
            var plane = new BattleUnit(scenario.Actors[0].Side, scenario.Vehicles[0], wing.Build, terrain)
                { Position = new(22, 80, 1) };
            var v = new Transform3(4, 0, -1);
            Flight.Enter(plane, AirMode.Wing, v, new(60, 80), -1);
            Obstacle[] end = blocked ? [new(new(28, 80), 1, 2)] : [];
            plane.Path = new(plane.Position, new(26, 80, 0), v, v, 1_000_000);
            now += Contacts.Limit([plane], terrain, 1_000_000, end);
            (plane.Position, plane.Velocity) = (plane.Path.End, plane.Path.After);
            Contacts.Resolve([plane], terrain, now, journal, end);
            Check.That(plane.Contact.Blocked == blocked && plane.Contact.Landed != blocked &&
                (blocked ? plane.Flight is { Suspended: true } : plane.Flight!.Rolling && Health(plane) == before),
                "A simultaneous obstacle must override an otherwise valid, damage-free landing.");
        }

        // Reversing across two different faces, only the trailer contacts the
        // post. Its support has 10% grade and the tractor's has 5%.
        foreach (double kg in new[] { 3, 18 })
        {
            var profile = PartTemplates.Create(PartKind.Cargo) with { MassKg = kg };
            Part trailer = new("trailer", profile, "hull", "tow", default, true);
            var design = build.Design with { Parts = [.. build.Design.Parts, trailer] };
            var tow = new BattleUnit(scenario.Actors[0].Side, scenario.Vehicles[0],
                build with { Design = design }, terrain)
                { Position = new(21.5, 40, terrain.HeightAt(new(21.5, 40))) };
            double radius = double.Hypot(profile.LengthM, profile.WidthM) / 2;
            Obstacle post = new(new(19.25 - radius - .1, 40), .1, 2);
            var step = GroundMotion.Propose(tow.Pose, new(20, 40), terrain, build.Drive, 240, 1_000_000,
                design, [post], reverse: true);
            tow.Path = GroundMotion.Path(tow.Position, step, terrain);
            now += Contacts.Limit([tow], terrain, step.IntervalUs, [post]);
            (tow.Position, tow.Velocity) = (tow.Path.End, tow.Path.After);
            Contacts.Resolve([tow], terrain, now, journal, [post]);
            double vx = tow.Path.After.X;
            double expected = profile.Resistance.Contact.Damage((tow.Mass + kg) * vx * vx * 1.01);
            double loss = profile.Resistance.Durability - tow.Payload.Capture().Parts[trailer.Id].Durability;
            Check.That(tow.Contact.Blocked && tow.Load == center.Load && Health(tow) == before &&
                Math.Abs(tow.World(trailer.Id).X - 19.25) < 1e-8 && Math.Abs(loss - expected) < 1e-8,
                "A rigid hitch includes tow mass once in impact, but speed on the trailer's own slope determines its hit.");
        }

        // A second body is exactly at the end of the rail. A simultaneous
        // release changes effective mass and which bodies the stop affects.
        foreach (bool release in new[] { true, false })
        {
            var carrier = Unit("base", 20);
            var craft = Unit("rail", 20, 2);
            var other = Unit("blocker", 26, 2);
            craft.Launch.Mount = new("base", new(0, 0, 2), 35, 3, new(100, 2, 1, 10), release ? 4 : 5);
            carrier.Path = new(carrier.Position, carrier.Position, default, default, 2_000_000);
            other.Path = new(other.Position, other.Position, default, default, 2_000_000);
            craft.Path = new(craft.Position, new(24, 80, 2), new(2, 0, 0), new(2, 0, 0), 2_000_000);
            craft.LaunchStep = (4, 2);
            BattleUnit[] group = [carrier, craft, other];
            long elapsed = Contacts.Limit(group, terrain, 2_000_000, []);
            now += elapsed;
            (craft.Position, craft.Velocity) = (craft.Path.End, craft.Path.After);
            Launches.Commit(craft, journal, now);
            Contacts.Resolve(group, terrain, now, journal, []);
            double effective = craft.Mass * (release ? .5 : 2d / 3);
            double loss = build.Design.Root.Profile.Resistance.Contact.Damage(4 * effective);
            Check.That(elapsed == 2_000_000 && carrier.Contact.Blocked != release && craft.Contact.Blocked &&
                other.Contact.Blocked && Math.Abs(Health(other) - (before - loss)) < 1e-9,
                "Use post-release assembly mass and stop only bodies still attached at the instant of impact.");
        }

        // (-4, -3) is tangent to the initial offset (1.2, -1.6).
        foreach (long us in new long[] { 100_000, 1 })
        foreach (double radial in new[] { 0, 1e-6, -1e-6 })
        {
            Point at = new(44.2, 68.4), goal = new(40.2 + .6 * radial, 65.4 - .8 * radial);
            var start = new Pose(at, Math.Atan2(goal.Y - at.Y, goal.X - at.X));
            var mover = new BattleUnit(scenario.Actors[0].Side, scenario.Vehicles[0] with { Start = start },
                build, terrain) { Target = goal };
            var neighbour = new BattleUnit(scenario.Actors[1].Side,
                scenario.Vehicles[1] with { Start = new(new(43, 70), 0) }, build, terrain);
            Step([mover, neighbour], us, []);
            Check.That(radial < 0
                ? mover.Contact.Blocked && mover.Pose.Position == at && Health(neighbour) < before
                : !mover.Contact.Blocked && mover.Pose.Position != at && Health(neighbour) == before,
                $"Only inward motion at an oblique touch should stop and damage the pair ({us} µs, {radial} m).");
        }
    }
}
