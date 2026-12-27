namespace Nrtk;

// One fixed assembly, capable of pivoting on the spot.
public sealed record DriveProfile(
    double SpeedMps, double TurnRadPerSec, double IdleWatts, double MaxWatts,
    double JoulesPerMeter, double JoulesPerRadian, double MassKg, double UphillEfficiency, double RadiusM)
{
    public void Validate()
    {
        double[] values = [SpeedMps, TurnRadPerSec, IdleWatts, MaxWatts,
            JoulesPerMeter, JoulesPerRadian, MassKg, UphillEfficiency, RadiusM];
        if (values.Any(v => !double.IsFinite(v) || v <= 0) || MaxWatts < IdleWatts || UphillEfficiency > 1)
            throw new ArgumentException("Invalid drive limits, dimensions or energy profile.");
    }
}

public readonly record struct GroundStep(Pose Pose, double Watts, bool Blocked, bool Reached, long IntervalUs);

public static class GroundMotion
{
    // Predict only to the next change of motion, terrain or contact. The caller
    // shortens the interval for shared battery exhaustion before committing it.
    public static GroundStep Propose(Pose pose, Point? target, Terrain terrain, DriveProfile drive,
        double maxWatts, long deltaUs)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(deltaUs);
        double cap = Math.Min(maxWatts, drive.MaxWatts);
        if (cap < drive.IdleWatts)
            return new(pose, 0, false, false, deltaUs);
        if (target is not Point goal || goal == pose.Position || cap == drive.IdleWatts)
            return new(pose, drive.IdleWatts, false, target == pose.Position, deltaUs);

        Point from = pose.Position;
        double heading = Math.Atan2(goal.Y - from.Y, goal.X - from.X);
        double turn = Math.IEEERemainder(heading - pose.Heading, Math.Tau);
        if (Math.Abs(turn) > 1e-9)
        {
            var step = Limit(Math.Abs(turn), drive.TurnRadPerSec, drive.JoulesPerRadian);
            double angle = step.Done ? heading : pose.Heading + turn * step.Fraction;
            return new(new(from, angle), step.Watts, false, false, step.TimeUs);
        }

        var (end, blocked) = terrain.FirstLeg(from, goal, drive.RadiusM);
        if (blocked && from.DistanceTo(end) < 1e-9)
            return new(pose, drive.IdleWatts, true, false, deltaUs);

        bool rough = terrain.IsRough(new((from.X + end.X) / 2, (from.Y + end.Y) / 2));
        double rise = terrain.HeightAt(end) - terrain.HeightAt(from);
        double path = double.Hypot(from.DistanceTo(end), rise);
        double cost = drive.JoulesPerMeter * (rough ? 2 : 1)
            + drive.MassKg * 9.81 * Math.Max(0, rise) / (drive.UphillEfficiency * path);
        var move = Limit(path, drive.SpeedMps * (rough ? 0.5 : 1), cost);
        var position = move.Done ? end :
            new Point(from.X + (end.X - from.X) * move.Fraction, from.Y + (end.Y - from.Y) * move.Fraction);
        return new(new(position, heading), move.Watts, move.Done && blocked, position == goal, move.TimeUs);

        // A metre of travel and a radian of rotation both have linear cost.
        // Round only the event time up, paying variable energy for actual work.
        (long TimeUs, double Fraction, double Watts, bool Done) Limit(double work, double rate, double unitCost)
        {
            double speed = Math.Min(rate, (cap - drive.IdleWatts) / unitCost);
            double requiredUs = work / speed * 1_000_000;
            // Ignore sub-nanosecond coordinate drift at exact time boundaries.
            double eventUs = Math.Max(1, Math.Ceiling(requiredUs - 0.0001));
            bool done = eventUs <= deltaUs;
            long us = done ? (long)eventUs : deltaUs;
            double fraction = done ? 1 : us / requiredUs;
            double watts = drive.IdleWatts + unitCost * work * fraction * 1_000_000 / us;
            return (us, fraction, Math.Min(cap, watts), done);
        }
    }
}
