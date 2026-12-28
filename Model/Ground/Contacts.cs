using static System.FormattableString;

namespace Nrtk;

internal sealed record Touch(string Part, string Surface, string? Vehicle, string? OtherPart, Obstacle? Solid);
internal sealed record ContactState(bool Falling = false, Touch[]? Touches = null,
    bool Blocked = false, bool Landed = false);

internal sealed partial class BattleUnit
{
    public ContactState Contact = new();
    // Proposals only. No reaction or damage is committed by the clock limiter.
    public readonly List<Contacts.Hit> Hits = [];
}

internal static partial class Contacts
{
    internal sealed record Hit(Part Part, Touch Key, BattleUnit? Other, Point Point, double Time,
        bool Pressing = true, Drop? Load = null);

    public static void Validate(BattleUnit u)
    {
        if (u.Contact == null || u.Contact.Falling && (u.Launch.Mount != null || u.Flight is { Suspended: false } ||
            u.Velocity.Z > 0 || u.Velocity.Yaw != 0) || u.Contact.Blocked && u.Contact.Landed ||
            u.Contact.Touches?.Any(t => t == null || !u.Design.Parts.Any(p => p.Id == t.Part) ||
                t.Surface is not ("ground" or "edge" or "rim" or "body") ||
                t.Surface == "body" && (t.Solid == null) == (t.Vehicle == null)) == true)
            throw new InvalidDataException("Повреждено состояние контакта или падения.");
    }

    public static Trajectory Fall(BattleUnit u, long us, double extraLoadKg = 0)
    {
        var drive = u.Build.Drive;
        double load = u.Design.CapacityKg > 0 ? (u.Design.LoadKg + extraLoadKg) / u.Design.CapacityKg : 0;
        double cap = drive.FreeFallMps + load * ((drive.FullFreeFallMps ?? drive.FreeFallMps) - drive.FreeFallMps);
        var v = u.Velocity with { Z = Math.Min(0, u.Velocity.Z), Yaw = 0 };
        return FreeFall(u.Position, v, us, cap);
    }

    internal static Trajectory FreeFall(Transform3 p, Transform3 v, long us, double cap)
    {
        const double g = 9.81;
        double accelerate = Math.Max(0, (cap + v.Z) / g);
        if (accelerate > 0 && accelerate < us / 1e6)
            us = Math.Max(1, (long)Math.Ceiling(accelerate * 1e6));
        double seconds = us / 1e6, t = Math.Min(seconds, accelerate);
        double down = Math.Max(-v.Z, Math.Min(cap, -v.Z + g * t));
        double height = -v.Z * t + g * t * t / 2 + down * (seconds - t);
        return new(p, new(p.X + v.X * seconds, p.Y + v.Y * seconds, p.Z - height, p.Yaw),
            v, v with { Z = -down }, us);
    }

    public static bool OnGround(BattleUnit u, Terrain terrain, bool departing = false)
    {
        Point root = u.Pose.Position;
        double deck = terrain.DeckHeightAt(root);
        if (u.Z < deck - Precision)
            return Math.Abs(u.Z - terrain.ContactHeight(root, u.Z)) <= Precision;
        if (u.Z > deck + Precision) return false;
        if (terrain.HasSupport(root) && (!departing || !terrain.AtRim(root))) return true;

        // At the upper lip the hitch keeps moving until its last support
        // leaves. A turn moves the trailer even if the platform pivots.
        foreach (var point in GroundMotion.Supports(u.Position, u.Design))
        {
            if (!terrain.HasSupport(point)) continue;
            if (!departing || !terrain.AtRim(point) ||
                u.Build.Flight == null && u.Target == null && !u.Contact.Falling) return true;
            var v = u.Velocity;
            double x = v.X - v.Yaw * (point.Y - root.Y);
            double y = v.Y + v.Yaw * (point.X - root.X);
            if (terrain.HasSupport(new(point.X + x * 1e-6, point.Y + y * 1e-6))) return true;
        }
        return false;
    }

    // Ground paths end at the next terrain boundary. When starting exactly
    // on a lip, cut at the first model microsecond over the opening, including
    // an arc initially tangent to that lip. Re-propose on the shared clock.
    internal static long Departure(BattleUnit u, Terrain terrain)
    {
        var path = u.Path;
        long us = path.IntervalUs;
        if (u.Contact.Falling || u.Flight?.Airborne == true || u.Launch.Mount != null || u.LiftUs > 0 ||
            (terrain.HasSupport(u.Pose.Position) && !terrain.AtRim(u.Pose.Position)) ||
            Math.Abs(u.Z - terrain.DeckHeightAt(u.Pose.Position)) > Precision)
            return us;
        bool OverGap(long time)
        {
            var at = path.At((double)time / us);
            return !GroundMotion.Supports(at, u.Design).Any(terrain.HasSupport);
        }
        long left = 0, right = us;
        // A fast span can end exactly at the opposite rim.
        if (!OverGap(right))
        {
            right = (us + 1) / 2;
            if (!OverGap(right)) return us;
        }
        while (right - left > 1)
        {
            long mid = (left + right) / 2;
            if (OverGap(mid)) right = mid;
            else left = mid;
        }
        return right;
    }

    internal static bool RestsOn(Obstacle body, Obstacle other, Terrain terrain) =>
        Math.Abs(body.Bottom(terrain) - other.Bottom(terrain) - other.Height) <= Precision &&
        body.Center.DistanceTo(other.Center) < body.Radius + other.Radius - Precision;

    public static bool Supported(BattleUnit u, BattleUnit[] units, Terrain terrain, IReadOnlyList<Obstacle> obstacles)
    {
        if (OnGround(u, terrain, departing: true)) return true;
        bool AttachedPart(BattleUnit unit, string id) => unit.Design.OnBoard(id) || unit.Design.Towed(id);
        // A resting vehicle often remains on the same part for many steps.
        // A contact only suggests a candidate. Test both bodies in their current poses.
        if (u.Contact.Touches is { } touches)
            foreach (var touch in touches)
            {
                if (touch.Vehicle == null || touch.OtherPart == null || !AttachedPart(u, touch.Part)) continue;
                var other = Array.Find(units, v => v.Vehicle == touch.Vehicle);
                if (other == null || other == u || other.Launch.Mount?.Carrier == u.Vehicle ||
                    !other.Design.Parts.Any(p => p.Id == touch.OtherPart) || !AttachedPart(other, touch.OtherPart)) continue;
                if (RestsOn(Obstacle.From(u.World(touch.Part), u.Design.Get(touch.Part).Profile),
                    Obstacle.From(other.World(touch.OtherPart), other.Design.Get(touch.OtherPart).Profile), terrain)) return true;
            }
        foreach (var part in u.Design.Parts)
        {
            if (!AttachedPart(u, part.Id)) continue;
            var body = Obstacle.From(u.World(part.Id), part.Profile);
            if (part != GroundMotion.Support(u.Design, part.Id) && body.Center != u.Pose.Position &&
                Math.Abs(body.Bottom(terrain) - terrain.HeightAt(body.Center)) <= Precision)
                return true;
            if (terrain.Obstacles.Any(o => RestsOn(body, o, terrain)) || obstacles.Any(o => RestsOn(body, o, terrain))) return true;
            foreach (var other in units)
            {
                if (other == u || other.Launch.Mount?.Carrier == u.Vehicle) continue;
                foreach (var candidate in other.Design.Parts)
                    if (AttachedPart(other, candidate.Id) &&
                        RestsOn(body, Obstacle.From(other.World(candidate.Id), candidate.Profile), terrain)) return true;
            }
        }
        return false;
    }

    // Called after releases, service changes and removal of supporting solids.
    public static void Refresh(BattleUnit[] units, Terrain terrain, IReadOnlyList<Obstacle> obstacles)
    {
        foreach (var u in units)
        {
            // A dead power source still permits passive glide. A disabled
            // airframe cannot continue powered flight, glide or transition.
            if (u.Flight?.Airborne == true && !u.Payload.Operational(u.Design.Root.Id)) Flight.Interrupt(u);
            bool falling = u.Launch.Mount == null && u.Flight?.Airborne != true && !Supported(u, units, terrain, obstacles);
            if (falling)
            {
                u.Launch.Interrupt();
                if (u.Flight is { Suspended: false }) u.Flight = null;
                falling = !Flight.Recover(u);
                if (falling && !u.Contact.Falling)
                    u.Velocity = u.Velocity with { Z = Math.Min(0, u.Velocity.Z), Yaw = 0 };
            }
            if (falling != u.Contact.Falling) u.Contact = u.Contact with { Falling = falling };
        }
    }

    private static Transform3 AtPoint(BattleUnit u, string part, Point point, Terrain terrain)
    {
        if (u.Actuator is { } stroke && stroke.Driven.Contains(part)) return stroke.Velocity(point);
        var v = u.Velocity;
        double z = v.Z;
        if (u.Design.Towed(part))
        {
            // All parts on the trailer rise at its support centre's rate.
            // A step ends at each terrain seam, so use the incoming face.
            var local = u.Design.PoseOf(GroundMotion.Support(u.Design, part).Id);
            var carrier = u.Path.At(.5);
            var sample = carrier.Then(local);
            var slope = terrain.SlopeAt(new(sample.X, sample.Y));
            var baseSlope = terrain.SlopeAt(new(carrier.X, carrier.Y));
            var support = u.Position.Then(local);
            z += slope.X * (v.X - v.Yaw * (support.Y - u.Position.Y))
                + slope.Y * (v.Y + v.Yaw * (support.X - u.Position.X))
                - baseSlope.X * v.X - baseSlope.Y * v.Y;
        }
        return new(v.X - v.Yaw * (point.Y - u.Position.Y), v.Y + v.Yaw * (point.X - u.Position.X), z);
    }

    private static string Assembly(BattleUnit u) => u.Launch.Mount?.Carrier ?? u.Vehicle;
    private static bool Attached(BattleUnit a, BattleUnit b) => Assembly(a) == Assembly(b);

    // The rigid hitch stops the full assembly together. Count towed parts
    // once for inertia, separately from the payload used for drive limits.
    private static double Mass(BattleUnit body, BattleUnit[] units) => units.Where(c => Attached(body, c)).Sum(c =>
        c.Mass + c.Design.Parts.Where(p => c.Design.Towed(p.Id)).Sum(p => p.Profile.MassKg));

    private static double Severity(BattleUnit u, Hit hit, BattleUnit[] units, Terrain terrain)
    {
        var v = AtPoint(u, hit.Part.Id, hit.Point, terrain);
        double kg = Mass(u, units);
        if (hit.Other is { } other)
        {
            v = Minus(v, AtPoint(other, hit.Key.OtherPart!, hit.Point, terrain));
            double second = Mass(other, units);
            if (!Attached(u, other)) kg = kg * second / (kg + second);
        }
        return kg * (v.X * v.X + v.Y * v.Y + v.Z * v.Z);
    }

    // Logical contact tolerances are independent of the time-of-impact solver.
    private const double EntryGap = .001, ReleaseGap = .003;

    private static bool WithinGap(Touch touch, BattleUnit u, BattleUnit[] units, Terrain terrain,
        IReadOnlyList<Obstacle> obstacles, double gap)
    {
        if (!u.Design.OnBoard(touch.Part) && !u.Design.Towed(touch.Part)) return false;
        var body = Obstacle.From(u.World(touch.Part), u.Design.Get(touch.Part).Profile);
        var p = body.Center;
        if (touch.Surface == "edge")
            return Math.Min(Math.Min(p.X, terrain.Width - p.X), Math.Min(p.Y, terrain.Height - p.Y)) <= body.Radius + gap;
        if (touch.Surface == "rim") return terrain.AtRim(p, gap);
        if (touch.Surface == "ground")
            return body.Bottom(terrain) <= terrain.ContactHeight(p, body.Bottom(terrain)) + gap;
        var other = touch.Solid;
        if (other == null)
        {
            var target = units.SingleOrDefault(o => o.Vehicle == touch.Vehicle);
            if (target == null || touch.OtherPart is not string id || !target.Design.Parts.Any(a => a.Id == id))
                return false;
            other = Obstacle.From(target.World(id), target.Design.Get(id).Profile);
        }
        else if (!terrain.Obstacles.Contains(other) && !obstacles.Contains(other)) return false;
        return p.DistanceTo(other.Center) <= body.Radius + other.Radius + gap &&
            body.Bottom(terrain) <= other.Bottom(terrain) + other.Height + gap &&
            other.Bottom(terrain) <= body.Bottom(terrain) + body.Height + gap;
    }

    public static void Resolve(BattleUnit[] units, Terrain terrain, long nowUs, Journal journal,
        IReadOnlyList<Obstacle> obstacles, Action<BattleUnit, Hit>? onImpact = null)
    {
        HashSet<(string, string?, Obstacle?)>? heard = null;
        // Every pair sees the same pre-reaction velocities. A receiver gets
        // the maximum severity per pair and the sum of those damage amounts.
        foreach (var u in units)
        {
            var old = u.Contact.Touches;
            bool attachedHit = units.Any(c => c != u && Attached(c, u) && c.Hits.Count != 0);
            if (u.Hits.Count == 0 && !attachedHit && old == null && !u.Contact.Blocked && !u.Contact.Landed) continue;
            var held = old?.Where(t => WithinGap(t, u, units, terrain, obstacles, ReleaseGap)).ToArray() ?? [];
            bool landed = false;
            if (!attachedHit && u.Hits.Count > 0 && u.Hits.All(h => h.Key.Surface == "ground" && h.Part.Profile.Kind == PartKind.Drive))
            {
                var slope = terrain.SlopeAt(u.Pose.Position);
                bool suitable = terrain.SurfaceAt(u.Pose.Position) is SurfaceKind.Soil or SurfaceKind.Road;
                landed = Flight.CanLand(u, u.Velocity, double.Hypot(slope.X, slope.Y), suitable);
            }
            bool blocked = attachedHit || u.Hits.Count > 0 && !landed;
            if (blocked)
            {
                var fresh = u.Hits.Where(h => !held.Contains(h.Key));
                foreach (var hit in fresh)
                {
                    bool impact = hit.Load != null
                        ? DamageLoad(hit.Other!, hit.Load, units, terrain, journal, nowUs)
                        : hit.Key.Surface != "edge" && Severity(u, hit, units, terrain) > 0;
                    if (!impact || onImpact == null) continue;
                    // Opposite sides and multiple parts of one collision share one pulse.
                    var a = Assembly(u);
                    var b = hit.Other == null ? null : Assembly(hit.Other);
                    if (b != null && string.CompareOrdinal(a, b) > 0) (a, b) = (b, a);
                    if ((heard ??= []).Add((a, b, hit.Key.Solid))) onImpact(u, hit);
                }
                foreach (var receiver in fresh.Where(h => h.Load == null).GroupBy(h => h.Part))
                {
                    var profile = receiver.Key.Profile.Resistance.Contact;
                    double damage = receiver.GroupBy(h => h.Other == null ? null : Assembly(h.Other))
                        .Sum(pair => profile.Damage(pair.Max(h => Severity(u, h, units, terrain))));
                    string detail = u.Payload.ReceiveContact(receiver.Key, damage);
                    journal.Add(nowUs, "contact", u.Vehicle, Invariant($"Удар · {detail} · урон {damage:0.###}"));
                }
                // The surface may have been removed at the same event.
                held = [.. held.Union(u.Hits.Select(h => h.Key)
                    .Where(t => WithinGap(t, u, units, terrain, obstacles, EntryGap)))];
            }
            u.Contact = new(u.Contact.Falling, held.Length == 0 ? null : held, blocked, landed);
        }
        foreach (var u in units)
        {
            if (u.Contact.Landed)
            {
                Flight.Touchdown(u, u.Velocity);
                u.Velocity = u.Flight?.Rolling == true ? u.Velocity with { Z = 0, Yaw = 0 } : default;
                journal.Add(nowUs, "touchdown", u.Vehicle, "Штатное посадочное касание");
            }
            else if (u.Contact.Blocked)
            {
                if (u.Launch.Action != LaunchAction.None)
                    journal.Add(nowUs, "launch", u.Vehicle, "Старт прерван препятствием");
                u.Launch.Interrupt();
                u.Velocity = default;
                // Preserve the paid transition fraction through this impact.
                // Refresh will choose motion after all support changes settle.
                Flight.Interrupt(u, u.NextProgress);
            }
        }
    }
}
