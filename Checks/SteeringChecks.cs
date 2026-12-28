namespace Nrtk;

static class SteeringChecks
{
    public static void Run()
    {
        var terrain = new Terrain();
        var drive = new DriveProfile(2, 1, 40, 500, 72, 32, 30, .8, .1, MinRadiusM: 2);
        var start = new Pose(new(50, 84), 0);
        var goal = new Point(52, 88);
        GroundStep Step(Pose pose, long us, double cap = 500) =>
            GroundMotion.Propose(pose, goal, terrain, drive, cap, us);
        var bend = Step(start, 2_000_000);
        var finish = Step(bend.Pose, 2_000_000);
        Check.That(!bend.Blocked && !bend.Reached && bend.IntervalUs == 1_570_797 &&
            bend.Pose.Position == new Point(52, 86) && bend.Pose.Heading == Math.PI / 2 &&
            finish.Reached && finish.IntervalUs == 1_000_000 && finish.Pose.Position == goal,
            "Reach the tangent after a quarter turn, then follow the straight leg without another rotation.");
        var arc = GroundMotion.Path(new(50, 84, 0), bend, terrain);
        var mid = arc.At(.5);
        Check.That(Math.Abs(mid.X - 50 - Math.Sqrt(2)) < 1e-10 && Math.Abs(mid.Y - 86 + Math.Sqrt(2)) < 1e-10 &&
            arc.Before.X > 1.99 && arc.Before.Y == 0 && arc.After.Y > 1.99 && arc.After.X == 0,
            "Contacts must follow the circle and inherit its tangent velocity, including between clear endpoints.");
        var post = new Obstacle(new(mid.X, mid.Y), .05, 1);
        var hit = GroundMotion.Propose(start, goal, terrain, drive, 500, 2_000_000, obstacles: [post]);
        var entry = Contacts.Entry(arc, post, terrain, drive.RadiusM, 1);
        Check.That(entry is double t && Math.Abs(t * bend.Pose.Heading - hit.Pose.Heading) < 1e-7,
            "The continuous contact detector and the static terrain sweep must agree on the first obstruction.");
        var hold = GroundMotion.Propose(hit.Pose, goal, terrain, drive, 500, 100_000, obstacles: [post]);
        Check.That(hit.Blocked && Math.Abs(hit.Pose.Position.DistanceTo(post.Center) - .15) < 1e-9 &&
            hold.Blocked && hold.Pose == hit.Pose && hold.Watts == 40, "Stop at first arc contact and pay only idle while blocked.");

        var reverse = GroundMotion.Propose(start, new(48, 88), terrain, drive, 500, 2_000_000, reverse: true);
        Check.That(reverse.IntervalUs == bend.IntervalUs && reverse.Pose.Position == new Point(48, 86) &&
            Math.Abs(reverse.Pose.Heading + Math.PI / 2) < 1e-10, "Backing up mirrors the bend without facing forward.");
        var tight = GroundMotion.Propose(start, new(51, 86), terrain, drive, 500, 2_000_000);
        var exact = GroundMotion.Propose(start, new(52, 86), terrain, drive, 500, 2_000_000);
        Check.That(tight.Blocked && tight.Pose == start && tight.Watts == 40 && exact.Reached &&
            exact.Pose == bend.Pose, "A non-pivot drive cannot reach inside its circle but can finish right on it.");

        // At 128 W only 88 W remains for 72 J/m and 32 J/rad. At radius 2 this yields 1 m/s and .5 rad/s.
        var limited = Step(start, 1_000_000, 128);
        var first = Step(start, 312_471, 128);
        var second = Step(first.Pose, 687_529, 128);
        Check.That(Math.Abs(limited.Pose.Heading - .5) < 1e-10 && Math.Abs(limited.Watts - 128) < 1e-9 &&
            Math.Abs(limited.Pose.Position.X - 50 - 2 * Math.Sin(.5)) < 1e-10 &&
            Math.Abs(limited.Pose.Position.Y - 86 + 2 * Math.Cos(.5)) < 1e-10 &&
            second.Pose.Position.DistanceTo(limited.Pose.Position) < 1e-10 &&
            Math.Abs(limited.Pose.Heading - second.Pose.Heading) < 1e-10 &&
            Math.Abs(first.Watts * first.IntervalUs + second.Watts * second.IntervalUs - 128e6) < .001 &&
            Step(start, 1_000_000, 40).Pose == start, "A power cut scales both rates together, independent of clock cuts.");
        var slow = GroundMotion.Propose(start, goal, terrain, drive with { SpeedMps = 1 }, 500, 1_000_000);
        var yaw = GroundMotion.Propose(start, goal, terrain, drive with { TurnRadPerSec = .5 }, 500, 1_000_000);
        Check.That(slow.Pose == yaw.Pose && slow.Pose.Position.DistanceTo(limited.Pose.Position) < 1e-10 &&
            Math.Abs(slow.Pose.Heading - .5) < 1e-10,
            "Translation and yaw limits each bound speed along the same arc.");

        var behind = new Point(48, 84);
        var around = GroundMotion.Propose(start, behind, terrain, drive, 500, 6_000_000);
        var straight = GroundMotion.Propose(around.Pose, behind, terrain, drive, 500, 6_000_000);
        Check.That(around.Pose.Heading > Math.PI && straight.Reached && straight.Pose.Position == behind,
            "A target behind needs a long forward bend and a tangent instead of implicit reverse.");

        // A rising right-hand bend stays on one inclined triangle.
        var incline = new Pose(new(5, 5), 0);
        GroundStep Climb(Pose pose, long us) => GroundMotion.Propose(pose, new(7, 9), terrain, drive, 200, us);
        var both = Climb(incline, 1_000_000);
        var before = Climb(incline, 432_167);
        var after = Climb(before.Pose, 567_833);
        Check.That(both.Pose.Position.DistanceTo(after.Pose.Position) < 1e-9 &&
            both.Pose.Heading is > .5 and < .6 && Math.Abs(both.Watts - 200) < 1e-9,
            "Cutting a climbing turn cannot change its progress.");
        var grade = drive with { MaxGrade = .16 };
        var rim = GroundMotion.Propose(incline, new(7, 9), terrain, grade, 500, 1_000_000);
        var stopped = GroundMotion.Propose(rim.Pose, new(7, 9), terrain, grade, 500, 1_000_000);
        Check.That(rim.Pose.Heading is > .1 and < .2 && stopped.Blocked && stopped.Pose == rim.Pose,
            "A tightening longitudinal grade limit ends the moving turn at the last passable heading.");
    }
}
