namespace Nrtk;

internal static partial class Contacts
{
    // Swept cylinders, in relative coordinates. A blocking interval has
    // interior in both XY and Z. A sensor/field trigger includes mere touch.
    internal const double Precision = 1e-7;

    private static double? Cylinder(Transform3 from, Transform3 to, double radius,
        double below, double above, bool trigger)
    {
        double dx = to.X - from.X, dy = to.Y - from.Y, dz = to.Z - from.Z;
        double length2 = dx * dx + dy * dy;
        double enter = 0, leave = double.PositiveInfinity;
        if (length2 == 0)
        {
            double gap = double.Hypot(from.X, from.Y) - radius;
            if (trigger ? gap > Precision : gap >= -Precision) return null;
        }
        else
        {
            double cross = from.X * dy - from.Y * dx;
            double d = radius * radius * length2 - cross * cross;
            if (trigger ? d < 0 : d <= 0) return null;
            double projection = -from.X * dx - from.Y * dy;
            // Only a chord ending no closer may slide past a roundoff overlap.
            // The displacement along the initial normal is projection / distance.
            // Allow endpoint subtraction noise (~1e-13 m at map scale), not Precision.
            if (!trigger && 2 * projection <= length2)
            {
                double distance = double.Hypot(from.X, from.Y);
                if (distance - radius >= -Precision && projection <= distance * 1e-13) return null;
            }
            double root = Math.Sqrt(d);
            enter = Math.Max(enter, (projection - root) / length2);
            leave = (projection + root) / length2;
        }
        if (dz == 0)
        {
            double gap = Math.Max(from.Z - above, -below - from.Z);
            if (trigger ? gap > Precision : gap >= -Precision) return null;
        }
        else
        {
            // Apply the same rule only to the face we are leaving.
            if (!trigger && (dz > 0 ? from.Z - above : -below - from.Z) >= -Precision) return null;
            double a = (-below - from.Z) / dz, b = (above - from.Z) / dz;
            enter = Math.Max(enter, Math.Min(a, b));
            leave = Math.Min(leave, Math.Max(a, b));
        }
        if (enter > 1 + 1e-9 || (trigger ? enter > leave : enter >= leave - 1e-10)) return null;
        return Math.Min(enter, 1);
    }

    private static Transform3 Minus(Transform3 a, Transform3 b) => new(a.X - b.X, a.Y - b.Y, a.Z - b.Z);

    // Chords classify entire intervals, including crossings with two clear
    // endpoints. Bound their error by the maximum second derivative / 8;
    // split only an interval whose expanded chord could actually hit.
    private static double Curvature(Trajectory path, double offset)
    {
        if (path.GroundArc is { } arc)
        {
            double radius = double.Hypot(path.Start.X - arc.Pivot.X, path.Start.Y - arc.Pivot.Y) + offset;
            double angle = path.End.Yaw - path.Start.Yaw;
            return radius * angle * angle * Math.Max(1, double.Hypot(arc.Slope.X, arc.Slope.Y)) / 8;
        }
        double seconds = path.IntervalUs / 1e6;
        double Bound(double delta, double left, double right)
        {
            double a = 6 * delta - seconds * (4 * left + 2 * right);
            double b = -6 * delta + seconds * (2 * left + 4 * right);
            return Math.Max(Math.Abs(a), Math.Abs(b));
        }
        var d = Minus(path.End, path.Start);
        var v = path.Before;
        var w = path.After;
        double bound = Bound(d.X, v.X, w.X) + Bound(d.Y, v.Y, w.Y) + Bound(d.Z, v.Z, w.Z);
        if (offset != 0)
        {
            double turn = Math.IEEERemainder(path.End.Yaw - path.Start.Yaw, Math.Tau);
            double rate = Math.Max(Math.Abs(v.Yaw), Math.Abs(w.Yaw)) * seconds;
            rate = Math.Max(rate, Math.Abs(3 * turn - (v.Yaw + w.Yaw) * seconds));
            bound += offset * (Bound(turn, v.Yaw, w.Yaw) + rate * rate);
        }
        return bound / 8;
    }

    private static double? Sweep(Func<double, Transform3> point, double radius, double below,
        double above, double error, bool trigger = false)
    {
        return Visit(0, 1, point(0), point(1), error);

        double? Visit(double start, double end, Transform3 a, Transform3 b, double margin)
        {
            if (margin <= Precision / 4)
            {
                var t = Cylinder(a, b, radius, below, above, trigger);
                return t == null ? null : start + (end - start) * t;
            }
            if (Cylinder(a, b, radius + margin, below + margin, above + margin, true) == null) return null;
            double mid = (start + end) / 2;
            var m = point(mid);
            return Visit(start, mid, a, m, margin / 4) ?? Visit(mid, end, m, b, margin / 4);
        }
    }

    internal static double? Entry(Trajectory path, Obstacle body, Terrain terrain,
        double radius = 0, double height = 0)
    {
        var origin = new Transform3(body.Center.X, body.Center.Y, body.Bottom(terrain));
        return Sweep(t => Minus(path.At(t), origin), radius + body.Radius, height, body.Height,
            Curvature(path, 0), true);
    }
}
