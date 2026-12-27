namespace Nrtk;

// Both a start and a landing roll use horizontal speed along the body's heading.
// A span ends at the first stop, speed threshold, surface change or rail exit.
internal readonly record struct RunSpan(double Distance, double Speed, long IntervalUs)
{
    public static RunSpan Advance(double speed, double acceleration, long us,
        double limit = double.PositiveInfinity, double length = double.PositiveInfinity)
    {
        if (speed == 0 && acceleration <= 0) return new(0, 0, us);
        double time = us / 1e6;
        if (acceleration > 0 || speed > limit && acceleration < 0)
            time = Math.Min(time, (limit - speed) / acceleration);
        else if (acceleration < 0)
            time = Math.Min(time, -speed / acceleration);

        double end = Math.Max(0, speed + acceleration * time);
        if (Math.Abs(end - limit) < 1e-10) end = limit;
        if (end < 1e-10 && acceleration < 0) end = 0;
        double distance = .5 * (speed + end) * time;
        if (distance >= length || distance > 0 && length - distance <= 1e-12 * distance)
        {
            distance = length;
            end = Math.Sqrt(Math.Max(0, speed * speed + 2 * acceleration * distance));
            time = 2 * distance / (speed + end);
        }
        return new(distance, end, Math.Max(1, (long)Math.Ceiling(time * 1e6 - 1e-6)));
    }
}

internal static class SurfaceRun
{
    public static Trajectory Propose(Terrain terrain, Transform3 start, double speed, double acceleration,
        long intervalUs, double limit = double.PositiveInfinity)
    {
        var span = RunSpan.Advance(speed, acceleration, intervalUs, limit);
        var (sin, cos) = Math.SinCos(start.Yaw);
        Path2 path = new(new(start.X, start.Y), new(span.Distance * cos, span.Distance * sin), default, 0);
        double cut = terrain.SurfaceLimit(path);
        if (cut < 1)
            span = RunSpan.Advance(speed, acceleration, intervalUs, limit, span.Distance * cut);

        Point slope = terrain.SlopeAt(path.At(cut / 2));
        double grade = slope.X * cos + slope.Y * sin;
        Transform3 Along(double v) => new(cos * v, sin * v, grade * v);
        var delta = Along(span.Distance);
        Transform3 end = new(start.X + delta.X, start.Y + delta.Y, start.Z + delta.Z, start.Yaw);
        return new(start, end, Along(speed), Along(span.Speed), span.IntervalUs);
    }
}
