namespace Nrtk;

// Zero minimum radius permits pivoting. A positive radius requires translation.
// Speed and rolling cost interpolate from the unloaded
// reference assembly to its full additional capacity. Both directions use
// the same limits. Grades are rise/run; a zero rough speed forbids entry.
public sealed record DriveProfile(
    double SpeedMps, double TurnRadPerSec, double IdleWatts, double MaxWatts,
    double JoulesPerMeter, double JoulesPerRadian, double MassKg, double UphillEfficiency, double RadiusM,
    double? FullSpeedMps = null, double? FullJoulesPerMeter = null,
    double RoughSpeedFactor = 0.5, double RoughCostFactor = 2, double MaxGrade = 1, double MaxCrossGrade = 1,
    double FreeFallMps = 12, double? FullFreeFallMps = null, double MinRadiusM = 0)
{
    public void Validate()
    {
        double[] values = [SpeedMps, TurnRadPerSec, IdleWatts, MaxWatts,
            JoulesPerMeter, JoulesPerRadian, MassKg, UphillEfficiency, RadiusM, RoughCostFactor, FreeFallMps, FullFreeFallMps ?? FreeFallMps,
            FullSpeedMps ?? SpeedMps, FullJoulesPerMeter ?? JoulesPerMeter];
        double[] limits = [RoughSpeedFactor, MaxGrade, MaxCrossGrade, MinRadiusM];
        if (values.Any(v => !double.IsFinite(v) || v <= 0) || MaxWatts < IdleWatts || UphillEfficiency > 1 ||
            limits.Any(v => !double.IsFinite(v) || v < 0) || FullSpeedMps > SpeedMps || FullJoulesPerMeter < JoulesPerMeter)
            throw new ArgumentException("Проверьте скорость, расход, мощность и ограничения движителя.");
    }
}

public readonly record struct GroundStep(Pose Pose, double Watts, bool Blocked, bool Reached, long IntervalUs)
{
    internal (Point Pivot, Point Slope)? GroundArc { get; init; }
}

public static class GroundMotion
{
    // A rigid hitch fixes horizontal distance and yaw. Both supports follow
    // the local grade with one shared vertical displacement across a drop.
    private static Transform3 Frame(Pose pose) => new(pose.Position.X, pose.Position.Y, 0, pose.Heading);

    internal static Part Support(AssemblyDesign design, string id)
    {
        if (!design.Towed(id)) return design.Root;
        var part = design.Get(id);
        while (part.Parent != design.Root.Id) part = design.Get(part.Parent!);
        return part;
    }

    // Only the platform and the direct roots of towed subassemblies carry
    // weight. Parts on a trailer follow its support, not their own footprint.
    internal static IEnumerable<Point> Supports(Transform3 frame, AssemblyDesign design)
    {
        yield return new(frame.X, frame.Y);
        string root = design.Root.Id;
        foreach (var part in design.Parts)
        {
            if (part.Parent != root || !design.Towed(part.Id)) continue;
            var at = frame.Then(design.PoseOf(part.Id));
            yield return new(at.X, at.Y);
        }
    }

    internal static double StandingHeight(Pose pose, Terrain terrain, AssemblyDesign design) =>
        terrain.DeckHeightAt(pose.Position) -
        (Supports(Frame(pose), design).Any(terrain.HasSupport) ? 0 : Terrain.GapDepth);

    public static Transform3 World(Pose pose, Terrain terrain, AssemblyDesign design, string id, double? supportZ = null)
    {
        var at = Frame(pose).Then(design.PoseOf(id));
        var root = Support(design, id);
        double z = supportZ ?? StandingHeight(pose, terrain, design);
        if (root == design.Root) return at with { Z = at.Z + z };
        var trailer = Frame(pose).Then(design.PoseOf(root.Id));
        double ground = terrain.DeckHeightAt(new(trailer.X, trailer.Y)) + (z - terrain.DeckHeightAt(pose.Position));
        return at with { Z = ground + root.Profile.HeightM / 2 + at.Z - trailer.Z };
    }

    private static IEnumerable<Part> Mounted(AssemblyDesign design) =>
        design.Parts.Where(p => design.OnBoard(p.Id) || design.Towed(p.Id));

    // The platform, its drive and each trailer already have a support.
    // Overhanging equipment must clear the ground under its own centre.
    private static bool NeedsClearance(Part part, Part support) =>
        part != support && (part.Cargo || part.Profile.Kind != PartKind.Drive);

    public static Obstacle[] Bodies(Pose pose, Terrain terrain, AssemblyDesign design) =>
        Mounted(design).Select(p => Obstacle.From(World(pose, terrain, design, p.Id), p.Profile)).ToArray();

    public static bool CanStand(Pose pose, Terrain terrain, AssemblyDesign design,
        IReadOnlyList<Obstacle>? obstacles = null) => CanStand(pose, terrain, design, obstacles, out _);

    internal static bool CanStand(Pose pose, Terrain terrain, AssemblyDesign design,
        IReadOnlyList<Obstacle>? obstacles, out Obstacle? blocker)
    {
        blocker = null;
        if (!terrain.Contains(pose.Position)) return false;
        foreach (var part in Mounted(design))
        {
            var at = Frame(pose).Then(design.PoseOf(part.Id));
            if (!terrain.Contains(new(at.X, at.Y))) return false;
        }
        foreach (var part in Mounted(design))
        {
            var body = Obstacle.From(World(pose, terrain, design, part.Id), part.Profile);
            if (!terrain.CanStand(body, obstacles, out blocker) || NeedsClearance(part, Support(design, part.Id)) &&
                body.Bottom(terrain) < terrain.HeightAt(body.Center) - 1e-9) return false;
        }
        return true;
    }

    // One track per support. Each ends at the first change of slope or cover.
    private sealed record Track(Path2 Path, Point Slope, double Mass, double Rolling, double Heading,
        (Obstacle Body, bool CheckGround)[] Bodies)
    {
        public double Rise(double t)
        {
            var at = Path.At(t);
            return Slope.X * (at.X - Path.From.X) + Slope.Y * (at.Y - Path.From.Y);
        }

        public double Distance(double t, double rise)
        {
            if (Path.Turn == 0) return double.Hypot(double.Hypot(Path.Delta.X, Path.Delta.Y) * t, rise);
            double radius = Path.From.DistanceTo(Path.Pivot), angle = t * Path.Turn;
            if (Slope == default || radius == 0) return radius * Math.Abs(angle);

            // Integrate the sloped arc, not just the net rise. Three-point
            // Gauss quadrature over short spans keeps clock cuts immaterial.
            var (u, v) = Path.OrbitProjection(Slope);
            double LengthPerRad(double a)
            {
                var (sin, cos) = Math.SinCos(a);
                return double.Hypot(radius, v * cos - u * sin);
            }
            int count = Math.Max(1, (int)Math.Ceiling(Math.Abs(angle) * 10));
            double half = angle / (2 * count), offset = half * Math.Sqrt(.6), total = 0;
            for (int i = 0; i < count; i++)
            {
                double mid = (2 * i + 1) * half;
                total += 8 * LengthPerRad(mid) + 5 * (LengthPerRad(mid - offset) + LengthPerRad(mid + offset));
            }
            return total * Math.Abs(half) / 9;
        }

        // Split each arc at grade limits and height extrema. Ascending and
        // descending halves of a trailer arc must never cancel each other.
        public double GradeLimit(double limit, DriveProfile drive)
        {
            if (Path.Turn == 0 || Slope == default) return limit;
            var cuts = new List<double>();
            var forward = new Path2(new(Math.Cos(Heading), Math.Sin(Heading)), default, default, Path.Turn);
            foreach (int side in new[] { -1, 1 })
            {
                forward.Crossings(cuts, Slope.X, Slope.Y, side * drive.MaxGrade);
                forward.Crossings(cuts, Slope.Y, -Slope.X, side * drive.MaxCrossGrade);
            }
            if (Path.From != Path.Pivot)
                Path.Crossings(cuts, Slope.Y, -Slope.X, Slope.Y * Path.Pivot.X - Slope.X * Path.Pivot.Y);
            return cuts.Where(t => t > 1e-10 && t < limit).DefaultIfEmpty(limit).Min();
        }

        public bool Passable(double t, DriveProfile drive)
        {
            var (sin, cos) = Math.SinCos(Heading + t * Path.Turn);
            return Math.Abs(Slope.X * cos + Slope.Y * sin) <= drive.MaxGrade + 1e-10 &&
                Math.Abs(Slope.Y * cos - Slope.X * sin) <= drive.MaxCrossGrade + 1e-10;
        }
    }

    // Movement stops at slope changes. Continue on the current plane up
    // to a rim, without snapping to the surface on its opposite side.
    public static Trajectory Path(Transform3 start, GroundStep step, Terrain terrain)
    {
        var to = step.Pose;
        double x = to.Position.X - start.X, y = to.Position.Y - start.Y;
        var slope = step.GroundArc?.Slope ?? terrain.SlopeAt(new(start.X + x / 2, start.Y + y / 2));
        double z = x * slope.X + y * slope.Y;
        var end = new Transform3(to.Position.X, to.Position.Y, start.Z + z, to.Heading);
        if (step.GroundArc != null)
        {
            var arc = new Trajectory(start, end, default, default, step.IntervalUs) { GroundArc = step.GroundArc };
            return arc with { Before = arc.Velocity(0), After = arc.Velocity(1) };
        }
        double seconds = step.IntervalUs / 1e6;
        var velocity = new Transform3(x / seconds, y / seconds, z / seconds,
            Math.IEEERemainder(to.Heading - start.Yaw, Math.Tau) / seconds);
        return new(start, end, velocity, velocity, step.IntervalUs);
    }

    // Propose only to the next event. The shared clock may shorten the
    // interval for another consumer or source before committing this work.
    public static GroundStep Propose(Pose pose, Point? target, Terrain terrain, DriveProfile drive,
        double maxWatts, long deltaUs, AssemblyDesign? design = null,
        IReadOnlyList<Obstacle>? obstacles = null, bool reverse = false, double extraLoadKg = 0,
        double? supportZ = null)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(deltaUs);
        double cap = Math.Min(maxWatts, drive.MaxWatts);
        if (cap < drive.IdleWatts) return new(pose, 0, false, false, deltaUs);
        if (target is not Point goal || goal == pose.Position || cap == drive.IdleWatts)
            return new(pose, drive.IdleWatts, false, target == pose.Position, deltaUs);

        double load = (design?.LoadKg ?? 0) + extraLoadKg;
        double mass = design == null ? drive.MassKg : design.ReferenceKg + load;
        if (design != null && (!double.IsFinite(load) || extraLoadKg < 0 || load > design.CapacityKg * (1 + 1e-12)))
            throw new ArgumentException("Нагрузка выходит за пределы опорной комплектации.");

        Point from = pose.Position;
        double heading = Math.Atan2(goal.Y - from.Y, goal.X - from.X);
        if (reverse) heading = Math.IEEERemainder(heading + Math.PI, Math.Tau);
        double turn = Math.IEEERemainder(heading - pose.Heading, Math.Tau);
        if (Math.Abs(turn) < 1e-9) turn = 0;
        Point pivot = from;
        bool steering = drive.MinRadiusM > 0 && turn != 0;
        if (steering)
        {
            // Follow the near circle to its forward tangent, then drive straight.
            // No implicit reversing or routing around an unreachable waypoint.
            double travel = pose.Heading + (reverse ? Math.PI : 0);
            int side = Math.Sign(turn);
            double radius = drive.MinRadiusM;
            pivot = new(from.X - side * radius * Math.Sin(travel), from.Y + side * radius * Math.Cos(travel));
            double distance = pivot.DistanceTo(goal);
            double gap = distance - radius;
            if (pivot == from || !double.IsFinite(distance) || gap < -1e-9) return Hold();
            double tangent = Math.Atan2(goal.Y - pivot.Y, goal.X - pivot.X)
                + side * (gap <= 1e-9 ? Math.PI / 2 : Math.Asin(radius / distance));
            turn = Math.IEEERemainder(tangent - travel, Math.Tau);
            if (side * turn < 0) turn += side * Math.Tau;
            if (turn == 0) return Hold();
        }
        Point delta = turn == 0 ? new(goal.X - from.X, goal.Y - from.Y) : default;
        double q = design is { CapacityKg: > 0 } ? load / design.CapacityKg : 0;
        double speed = drive.SpeedMps + q * ((drive.FullSpeedMps ?? drive.SpeedMps) - drive.SpeedMps);
        double rolling = drive.JoulesPerMeter + q * ((drive.FullJoulesPerMeter ?? drive.JoulesPerMeter) - drive.JoulesPerMeter);

        double limit = 1, speedFactor = double.PositiveInfinity;
        var tracks = new List<Track>();
        if (design == null)
            AddTrack(from, pose.Heading, mass, rolling, [(new(from, drive.RadiusM, 1, supportZ), false)]);
        else
        {
            supportZ ??= StandingHeight(pose, terrain, design);
            foreach (var group in Mounted(design).GroupBy(p => Support(design, p.Id)))
            {
                var bodies = group.Select(p => (Obstacle.From(World(pose, terrain, design, p.Id, supportZ), p.Profile),
                    NeedsClearance(p, group.Key))).ToArray();
                if (group.Key == design.Root)
                    AddTrack(from, pose.Heading, mass, rolling, bodies);
                else
                {
                    var trailer = World(pose, terrain, design, group.Key.Id, supportZ);
                    AddTrack(new(trailer.X, trailer.Y), trailer.Yaw, design.MassKg(group.Key.Id),
                        group.Key.Profile.TowJoulesPerMeter, bodies);
                }
            }
        }

        GroundStep Hold() => new(pose, drive.IdleWatts, true, false, deltaUs);
        if (speedFactor == 0 || tracks.Any(track => !track.Passable(limit / 2, drive))) return Hold();

        double stop = limit;
        foreach (var track in tracks)
            foreach (var (body, checkGround) in track.Bodies)
                stop = terrain.Sweep(body, track.Path with { From = body.Center }, track.Path, track.Slope, obstacles, stop, checkGround);
        if (stop <= 1e-12) return Hold();

        var carrier = tracks.First(t => t.Path.From == from);
        double RequiredUs(double fraction)
        {
            double travel = carrier.Distance(fraction, carrier.Rise(fraction)) / (speed * speedFactor);
            double rotate = Math.Abs(turn) * fraction / drive.TurnRadPerSec;
            double supply = Work(fraction) / (cap - drive.IdleWatts);
            return Math.Max(Math.Max(travel, rotate), supply) * 1e6;
        }
        double requiredUs = RequiredUs(stop);
        double eventUs = Math.Max(1, Math.Ceiling(requiredUs - 0.0001));
        bool done = eventUs <= deltaUs;
        long us = done ? (long)eventUs : deltaUs;
        double t = done ? stop : stop * us / requiredUs;
        // On a slope, progress along a moving arc changes the instantaneous
        // grade. Solve both limits for the same fraction of every track.
        if (!done && turn != 0 && tracks.Any(track => track.Path.From != pivot && track.Slope != default))
        {
            double lo = 0, hi = stop;
            for (int i = 0; i < 48; i++)
            {
                double mid = (lo + hi) / 2;
                if (RequiredUs(mid) > us) hi = mid;
                else lo = mid;
            }
            t = lo;
        }
        double watts = drive.IdleWatts + Work(t) * 1_000_000 / us;
        bool blocked = done && stop < limit;
        Point end = carrier.Path.At(t);
        bool reached = done && !blocked && (turn == 0 || steering) && end.DistanceTo(goal) < 1e-9;
        bool aligned = turn == 0 || !steering && done && !blocked && limit == 1;
        double angle = aligned ? heading : pose.Heading + turn * t;
        return new GroundStep(new(reached ? goal : end, angle), Math.Min(cap, watts), blocked, reached, us)
            { GroundArc = steering ? (pivot, carrier.Slope) : null };

        void AddTrack(Point center, double yaw, double kg, double cost, (Obstacle, bool)[] bodies)
        {
            var path = new Path2(center, delta, pivot, turn);
            limit = Math.Min(limit, terrain.SurfaceLimit(path));
            var sample = path.At(limit / 2);
            var slope = terrain.SlopeAt(sample);
            if (terrain.SurfaceAt(sample) == SurfaceKind.Water) speedFactor = 0;
            bool rough = terrain.IsRough(sample);
            speedFactor = Math.Min(speedFactor, rough ? drive.RoughSpeedFactor : 1);
            if (rough) cost *= drive.RoughCostFactor;
            var track = new Track(path, slope, kg, cost, yaw, bodies);
            limit = track.GradeLimit(limit, drive);
            tracks.Add(track);
        }

        double Work(double fraction)
        {
            double joules = drive.JoulesPerRadian * Math.Abs(turn) * fraction;
            foreach (var track in tracks)
            {
                double rise = track.Rise(fraction);
                joules += track.Rolling * track.Distance(fraction, rise)
                    + track.Mass * 9.81 * Math.Max(0, rise) / drive.UphillEfficiency;
            }
            return joules;
        }
    }
}
