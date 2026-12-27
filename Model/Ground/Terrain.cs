namespace Nrtk;

public sealed record Obstacle(Point Center, double Radius, double Height);

public sealed class Terrain
{
    public const string Id = "valley-1";

    // Heights in metres at 20 m spacing, north to south. The diagonal of each
    // square runs from its NE corner to its SW corner. Each triangle is planar.
    private const int Grid = 20;
    private static readonly int[,] Heights =
    {
        { 3,  6, 4, 2, 0, 2,  4,  3, 1 },
        { 5, 11, 8, 3, 0, 4,  8,  5, 2 },
        { 2,  4, 5, 1, 0, 2,  6, 10, 6 },
        { 0,  1, 1, 0, 0, 0,  1,  1, 2 },
        { 0,  0, 0, 0, 0, 0,  0,  0, 0 },
        { 1,  1, 0, 0, 0, 0,  1,  1, 0 },
        { 3,  5, 8, 3, 0, 1,  4,  6, 3 },
        { 1,  4, 9, 6, 0, 3, 11,  7, 2 },
        { 1,  2, 4, 3, 0, 1,  5,  3, 1 }
    };

    public double Width => (Heights.GetLength(1) - 1) * Grid;
    public double Height => (Heights.GetLength(0) - 1) * Grid;

    public IReadOnlyList<Obstacle> Obstacles { get; } = Array.AsReadOnly<Obstacle>(
    [
        new(new(30, 40), 4, 5), new(new(38, 43), 2, 4), new(new(57, 58), 5, 6),
        new(new(112, 35), 6, 7), new(new(125, 55), 3, 4), new(new(132, 58), 2, 3),
        new(new(17, 111), 3, 5), new(new(46, 120), 6, 6), new(new(53, 114), 2, 3),
        new(new(101, 105), 4, 5), new(new(128, 132), 5, 6), new(new(137, 129), 3, 5)
    ]);

    private const int RoughStart = 70, RoughEnd = 90;
    private static readonly int[] RoughEdges = [RoughStart, RoughEnd];
    public bool IsRough(Point p) => p.X is >= RoughStart and <= RoughEnd;
    public bool Contains(Point p) => p.X >= 0 && p.X <= Width && p.Y >= 0 && p.Y <= Height;

    public bool CanStand(Point p, double radius) =>
        radius >= 0 && p.X >= radius && p.X <= Width - radius && p.Y >= radius && p.Y <= Height - radius
        && Obstacles.All(o => p.DistanceTo(o.Center) >= radius + o.Radius - 1e-9);

    public double HeightAt(Point p)
    {
        if (!Contains(p))
            throw new ArgumentOutOfRangeException(nameof(p));

        int x = Math.Min((int)(p.X / Grid), Heights.GetLength(1) - 2);
        int y = Math.Min((int)(p.Y / Grid), Heights.GetLength(0) - 2);
        double u = p.X / Grid - x;
        double v = p.Y / Grid - y;
        return u + v <= 1
            ? (1 - u - v) * Heights[y, x] + u * Heights[y, x + 1] + v * Heights[y + 1, x]
            : (u + v - 1) * Heights[y + 1, x + 1] + (1 - u) * Heights[y + 1, x] + (1 - v) * Heights[y, x + 1];
    }

    public bool HasLineOfSight(Point from, Point to, double fromHeight = 1, double toHeight = 1)
    {
        if (!Contains(from) || !Contains(to) || !(fromHeight > 0 && toHeight > 0))
            return false;
        double start = HeightAt(from) + fromHeight, end = HeightAt(to) + toHeight;
        double Ray(double t) => start + (end - start) * t;

        // Within each triangle the clearance is linear. Its minimum is at an end.
        foreach (double t in Crossings(from, to))
            if (Ray(t) <= HeightAt(Along(from, to, t)))
                return false;

        foreach (var o in Obstacles)
            if (Intersect(from, to, o.Center, o.Radius, out double enter, out double exit)
                && Math.Min(Ray(enter), Ray(exit)) <= HeightAt(o.Center) + o.Height)
                return false;
        return true;
    }

    // The circular footprint also covers in-place turns. Sweep its centre against
    // the map inset and expanded cylinders. Never slide or choose a detour.
    internal (Point End, bool Blocked) FirstLeg(Point from, Point to, double radius)
    {
        double stop = 1;
        if (to.X < radius || to.X > Width - radius)
            stop = (Math.Clamp(to.X, radius, Width - radius) - from.X) / (to.X - from.X);
        if (to.Y < radius || to.Y > Height - radius)
            stop = Math.Min(stop, (Math.Clamp(to.Y, radius, Height - radius) - from.Y) / (to.Y - from.Y));
        foreach (var o in Obstacles)
            if (Intersect(from, to, o.Center, o.Radius + radius, out double enter, out _))
                stop = Math.Min(stop, enter);

        double leg = stop;
        foreach (double t in Crossings(from, to))
            leg = Math.Min(leg, t);
        Point end = Along(from, to, leg);
        // A grid crossing at the destination can round just short of it.
        // Snap only an unobstructed leg, never a physical contact.
        if (stop == 1 && leg < 1 && end.DistanceTo(to) < 1e-9)
            end = to;
        return (end, stop < 1 && leg == stop);
    }

    private static Point Along(Point a, Point b, double t) =>
        t == 1 ? b : new(a.X + (b.X - a.X) * t, a.Y + (b.Y - a.Y) * t);

    // Fractions of the segment at changes of slope or ground type. Ignore a
    // crossing at the origin, including roundoff after the preceding leg.
    private IEnumerable<double> Crossings(Point a, Point b)
    {
        for (int line = Grid; line < Width + Height; line += Grid)
        {
            double tx = (line - a.X) / (b.X - a.X);
            double ty = (line - a.Y) / (b.Y - a.Y);
            double td = (line - a.X - a.Y) / (b.X - a.X + b.Y - a.Y);
            if (tx is > 1e-10 and < 1) yield return tx;
            if (ty is > 1e-10 and < 1) yield return ty;
            if (td is > 1e-10 and < 1) yield return td;
        }
        foreach (int edge in RoughEdges)
        {
            double t = (edge - a.X) / (b.X - a.X);
            if (t is > 1e-10 and < 1) yield return t;
        }
    }

    private static bool Intersect(Point a, Point b, Point center, double radius, out double enter, out double exit)
    {
        double dx = b.X - a.X, dy = b.Y - a.Y;
        double x = center.X - a.X, y = center.Y - a.Y;
        double length2 = dx * dx + dy * dy;
        double projection = dx * x + dy * y;
        double cross = dx * y - dy * x;
        double discriminant = radius * radius * length2 - cross * cross;
        if (discriminant <= 0 || (projection <= 0 && x * x + y * y >= radius * radius - 1e-9))
        {
            enter = exit = 0;
            return false; // miss, tangent or moving away from contact
        }
        double root = Math.Sqrt(discriminant);
        enter = Math.Max(0, (projection - root) / length2);
        exit = Math.Min(1, (projection + root) / length2);
        return enter < exit;
    }
}
