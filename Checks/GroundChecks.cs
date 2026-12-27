namespace Nrtk;

static class GroundChecks
{
    public static void Run()
    {
        var braking = new Trajectory(new(0, 0, 8), new(4, 0, 6), new(4, 0, 0), new(0, 0, -2), 2_000_000);
        Check.That(braking.At(.5) == new Transform3(3, 0, 7.5) && braking.Velocity(.5) == new Transform3(2, 0, -1),
            "Check actual position and speed between events during braking and accelerated descent.");

        var terrain = new Terrain();
        var drive = new DriveProfile(1.6, 1, 40, 500, 108, 32, 30, 0.8, 1);
        var start = new Pose(new(20, 40), 0);
        var target = new Point(40, 40);
        var hit = GroundMotion.Propose(start, target, terrain, drive, 500, 30_000_000);
        var hold = GroundMotion.Propose(hit.Pose, target, terrain, drive, 500, 100_000);
        Check.That(!terrain.HasLineOfSight(start.Position, target)
            && hit.Blocked && hit.Pose.Position == new Point(25, 40)
            && hold.Blocked && hold.Pose == hit.Pose && hold.Watts == drive.IdleWatts,
            "A swept body must stop at the same cover that hides the target and pay only idle power while blocked.");
        var pivot = GroundMotion.Propose(hit.Pose, start.Position, terrain, drive, 56, 1_000_000);
        Check.That(pivot.Pose.Position == hit.Pose.Position && pivot.Pose.Heading == 0.5 && pivot.Watts == 56,
            "The drive can turn away from cover only at its powered rate.");
        Check.That(!terrain.HasLineOfSight(new(1, 20), new(60, 20))
            && terrain.HasLineOfSight(new(1, 80), new(150, 80)),
            "The ridge must obstruct a ray that would pass through the valley.");

        var goal = new Point(24.1, 15.9); // exactly on the x + y = 40 diagonal
        var arrival = GroundMotion.Propose(new(new(24.09, 15.89), Math.PI / 4), goal, terrain, drive, 500, 100_000);
        Check.That(arrival.Reached && arrival.Pose.Position == goal && Math.Abs(arrival.Pose.Heading - Math.PI / 4) < 1e-9,
            "Arriving on a terrain seam must not leave a rounding residue that triggers another turn.");

        var design = AssemblyDesign.Standard();
        var loaded = drive with { SpeedMps = 2, FullSpeedMps = 1.2, JoulesPerMeter = 72, FullJoulesPerMeter = 144 };
        // 5 Wh source, 20 W radio, 212.8 W drive on rough level ground.
        var power = new Equipment(new(new(18_000_000_000, 500), 20, 1, 1, 1));
        var pose = new Pose(new(80, 40), Math.PI / 2);
        long elapsed = 0;
        while (power.Available(FunctionKind.Drive) && elapsed < 90_000_000)
        {
            int radio = power.RadioWatts(true);
            GroundStep Step(long us) => GroundMotion.Propose(pose, new(80, 120), terrain, loaded,
                power.DriveLimitWatts(radio), us, design);
            var step = Step(100_000);
            long interval = power.LimitInterval(step.IntervalUs, radio + step.Watts);
            step = Step(interval);
            power.Consume(interval, radio + step.Watts);
            elapsed += interval;
            pose = step.Pose;
        }
        Check.That(power.EnergyUj == 0 && Math.Abs(elapsed / 1e6 - 77.32) < 0.005
            && Math.Abs(pose.Position.Y - 40 - 61.86) < 0.005,
            "Movement must end at shared battery exhaustion, including a partial final step.");

        // Compare the same object carried on deck and on its own support.
        var crate = new Part("crate", PartTemplates.Create(PartKind.Cargo), "hull", "deck", new(0, -1.14, 0), true);
        var carried = design with { Parts = [.. design.Parts, crate] };
        var towed = carried.Move(crate.Id, "hull", "tow", default, true);
        var level = new Pose(new(55, 90), 0);
        GroundStep Travel(AssemblyDesign assembly) =>
            GroundMotion.Propose(level, new(60, 90), terrain, loaded, 500, 1_000_000, assembly);
        var edge = GroundMotion.Propose(new(new(61, 98), 0), new(65, 98), terrain, drive, 500, 5_000_000);
        var rim = GroundMotion.Path(new(61, 98, terrain.HeightAt(new(61, 98))), edge, terrain);
        Check.That(!edge.Blocked && rim.End.X == 62 && rim.After.X > 0 &&
            Math.Abs(rim.End.Z - terrain.HeightAt(edge.Pose.Position)) < 1e-9 &&
            rim.End.Z > terrain.HeightAt(new(62.1, 98)) + 1,
            "The edge ends the supported segment with its actual velocity, without lowering the body to the bottom.");
        var water = GroundMotion.Propose(new(new(72, 40), 0), new(76, 40), terrain, drive, 500, 1_000_000);
        Check.That(water.Blocked && water.Pose.Position.X == 72, "A water surface can hold an immobile unit.");

        var deck = Travel(carried);
        var mounted = GroundMotion.Propose(level, new(60, 90), terrain, loaded, 500, 1_000_000, design,
            extraLoadKg: crate.Profile.MassKg);
        Check.That(deck == mounted, "A mounted craft contributes to the same load and rolling cost as on-board mass.");
        var tow = Travel(towed);
        Check.That(Math.Abs(deck.Pose.Position.X - 56.48) < 1e-9 && Math.Abs(deck.Watts - (40 + 1.48 * 118.8)) < 1e-9
            && Math.Abs(tow.Pose.Position.X - 56.6) < 1e-9 && Math.Abs(tow.Watts - (40 + 1.6 * (108 + 24))) < 1e-9,
            "Deck load must affect interpolation once. A trailer adds its own resistance without using payload capacity.");

        // Both ends of this half-turn are clear. Only the overhang hits mid-arc.
        GroundStep Turn(AssemblyDesign assembly, Point post) =>
            GroundMotion.Propose(level, new(45, 90), terrain, loaded, 500, 4_000_000, assembly, [new(post, .05, 1)]);
        var swing = Turn(carried, new(57, 90));
        var hitch = Turn(towed, new(55, 88));
        Check.That(swing.Blocked && hitch.Blocked && swing.Pose.Position == level.Position
            && swing.Pose.Heading is > 1.3 and < 1.5 && Math.Abs(swing.Pose.Heading - hitch.Pose.Heading) < 1e-9
            && Math.Abs((hitch.Watts - swing.Watts) * hitch.IntervalUs / 1e6 - 24 * 2 * hitch.Pose.Heading) < 1e-8,
            "Check the whole pivot and pay for the actual trailer arc, even when the carrier does not translate.");

        // The same overhang clears both ends of a half-turn on the ridge,
        // but reaches the rising ground before the middle of the arc.
        var ridge = new Pose(new(20, 30), Math.PI / 2);
        var touch = GroundMotion.Propose(ridge, new(20, 25), terrain, loaded, 500, 4_000_000, carried);
        var at = GroundMotion.World(touch.Pose, terrain, carried, crate.Id);
        var retreat = GroundMotion.Propose(touch.Pose, new(20, 35), terrain, loaded, 500, 4_000_000, carried);
        Check.That(touch.Blocked && touch.Pose.Heading > 0 &&
            Math.Abs(at.Z - crate.Profile.HeightM / 2 - terrain.HeightAt(new(at.X, at.Y))) < 1e-9
            && !retreat.Blocked && retreat.Pose == ridge, "Stop at first ground contact, then allow a turn away.");
    }
}
