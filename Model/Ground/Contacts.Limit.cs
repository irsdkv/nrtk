namespace Nrtk;

internal static partial class Contacts
{
    // Local transforms include all mounted parts, including overhangs. A
    // trailer retains its own terrain support while following the same yaw.
    private readonly record struct Body(BattleUnit Unit, Part Part, Transform3 Local, bool Tow,
        double Radius, double Height, double Error, Terrain Terrain, Mechanics.Stroke? Stroke)
    {
        public bool Moves => Stroke != null || Moving(Unit);

        public Transform3 At(double t)
        {
            var pose = Unit.Path.At(t);
            var at = pose.Then(Local);
            if (Tow)
            {
                var world = GroundMotion.World(new(new(pose.X, pose.Y), pose.Yaw), Terrain, Unit.Design, Part.Id, pose.Z);
                at = world with { Z = world.Z - Height / 2 };
            }
            return Stroke?.At(at, t) ?? at;
        }
    }

    private static List<Body> Bodies(BattleUnit[] units, Terrain terrain)
    {
        var bodies = new List<Body>();
        foreach (var u in units)
        {
            foreach (var part in u.Design.Parts)
            {
                bool tow = u.Design.Towed(part.Id);
                if (!tow && !u.Design.OnBoard(part.Id)) continue;
                var at = u.Design.PoseOf(part.Id);
                var p = part.Profile;
                var local = at with { Z = at.Z - p.HeightM / 2 };
                var stroke = u.Actuator?.Driven.Contains(part.Id) == true ? u.Actuator : null;
                bodies.Add(new(u, part, local, tow, double.Hypot(p.LengthM, p.WidthM) / 2, p.HeightM,
                    stroke?.Error(u.World(part.Id)) ?? Curvature(u.Path, double.Hypot(at.X, at.Y)), terrain, stroke));
            }
        }
        return bodies;
    }

    private static bool Moving(BattleUnit u) =>
        u.Path.Start != u.Path.End || u.Path.Before != default || u.Path.After != default;

    private static void Find(BattleUnit[] units, Terrain terrain, IReadOnlyList<Obstacle> obstacles)
    {
        foreach (var unit in units) unit.Hits.Clear();
        if (!units.Any(u => Moving(u) || u.Actuator != null)) return;
        var bodies = Bodies(units, terrain);
        // Paths stay fixed throughout this pass. Sample each body once for
        // distance screening instead of repeating it for every distant pair.
        var starts = new Transform3[bodies.Count];
        var ends = new Transform3[bodies.Count];
        var moving = new bool[bodies.Count];
        var travel = new double[bodies.Count];
        for (int i = 0; i < bodies.Count; i++)
        {
            starts[i] = bodies[i].At(0);
            ends[i] = bodies[i].At(1);
            moving[i] = bodies[i].Moves;
            travel[i] = double.Hypot(ends[i].X - starts[i].X, ends[i].Y - starts[i].Y);
        }
        var nextMoving = new int[bodies.Count];
        int next = bodies.Count;
        for (int i = bodies.Count - 1; i >= 0; i--)
        {
            nextMoving[i] = next;
            if (moving[i]) next = i;
        }
        for (int i = 0; i < bodies.Count; i++)
        {
            var a = bodies[i];
            var u = a.Unit;
            var start = starts[i];
            var end = ends[i];
            var p = new Point(start.X, start.Y);
            double reach = a.Radius + a.Error + p.DistanceTo(new(end.X, end.Y)) + Precision;
            // The actuator proposal already sweeps fixed obstacles and the carrier itself.
            if (Moving(u))
            {
                // Surface runs already follow each plane up to a seam.
                bool run = a.Part.Profile.Kind == PartKind.Drive && (u.Launch.Runway || u.Flight?.Rolling == true) &&
                    !terrain.AtRim(p) && !terrain.AtRim(new(end.X, end.Y));
                // After hitting a wall the whole assembly can descend along
                // it. Higher parts must not catch on the same lip in turn.
                bool alongWall = terrain.AtRim(p) && u.Z < terrain.DeckHeightAt(u.Pose.Position) - Precision;
                if (!run && Surface(a.At, terrain, a.Radius, a.Error, alongWall, out var face) is double ground)
                {
                    var point = a.At(ground);
                    u.Hits.Add(new(a.Part, new(a.Part.Id, face, null, null, null), null, new(point.X, point.Y), ground));
                }
                foreach (var solid in terrain.Obstacles) Test(solid);
                foreach (var solid in obstacles) Test(solid);
            }

            for (int j = moving[i] ? i + 1 : nextMoving[i]; j < bodies.Count;
                j = moving[i] ? j + 1 : nextMoving[j])
            {
                var b = bodies[j];
                var other = b.Unit;
                if (u == other || !moving[i] && !moving[j]) continue;
                var from = starts[j];
                double range = reach + b.Radius + b.Error + travel[j];
                if (Math.Abs(from.X - start.X) > range || Math.Abs(from.Y - start.Y) > range) continue;
                TestPair(a, b, start, from, units, terrain, obstacles);
            }

            void Test(Obstacle solid)
            {
                if (Math.Abs(solid.Center.X - p.X) > reach + solid.Radius ||
                    Math.Abs(solid.Center.Y - p.Y) > reach + solid.Radius) return;
                var origin = new Transform3(solid.Center.X, solid.Center.Y, solid.Bottom(terrain));
                if (Sweep(t => Minus(a.At(t), origin), a.Radius + solid.Radius, a.Height, solid.Height,
                    a.Error) is double time)
                    u.Hits.Add(new(a.Part, new(a.Part.Id, "body", null, null, solid), null,
                        ContactPoint(a, time, origin, solid.Radius), time));
            }
        }
    }

    // Allocate swept-path captures only for pairs that pass the distance test.
    private static void TestPair(Body a, Body b, Transform3 start, Transform3 from,
        BattleUnit[] units, Terrain terrain, IReadOnlyList<Obstacle> obstacles)
    {
        if (Sweep(t => Minus(a.At(t), b.At(t)), a.Radius + b.Radius, a.Height, b.Height,
            a.Error + b.Error) is not double time) return;
        var point = ContactPoint(a, time, b.At(time), b.Radius);
        // For ongoing pressure compare each independent proposal with
        // its neighbour's resting shape. A faster follower cannot
        // cancel an otherwise valid departure or tangential move.
        var u = a.Unit;
        var other = b.Unit;
        var keyA = new Touch(a.Part.Id, "body", other.Vehicle, b.Part.Id, null);
        var keyB = new Touch(b.Part.Id, "body", u.Vehicle, a.Part.Id, null);
        bool pressingA = true, pressingB = true;
        bool initial = time <= 1e-9 || RetainedAtStart(u, keyA, time, units, terrain, obstacles) ||
            RetainedAtStart(other, keyB, time, units, terrain, obstacles);
        if (initial && a.Moves && b.Moves)
        {
            var ownA = Sweep(t => Minus(a.At(t), from), a.Radius + b.Radius, a.Height, b.Height, a.Error);
            var ownB = Sweep(t => Minus(b.At(t), start), a.Radius + b.Radius, b.Height, a.Height, b.Error);
            pressingA = ownA is double ta && (ta <= 1e-9 || RetainedAtStart(u, keyA, ta, units, terrain, obstacles));
            pressingB = ownB is double tb && (tb <= 1e-9 || RetainedAtStart(other, keyB, tb, units, terrain, obstacles));
        }
        u.Hits.Add(new(a.Part, keyA, other, point, time, pressingA));
        other.Hits.Add(new(b.Part, keyB, u, point, time, pressingB));
    }

    private static Point ContactPoint(Body body, double time, Transform3 other, double radius)
    {
        var p = body.At(time);
        double t = body.Radius / (body.Radius + radius);
        return new(p.X + t * (other.X - p.X), p.Y + t * (other.Y - p.Y));
    }

    private static void Hold(BattleUnit u, long us)
    {
        u.Path = new(u.Position, u.Position, default, default, us);
        u.LaunchStep = (u.Launch.Distance, 0);
        if (u.Flight is { Airborne: true, Mode: AirMode.Hover, Progress: null })
            u.Watts = Math.Min(u.Watts, u.Build.Flight!.Hover!.Reference.Watts.At(u.Load));
        else if (u.Build.Flight == null && !u.Launch.Occupied)
        {
            u.Watts = Math.Min(u.Watts, u.Build.Drive.IdleWatts);
            u.Motion = new(u.Pose, u.Watts, true, false, us);
        }
    }

    // The cut rounds away 1e-7 us. A retained contact inside that roundoff
    // is existing pressure only while its current geometry is still touching.
    private static bool RetainedAtStart(BattleUnit u, Touch key, double time, BattleUnit[] units,
        Terrain terrain, IReadOnlyList<Obstacle> obstacles) =>
        time * u.Path.IntervalUs <= 1e-7 && u.Contact.Touches?.Contains(key) == true &&
        WithinGap(key, u, units, terrain, obstacles, Precision);

    // A guide accelerating from rest can take several microseconds to cross
    // even the sweep tolerance. A retained touch within it is still pressure.
    private static bool Presses(BattleUnit u, Hit hit, BattleUnit[] units, Terrain terrain,
        IReadOnlyList<Obstacle> obstacles) =>
        hit.Pressing && u.Contact.Touches?.Contains(hit.Key) == true &&
        (hit.Time <= 1e-9 || RetainedAtStart(u, hit.Key, hit.Time, units, terrain, obstacles) ||
            u.Launch.Mount?.Guide != null && WithinGap(hit.Key, u, units, terrain, obstacles, Precision));

    private static bool PressesStationaryBody(BattleUnit u, BattleUnit other, Terrain terrain, Touch? key = null)
    {
        BattleUnit[] pair = [u, other];
        if (key != null && !WithinGap(key, u, pair, terrain, [], Precision)) return false;
        Find(pair, terrain, []);
        return u.Hits.Any(h => h.Other == other && (key == null || h.Key == key) &&
            Presses(u, h, pair, terrain, []));
    }

    // An arrival or turn that cannot start must not repeatedly shorten the shared step.
    // Only compare a short drive with a body at rest for the whole proposal. Moving
    // pairs still need a common interval before their paths can be compared.
    internal static void HoldShortDrives(BattleUnit[] units, Terrain terrain, long us,
        IReadOnlyDictionary<BattleUnit, Touch[]>? knownHeld = null)
    {
        List<BattleUnit>? held = null;
        foreach (var u in units)
        {
            if (u.Motion.IntervalUs == 0 || u.Motion.IntervalUs >= us || !Moving(u) ||
                u.Contact.Touches is not { Length: > 0 } touches || u.Riders.Any(r => r.Launch.Mount != null)) continue;
            foreach (var other in units)
            {
                if (other.Launch.Occupied || other.Path.IntervalUs != us || Moving(other) || other.Contact.Falling ||
                    other.Mechanics.RequiresStop || other.Riders.Any(r => r.Launch.Mount != null) ||
                    !touches.Any(t => t.Vehicle == other.Vehicle) || !PressesStationaryBody(u, other, terrain)) continue;
                (held ??= []).Add(u);
                break;
            }
        }
        // A hold must not turn a moving peer into an independent stop in the same pass.
        if (held != null)
            foreach (var u in held) Hold(u, us);
        if (knownHeld != null && HoldKnownDrives(units, terrain, us, knownHeld))
            HoldShortDrives(units, terrain, us);
    }

    internal static bool HoldableDrive(BattleUnit u) =>
        u.Motion.IntervalUs > 0 && !u.Launch.Occupied && u.Launch.Mount == null &&
        !u.Contact.Falling && !u.Mechanics.RequiresStop && u.Actuator == null && u.Riders.Length == 0;

    private static bool HoldKnownDrives(BattleUnit[] units, Terrain terrain, long us,
        IReadOnlyDictionary<BattleUnit, Touch[]> knownHeld)
    {
        var candidates = units.Where(u => knownHeld.ContainsKey(u) && HoldableDrive(u) && Moving(u)).ToHashSet();
        bool changed;
        do
        {
            changed = false;
            foreach (var u in candidates.ToArray())
                if (!knownHeld[u].Any(key => Supported(u, key))) changed |= candidates.Remove(u);
        } while (changed);
        foreach (var u in units)
            if (candidates.Contains(u)) Hold(u, us);
        return candidates.Count != 0;

        bool Supported(BattleUnit u, Touch key)
        {
            var other = units.FirstOrDefault(o => o.Vehicle == key.Vehicle);
            if (other == null || other == u || other.Launch.Occupied || other.Contact.Falling ||
                other.Mechanics.RequiresStop || other.Riders.Length != 0) return false;
            bool candidate = candidates.Contains(other);
            if (!candidate && (other.Path.IntervalUs != us || Moving(other))) return false;
            var path = other.Path;
            if (candidate) other.Path = new(other.Position, other.Position, default, default, us);
            bool inward;
            try { inward = PressesStationaryBody(u, other, terrain, key); }
            finally { other.Path = path; }
            return inward && (!candidate || PressesMovingBody(u, other, terrain, key));
        }
    }

    // Reopening may change a completed turn's rounded rate. Check the
    // actual reopened pair over one common physical prefix before holding it.
    private static bool PressesMovingBody(BattleUnit u, BattleUnit other, Terrain terrain, Touch key)
    {
        var a = u.Path;
        var b = other.Path;
        long common = Math.Min(a.IntervalUs, b.IntervalUs);
        BattleUnit[] pair = [u, other];
        try
        {
            u.Path = Prefix(a);
            other.Path = Prefix(b);
            Find(pair, terrain, []);
            return u.Hits.Any(h => h.Other == other && h.Key == key && Presses(u, h, pair, terrain, []));
        }
        finally { u.Path = a; other.Path = b; }

        Trajectory Prefix(Trajectory path)
        {
            if (path.IntervalUs == common) return path;
            double fraction = (double)common / path.IntervalUs;
            return new(path.Start, path.At(fraction), path.Before, path.Velocity(fraction), common)
                { GroundArc = path.GroundArc };
        }
    }

    public static long Limit(BattleUnit[] units, Terrain terrain, long us, IReadOnlyList<Obstacle> obstacles,
        Dictionary<BattleUnit, Touch[]>? heldDrives = null)
    {
        // A proposal into an existing obstruction must not generate a stream
        // of 1 µs steps. Hold only the obstructed request, then check the
        // remaining trajectories again against the now stationary bodies.
        bool Pressing(BattleUnit unit) => unit.Hits.Any(h => Presses(unit, h, units, terrain, obstacles));

        HashSet<BattleUnit>? heldRails = null;
        bool firstPass = true;
        while (true)
        {
            Find(units, terrain, obstacles);
            bool held = false;
            foreach (var u in units)
            {
                if (u.Launch.Mount != null) continue;
                if (Moving(u))
                {
                    if (!Pressing(u) && !u.Riders.Any(r => r.Launch.Mount != null && Pressing(r))) continue;
                    // Later passes depend on provisional stops. They cannot
                    // provide original relative provenance for a held cycle.
                    if (firstPass && heldDrives != null && HoldableDrive(u))
                    {
                        var keys = u.Hits.Where(h => h.Other != null &&
                            Presses(u, h, units, terrain, obstacles)).Select(h => h.Key).ToArray();
                        if (keys.Length != 0) heldDrives[u] = keys;
                    }
                    Hold(u, us);
                }
                else
                {
                    // With the chassis still, only a rail's own motion can press its load into a contact.
                    bool stopped = false;
                    foreach (var rider in u.Riders)
                        if (rider.Launch.Mount?.Guide != null && Moving(rider) && Pressing(rider))
                            stopped |= (heldRails ??= []).Add(rider);
                    if (!stopped) continue;
                    u.Watts = u.Motion.Watts;
                }
                // Recompute from the earned rail speeds and the actual chassis draw.
                long limit = Launches.ProposeRiders(u, us, heldRails);
                if (limit < us) return limit;
                held = true;
            }
            if (!held) break;
            firstPass = false;
        }
        double first = 1;
        foreach (var u in units)
            foreach (var hit in u.Hits) first = Math.Min(first, hit.Time);
        long cut = Math.Max(1, (long)Math.Ceiling(first * us - 1e-7));
        if (cut < us) return cut;

        // The clock is integral µs. Interpolate the final fraction of the
        // last microsecond to keep the actual pose on the contact surface.
        foreach (var u in units)
        {
            u.Hits.RemoveAll(h => (h.Time - first) * us > 1e-3);
            if (u.Actuator is { } stroke && u.Hits.Any(h => stroke.Driven.Contains(h.Part.Id)))
                u.Actuator = stroke.Stop(first);
        }
        if (first == 1) return us;
        foreach (var u in units)
        {
            if (!units.Any(c => Attached(u, c) && c.Hits.Count > 0)) continue;
            var path = u.Path;
            var at = path.At(first);
            if (u.Launch.Mount?.Guide != null)
            {
                // Interpolate the accelerated guide coordinate by the same law as its world path.
                // A linear fraction leaves a stopped aircraft trying to creep into the contact.
                var guide = new Trajectory(new(u.Launch.Distance, 0, 0), new(u.LaunchStep.Distance, 0, 0),
                    new(u.Launch.Speed, 0, 0), new(u.LaunchStep.Speed, 0, 0), us);
                u.LaunchStep = (Math.Clamp(guide.At(first).X, u.Launch.Distance, u.LaunchStep.Distance), 0);
            }
            u.Path = path with { End = at, After = path.Velocity(first) };
        }
        return us;
    }

    // A terrain face is planar. Use the face at the midpoint to extrapolate
    // both edges so a vertical discontinuity never becomes a steep ramp.
    private static double? Surface(Func<double, Transform3> point, Terrain terrain, double radius, double error,
        bool alongWall, out string face)
    {
        string surface = "ground";
        var first = Visit(0, 1, point(0), point(1), error);
        face = surface;
        return first;

        double? Visit(double start, double end, Transform3 a, Transform3 b, double margin)
        {
            Point from = new(a.X, a.Y), to = new(b.X, b.Y);
            double Edge(Point p) => Math.Min(Math.Min(p.X, terrain.Width - p.X),
                Math.Min(p.Y, terrain.Height - p.Y)) - radius;
            bool boundary = Math.Min(Edge(from), Edge(to)) <= margin + Precision;
            if (!boundary && Math.Min(a.Z, b.Z) > terrain.DeckHeightAt(from) + from.DistanceTo(to) + 2 * margin + Precision)
                return null; // all prepared slopes have magnitude below 1
            var path = new Path2(from, new(to.X - from.X, to.Y - from.Y), default, 0);
            var cuts = terrain.SurfaceCuts(path);
            if (boundary)
            {
                path.Crossings(cuts, 1, 0, radius);
                path.Crossings(cuts, 1, 0, terrain.Width - radius);
                path.Crossings(cuts, 0, 1, radius);
                path.Crossings(cuts, 0, 1, terrain.Height - radius);
            }
            cuts.Add(1);
            cuts.Sort();
            double left = 0;
            foreach (double right in cuts)
            {
                if (right <= left) continue;
                var p = path.At((left + right) / 2);
                bool edge = Edge(p) < -Precision || Edge(to) <= Precision && Edge(from) > Precision && right == 1;
                double low = 0, high = 0;
                if (!edge && terrain.Contains(p))
                {
                    var slope = terrain.SlopeAt(p);
                    double origin = alongWall && terrain.AtRim(p)
                        ? terrain.DeckHeightAt(p) - Terrain.GapDepth : terrain.HeightAt(p);
                    double Clearance(double t)
                    {
                        var at = path.At(t);
                        return a.Z + t * (b.Z - a.Z) - origin - slope.X * (at.X - p.X) - slope.Y * (at.Y - p.Y);
                    }
                    low = Clearance(left);
                    high = Clearance(right);
                    if (Math.Min(low, high) > 2 * margin + Precision && !boundary && !terrain.AtRim(to))
                    {
                        left = right;
                        continue;
                    }
                }
                if (margin > Precision / 4)
                {
                    double mid = (start + end) / 2;
                    var m = point(mid);
                    return Visit(start, mid, a, m, margin / 4) ?? Visit(mid, end, m, b, margin / 4);
                }
                if (!edge && right == 1 && !terrain.HasSupport(p) && terrain.AtRim(to) &&
                    high >= -Precision && high < Terrain.GapDepth - Precision)
                {
                    surface = "rim";
                    return end;
                }
                if (edge || low < -Precision || high <= Precision && low > high + 1e-12)
                {
                    surface = edge ? "edge" : low < -Precision ? "rim" : "ground";
                    double t = edge && Edge(p) >= -Precision ? right : edge || low <= 0 ? left :
                        left + (right - left) * Math.Min(1, low / (low - high));
                    return start + (end - start) * t;
                }
                left = right;
            }
            return null;
        }
    }
}
