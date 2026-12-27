namespace Nrtk;

static class GroundChecks
{
    public static void Run()
    {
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

        // 5 Wh source, 20 W radio, 212.8 W drive on rough level ground.
        var power = new Equipment(new(new(18_000_000_000, 500), 20, 1, 1, 1));
        var pose = new Pose(new(80, 40), Math.PI / 2);
        long elapsed = 0;
        while (power.Available(FunctionKind.Drive) && elapsed < 90_000_000)
        {
            int radio = power.RadioWatts(true);
            GroundStep Step(long us) => GroundMotion.Propose(pose, new(80, 120), terrain, drive,
                power.DriveLimitWatts(radio), us);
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
    }
}
