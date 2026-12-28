namespace Nrtk;

// A straight segment or an arc around a fixed pivot. Fractions refer to the
// same time on every part of a rigid assembly, including its trailer.
internal readonly record struct Path2(Point From, Point Delta, Point Pivot, double Turn)
{
    public Point At(double t)
    {
        if (Turn == 0) return new(From.X + t * Delta.X, From.Y + t * Delta.Y);
        var (sin, cos) = Math.SinCos(t * Turn);
        double x = From.X - Pivot.X, y = From.Y - Pivot.Y;
        return new(Pivot.X + x * cos - y * sin, Pivot.Y + x * sin + y * cos);
    }

    // Intersections with a line a*x + b*y = c, including the two possible
    // crossings on an arc. The same calculation clips slopes and map edges.
    public void Crossings(List<double> cuts, double a, double b, double c)
    {
        if (Turn == 0)
        {
            double t = (c - a * From.X - b * From.Y) / (a * Delta.X + b * Delta.Y);
            if (t is > 0 and < 1) cuts.Add(t);
            return;
        }
        var (u, v) = OrbitProjection(new(a, b));
        ArcCrossings(cuts, u, v, c - a * Pivot.X - b * Pivot.Y);
    }

    public (double Cos, double Sin) OrbitProjection(Point slope)
    {
        double x = From.X - Pivot.X, y = From.Y - Pivot.Y;
        return (slope.X * x + slope.Y * y, slope.Y * x - slope.X * y);
    }

    public void ArcCrossings(List<double> cuts, double u, double v, double height)
    {
        double ratio = height / double.Hypot(u, v);
        if (!(Math.Abs(ratio) < 1)) return; // tangent or disjoint
        double phase = Math.Atan2(v, u), half = Math.Acos(ratio);
        double turn = Turn;
        Add(phase - half);
        Add(phase + half);

        void Add(double angle)
        {
            double travel = Math.CopySign(1, turn) * angle;
            if (travel < 0) travel += Math.Tau;
            double t = travel / Math.Abs(turn);
            if (t is > 0 and < 1) cuts.Add(t);
        }
    }

    public void Crossings(List<double> cuts, Point center, double radius)
    {
        if (Turn != 0)
        {
            // Subtract the orbit and obstacle circle equations.
            double x = center.X - Pivot.X, y = center.Y - Pivot.Y;
            double r = From.DistanceTo(Pivot);
            Crossings(cuts, x, y, x * Pivot.X + y * Pivot.Y + (r * r + x * x + y * y - radius * radius) / 2);
        }
        else
        {
            double dx = center.X - From.X, dy = center.Y - From.Y;
            double projection = dx * Delta.X + dy * Delta.Y;
            double cross = dx * Delta.Y - dy * Delta.X;
            double length2 = Delta.X * Delta.X + Delta.Y * Delta.Y;
            double discriminant = radius * radius * length2 - cross * cross;
            if (discriminant <= 0) return;
            double root = Math.Sqrt(discriminant);
            double enter = (projection - root) / length2, exit = (projection + root) / length2;
            if (enter is > 0 and < 1) cuts.Add(enter);
            if (exit is > 0 and < 1) cuts.Add(exit);
        }
    }
}

public sealed record Obstacle(Point Center, double Radius, double Height, double? BaseZ = null)
{
    public static Obstacle From(Transform3 world, PartProfile profile) =>
        new(new(world.X, world.Y), double.Hypot(profile.LengthM, profile.WidthM) / 2,
            profile.HeightM, world.Z - profile.HeightM / 2);

    internal double Bottom(Terrain terrain) => BaseZ ?? terrain.HeightAt(Center);

    public bool Overlaps(Obstacle other, Terrain terrain) =>
        Center.DistanceTo(other.Center) < Radius + other.Radius - 1e-9 &&
        Bottom(terrain) < other.Bottom(terrain) + other.Height - 1e-9 &&
        other.Bottom(terrain) < Bottom(terrain) + Height - 1e-9;
}

public sealed partial class Terrain
{
    public bool CanStand(Obstacle body, IReadOnlyList<Obstacle>? obstacles = null) =>
        CanStand(body, obstacles, out _);

    internal bool CanStand(Obstacle body, IReadOnlyList<Obstacle>? obstacles, out Obstacle? blocker)
    {
        blocker = null;
        if (!InBounds(body.Center, body.Radius)) return false;
        blocker = Obstacles.FirstOrDefault(o => o.Overlaps(body, this))
            ?? obstacles?.FirstOrDefault(o => o.Overlaps(body, this));
        return blocker == null;
    }

    private bool InBounds(Point p, double r) =>
        p.X >= r - 1e-9 && p.X <= Width - r + 1e-9 && p.Y >= r - 1e-9 && p.Y <= Height - r + 1e-9;

    // Articulation moves either around a fixed axis or vertically.
    public double Sweep(Obstacle body, Point pivot, double turn, double lift,
        IReadOnlyList<Obstacle>? obstacles = null)
    {
        if (lift != 0 && turn != 0) throw new ArgumentException("Ожидается поворот или подъём.");
        // A clear first revolution repeats the same empty orbit.
        double arc = Math.Clamp(turn, -Math.Tau, Math.Tau);
        var path = new Path2(body.Center, default, pivot, arc);
        var vertical = new Path2(default, new(lift, 0), default, 0);
        double fraction = Sweep(body, path, vertical, new(1, 0), obstacles, 1, turn != 0);
        return arc == turn || fraction == 1 ? fraction : fraction * arc / turn;
    }

    // Within one terrain triangle height varies linearly with support XY.
    // Split at every possible change of overlap, then test the open intervals.
    // A tangent or movement away from existing contact remains permissible.
    internal double Sweep(Obstacle body, Path2 path, Path2 support, Point slope,
        IReadOnlyList<Obstacle>? obstacles, double limit, bool checkGround)
    {
        var cuts = new List<double> { 0, limit };
        path.Crossings(cuts, 1, 0, body.Radius);
        path.Crossings(cuts, 1, 0, Width - body.Radius);
        path.Crossings(cuts, 0, 1, body.Radius);
        path.Crossings(cuts, 0, 1, Height - body.Radius);
        double z = body.Bottom(this);
        double origin = slope.X * support.From.X + slope.Y * support.From.Y;
        foreach (var other in Obstacles) Add(other);
        if (obstacles != null)
            foreach (var other in obstacles) Add(other);

        if (checkGround) AddGroundCuts();
        cuts.Sort();
        for (int i = 1; i < cuts.Count && cuts[i - 1] < limit; i++)
        {
            double t = (cuts[i - 1] + cuts[i]) / 2;
            Point p = support.At(t);
            var current = body with { Center = path.At(t), BaseZ = z + slope.X * p.X + slope.Y * p.Y - origin };
            if (!CanStand(current, obstacles) || checkGround &&
                current.Bottom(this) < ContactHeight(current.Center, current.Bottom(this)) - 1e-9) return cuts[i - 1];
        }
        return limit;

        // The load can cross a triangle edge before its support. On each
        // face their height difference is linear, or sinusoidal in a turn.
        void AddGroundCuts()
        {
            var faces = SurfaceCuts(path);
            faces.Add(0);
            faces.Add(limit);
            faces.Sort();
            for (int i = 1; i < faces.Count && faces[i - 1] < limit; i++)
            {
                var sample = path.At((faces[i - 1] + faces[i]) / 2);
                if (!Contains(sample)) continue; // clipped separately at the map edge
                var grade = SlopeAt(sample);
                double gap = z - ContactHeight(sample, z) + grade.X * (sample.X - path.From.X)
                    + grade.Y * (sample.Y - path.From.Y);
                if (path.Turn == 0)
                {
                    double rate = (grade.X - slope.X) * path.Delta.X + (grade.Y - slope.Y) * path.Delta.Y;
                    double t = gap / rate;
                    if (t > faces[i - 1] && t < faces[i]) cuts.Add(t);
                }
                else
                {
                    var (a, b) = path.OrbitProjection(grade);
                    var (c, d) = support.OrbitProjection(slope);
                    path.ArcCrossings(cuts, a - c, b - d, gap + a - c);
                }
            }
            cuts.AddRange(faces);
        }

        void Add(Obstacle other)
        {
            path.Crossings(cuts, other.Center, body.Radius + other.Radius);
            double dz = other.Bottom(this) - z + origin;
            support.Crossings(cuts, slope.X, slope.Y, dz - body.Height);
            support.Crossings(cuts, slope.X, slope.Y, dz + other.Height);
        }
    }
}
