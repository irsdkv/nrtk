namespace Nrtk;

public sealed partial class Terrain
{
    public double Width => (heights.GetLength(1) - 1) * Grid;
    public double Height => (heights.GetLength(0) - 1) * Grid;

    public bool Contains(Point p) => p.X >= 0 && p.X <= Width && p.Y >= 0 && p.Y <= Height;

    public SurfaceKind SurfaceAt(Point p)
    {
        if (!Contains(p)) throw new ArgumentOutOfRangeException(nameof(p));
        for (int i = Surfaces.Count - 1; i >= 0; i--)
            if (Surfaces[i].Contains(p)) return Surfaces[i].Kind;
        return SurfaceKind.Soil;
    }

    public bool IsRough(Point p) => SurfaceAt(p) == SurfaceKind.Rough;
    public bool HasSupport(Point p) => Contains(p) && gap?.Contains(p) != true;

    internal bool AtRim(Point p, double tolerance = 1e-9)
    {
        if (gap == null) return false;
        double inset = Math.Min(Math.Min(p.X - gap.X, gap.X + gap.Width - p.X),
            Math.Min(p.Y - gap.Y, gap.Y + gap.Height - p.Y));
        return Math.Abs(inset) <= tolerance;
    }

    // Both the upper lip and the floor meet the same vertical face. Placement
    // defaults to the top, but an existing body can move along the wall below.
    internal double ContactHeight(Point p, double bottom)
    {
        double deck = DeckHeightAt(p);
        return gap?.Contains(p) == true || bottom < deck - Contacts.Precision && AtRim(p)
            ? deck - GapDepth : deck;
    }

    public bool CanStand(Point p, double radius) =>
        radius >= 0 && p.X >= radius && p.X <= Width - radius && p.Y >= radius && p.Y <= Height - radius
        && Obstacles.All(o => p.DistanceTo(o.Center) >= radius + o.Radius - 1e-9);

    public double HeightAt(Point p) => DeckHeightAt(p) - (gap?.Contains(p) == true ? GapDepth : 0);

    // Each square is split into planar triangles along its NE–SW diagonal.
    public double DeckHeightAt(Point p)
    {
        if (!Contains(p))
            throw new ArgumentOutOfRangeException(nameof(p));

        int x = Math.Min((int)(p.X / Grid), heights.GetLength(1) - 2);
        int y = Math.Min((int)(p.Y / Grid), heights.GetLength(0) - 2);
        double u = p.X / Grid - x;
        double v = p.Y / Grid - y;
        return u + v <= 1
            ? (1 - u - v) * heights[y, x] + u * heights[y, x + 1] + v * heights[y + 1, x]
            : (u + v - 1) * heights[y + 1, x + 1] + (1 - u) * heights[y + 1, x] + (1 - v) * heights[y, x + 1];
    }

    internal Point SlopeAt(Point p)
    {
        int x = Math.Min((int)(p.X / Grid), heights.GetLength(1) - 2);
        int y = Math.Min((int)(p.Y / Grid), heights.GetLength(0) - 2);
        int shift = p.X / Grid - x + p.Y / Grid - y <= 1 ? 0 : 1;
        return new((heights[y + shift, x + 1] - heights[y + shift, x]) / (double)Grid,
            (heights[y + 1, x + shift] - heights[y, x + shift]) / (double)Grid);
    }

    internal double SurfaceLimit(Path2 path) =>
        SurfaceCuts(path).Where(t => t > 1e-10).DefaultIfEmpty(1).Min();

    // Fractions of a segment or arc at changes of slope or ground type.
    internal List<double> SurfaceCuts(Path2 path)
    {
        var cuts = new List<double>();
        if (path.Turn != 0 && path.From == path.Pivot) return cuts;
        for (int line = 0; line <= Width + Height; line += Grid)
        {
            path.Crossings(cuts, 1, 0, line);
            path.Crossings(cuts, 0, 1, line);
            path.Crossings(cuts, 1, 1, line);
        }
        foreach (var patch in Surfaces)
        {
            // Keep only the finite edges. An unrelated road elsewhere must
            // not split a motion or introduce a rounding step in its cost.
            int first = cuts.Count;
            path.Crossings(cuts, 1, 0, patch.X);
            path.Crossings(cuts, 1, 0, patch.X + patch.Width);
            path.Crossings(cuts, 0, 1, patch.Y);
            path.Crossings(cuts, 0, 1, patch.Y + patch.Height);
            for (int i = cuts.Count - 1; i >= first; i--)
            {
                var p = path.At(cuts[i]);
                if (p.X < patch.X - 1e-9 || p.X > patch.X + patch.Width + 1e-9 ||
                    p.Y < patch.Y - 1e-9 || p.Y > patch.Y + patch.Height + 1e-9)
                    cuts.RemoveAt(i);
            }
        }
        return cuts;
    }

    private static Path2 Segment(Point from, Point to) =>
        new(from, new(to.X - from.X, to.Y - from.Y), default, 0);

    // Horizontal metres along the ray. Overlapping patch areas count once.
    public double PathLength(Point from, Point to, SurfaceKind kind)
    {
        var path = Segment(from, to);
        var cuts = SurfaceCuts(path);
        cuts.Add(1);
        cuts.Sort();
        double covered = 0, last = 0;
        foreach (double t in cuts)
        {
            if (t > last && SurfaceAt(path.At((t + last) / 2)) == kind) covered += t - last;
            last = t;
        }
        return covered * from.DistanceTo(to);
    }

    public bool HasLineOfSight(Point from, Point to, double fromHeight = 1, double toHeight = 1,
        IReadOnlyList<Obstacle>? extra = null) =>
        Contains(from) && Contains(to) &&
        ClearRay(from, HeightAt(from) + fromHeight, to, HeightAt(to) + toHeight, extra);

    public bool ClearRay(Point from, double fromZ, Point to, double toZ, IReadOnlyList<Obstacle>? extra = null)
    {
        if (!Contains(from) || !Contains(to) || !(fromZ > HeightAt(from) && toZ > HeightAt(to)))
            return false;

        // Within each triangle the clearance is linear. Its minimum is at an end.
        var path = Segment(from, to);
        foreach (double t in SurfaceCuts(path))
            if (fromZ + (toZ - fromZ) * t <= HeightAt(path.At(t)) + 1e-9)
                return false;
        return Blockers(from, fromZ, to, toZ, extra) == 0;
    }

    // Solid obstructions only. Terrain occlusion is tested separately above.
    public int Blockers(Point from, double fromZ, Point to, double toZ, IReadOnlyList<Obstacle>? extra = null)
    {
        int count = 0;
        foreach (var o in Obstacles) if (Blocks(o)) count++;
        if (extra != null)
            foreach (var o in extra) if (Blocks(o)) count++;
        return count;

        bool Blocks(Obstacle o)
        {
            if (!Intersect(from, to, o.Center, o.Radius, out double enter, out double exit)) return false;
            double a = fromZ + (toZ - fromZ) * enter, b = fromZ + (toZ - fromZ) * exit;
            double bottom = o.Bottom(this);
            return Math.Min(a, b) <= bottom + o.Height && Math.Max(a, b) >= bottom;
        }
    }

    private static bool Intersect(Point a, Point b, Point center, double radius, out double enter, out double exit)
    {
        double dx = b.X - a.X, dy = b.Y - a.Y;
        double x = center.X - a.X, y = center.Y - a.Y;
        double length2 = dx * dx + dy * dy;
        enter = 0;
        exit = 1;
        if (length2 == 0) return x * x + y * y < radius * radius;
        double projection = dx * x + dy * y;
        double cross = dx * y - dy * x;
        double discriminant = radius * radius * length2 - cross * cross;
        if (discriminant <= 0) return false;
        double root = Math.Sqrt(discriminant);
        enter = Math.Max(0, (projection - root) / length2);
        exit = Math.Min(1, (projection + root) / length2);
        return enter < exit;
    }
}
