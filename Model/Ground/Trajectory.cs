namespace Nrtk;

// Absolute support-frame poses and endpoint velocities (m/s, rad/s).
// Each span ends at a change of motion law. Hermite interpolation preserves
// constant acceleration, including braking to a stop and the start of a fall.
public readonly record struct Trajectory(Transform3 Start, Transform3 End,
    Transform3 Before, Transform3 After, long IntervalUs)
{
    // A steered ground span sweeps the same circle as its rigid assembly.
    // Its yaw is continuous even for a turn beyond half a revolution.
    internal (Point Pivot, Point Slope)? GroundArc { get; init; }

    public Transform3 At(double fraction)
    {
        if (fraction == 0) return Start;
        if (fraction == 1) return End;
        if (GroundArc is { } arc)
        {
            double turn = End.Yaw - Start.Yaw;
            var at = new Path2(new(Start.X, Start.Y), default, arc.Pivot, turn).At(fraction);
            double rise = arc.Slope.X * (at.X - Start.X) + arc.Slope.Y * (at.Y - Start.Y);
            return new(at.X, at.Y, Start.Z + rise, Start.Yaw + turn * fraction);
        }
        double t = fraction, s = 1 - t, seconds = IntervalUs / 1e6;
        return Interpolate(t * t * (3 - 2 * t), seconds * s * s * t, -seconds * s * t * t);
    }

    public Transform3 Velocity(double fraction)
    {
        if (GroundArc is { } arc)
        {
            var at = At(fraction);
            double rate = (End.Yaw - Start.Yaw) * 1e6 / IntervalUs;
            double x = rate * (arc.Pivot.Y - at.Y), y = rate * (at.X - arc.Pivot.X);
            return new(x, y, x * arc.Slope.X + y * arc.Slope.Y, rate);
        }
        if (fraction == 0) return Before;
        if (fraction == 1) return After;
        double t = fraction, s = 1 - t;
        return Interpolate(6 * t * s * 1e6 / IntervalUs, s * (1 - 3 * t), t * (3 * t - 2), true);
    }

    private Transform3 Interpolate(double displacement, double left, double right, bool derivative = false)
    {
        double Value(double start, double delta, double before, double after) =>
            (derivative ? 0 : start) + displacement * delta + left * before + right * after;
        return new(Value(Start.X, End.X - Start.X, Before.X, After.X),
            Value(Start.Y, End.Y - Start.Y, Before.Y, After.Y),
            Value(Start.Z, End.Z - Start.Z, Before.Z, After.Z),
            Value(Start.Yaw, Math.IEEERemainder(End.Yaw - Start.Yaw, Math.Tau), Before.Yaw, After.Yaw));
    }
}
