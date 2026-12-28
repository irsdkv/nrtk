using static System.FormattableString;

namespace Nrtk;

public sealed partial class Mechanics
{
    // A hit above the ground completes the operation. The detached body
    // remains in the world and can fall again if its support moves away.
    private readonly Dictionary<string, double> aboveGround = [];
    internal bool HasLoads => aboveGround.Count != 0 || Falling(active);

    internal IEnumerable<(Part Root, double Speed, bool First)> Loads()
    {
        if (Falling(active)) yield return (Design.Get(active!.PartId), fallSpeed, true);
        foreach (var (id, speed) in aboveGround) yield return (Design.Get(id), speed, false);
    }

    internal void Commit(Contacts.Drop step)
    {
        var root = Design.Get(step.Root.Id);
        if (root.Local.Z != step.Z)
            assembly.Design = Replace(root with { Local = root.Local with { Z = step.Z } });
        if (step.First)
        {
            fallSpeed = step.Hit == null ? step.Speed : 0;
            if (step.Hit == null) return;
            active = null;
        }
        if (step.Hit is { Ground: true }) aboveGround.Remove(root.Id);
        else aboveGround[root.Id] = step.AfterSpeed;
    }

    // Standalone operation supplies fixed obstacles. Episodes supply trajectories
    // on their shared clock and apply contact damage to the participating units.
    private IEnumerable<Contacts.Drop> Drops(long us, Pose carrier, IReadOnlyList<Obstacle> others)
    {
        foreach (var (root, speed, first) in Loads())
        {
            var fixedBodies = Design.Parts.Except(Subtree(root.Id)).Select(p => Body(carrier, p));
            var supports = fixedBodies.Concat(terrain.Obstacles).Concat(others).Select(o => new Contacts.Support(o)).ToArray();
            yield return Contacts.PlanDrop(this, terrain, root, speed, first, us, supports);
        }
    }

    public long LimitInterval(long intervalUs, Pose carrier, Func<string, bool> hasPower, IReadOnlyList<Obstacle> others) =>
        Drops(intervalUs, carrier, others).Select(d => d.Us)
            .Append(Propose(intervalUs, carrier, hasPower, others)?.Us ?? intervalUs).Min();

    public string? Advance(long elapsedUs, Pose carrier, Func<string, bool> hasPower, IReadOnlyList<Obstacle> others,
        bool stationary = true)
    {
        var steps = Drops(elapsedUs, carrier, others).ToArray();
        var stroke = stationary ? Propose(elapsedUs, carrier, hasPower, others) : null;
        if (stroke != null) Commit(stroke);
        var result = FinishActuator(stroke, carrier, others, stationary);
        foreach (var step in steps)
        {
            Commit(step);
            if (step.Hit != null) result = $"Часть {step.Root.Id} на опоре.";
        }
        return result;
    }
}

internal static partial class Contacts
{
    internal sealed record LoadHit(Part Part, Transform3 Point, bool Ground, BattleUnit? Receiver, Part? Other,
        double ReceiverSpeed = 0, double AfterSpeed = 0);
    internal sealed record Drop(Part Root, bool First, long Us, double Z, double Speed, LoadHit? Hit,
        Trajectory? Motion = null)
    {
        public double Descent => Root.Local.Z - Z;
        public double AfterSpeed => Hit?.AfterSpeed ?? Speed;
    }

    // Both the incoming trajectory and the endpoint after impact matter
    // when one descending body catches another in the same interval.
    internal readonly record struct Support(Obstacle Shape, BattleUnit? Unit = null, Part? Part = null,
        Func<double, Transform3>? Path = null, double Error = 0, Drop? Lower = null)
    {
        public Obstacle At(double t)
        {
            if (Lower?.Motion is { } path)
                return Shape with { BaseZ = Shape.BaseZ + (path.At(t).Z - path.Start.Z) };
            if (Path == null) return Shape;
            var at = Path(t);
            return Shape with { Center = new(at.X, at.Y), BaseZ = at.Z };
        }
    }

    internal static List<Support> Supports(BattleUnit[] units, IEnumerable<BattleUnit> owners, Terrain terrain,
        IReadOnlyList<Obstacle> sites)
    {
        List<Support> result = [.. terrain.Obstacles.Concat(sites).Select(o => new Support(o))];
        foreach (var b in Bodies(units, terrain))
        {
            var at = b.At(0);
            result.Add(new(new(new(at.X, at.Y), b.Radius, b.Height, at.Z), b.Unit, b.Part, b.At, b.Error));
        }
        foreach (var unit in owners)
            foreach (var p in unit.Mechanics.Detached())
                result.Add(new(p.Body, unit, unit.Design.Get(p.Id)));
        return result;
    }

    internal static void ProjectLoad(List<Support> supports, BattleUnit owner, Drop step)
    {
        if (step.Motion is not { } path) return;
        foreach (var part in owner.Mechanics.Subtree(step.Root.Id))
        {
            int i = supports.FindIndex(s => s.Unit == owner && s.Part == part);
            supports[i] = supports[i] with { Lower = step, Error = Curvature(path, 0) };
        }
    }

    internal static Drop PlanDrop(Mechanics mechanics, Terrain terrain, Part root, double speed, bool first,
        long interval, IReadOnlyList<Support> supports)
    {
        var path = FreeFall(root.Local, new(0, 0, -speed), interval, Mechanics.FallLimitMps);
        var parts = mechanics.Subtree(root.Id).ToArray();
        var shapes = parts.Select(mechanics.LooseBody).ToArray();
        var others = supports.Where(s => s.Unit?.Mechanics != mechanics || !parts.Contains(s.Part!)).ToArray();

        // A loose load has no clamp. Its support can slide out underneath
        // it. Re-propose at the first unsupported microsecond.
        bool Supported(double t) => shapes.Any(a => others.Any(b => b.Lower == null && RestsOn(a, b.At(t), terrain)));
        if (!first && speed == 0 && Supported(0))
        {
            long left = 0, right = interval;
            if (!Supported(1))
                while (right - left > 1)
                {
                    long mid = (right + left) / 2;
                    if (Supported((double)mid / interval)) left = mid;
                    else right = mid;
                }
            return new(root, first, right, root.Local.Z, 0, null);
        }

        double time = double.PositiveInfinity, z = path.End.Z;
        long side = path.IntervalUs;
        LoadHit? hit = null;
        Drop? riding = null;
        double error = Curvature(path, 0);
        foreach (var (part, shape) in parts.Zip(shapes))
        {
            double bottom = shape.Bottom(terrain);
            var center = shape.Center;
            double ground = terrain.ContactHeight(center, bottom);
            Test(new(new(center, 0, 0, ground)), true);
            foreach (var support in others) Test(support, false);

            void Test(Support support, bool floor)
            {
                // A catch removes relative speed. Keep sweeping for other
                // obstacles, but do not damage the same pair on every tick.
                if (!first && support.Lower is { } lower && RestsOn(shape, support.Shape, terrain))
                {
                    riding = lower;
                    return;
                }
                double radius = shape.Radius + support.Shape.Radius;
                Transform3 Relative(double t)
                {
                    var other = support.At(t);
                    return new(center.X - other.Center.X, center.Y - other.Center.Y,
                        bottom + path.At(t).Z - root.Local.Z - other.Bottom(terrain));
                }
                // Only crossing the upper face supplies vertical support.
                // Lateral obstructions belong to carrier motion.
                if (Sweep(Relative, radius, shape.Height, support.Shape.Height, error + support.Error) is not double t ||
                    t >= time) return;
                if (Math.Abs(Relative(t).Z - support.Shape.Height) > Precision)
                {
                    // Re-propose the receiver's motion against the new height
                    // in the last microsecond before a lateral collision.
                    if (t * path.IntervalUs > 1)
                        side = Math.Min(side, (long)Math.Ceiling(t * path.IntervalUs) - 1);
                    return;
                }
                time = t;
                var face = support.At(t);
                double top = face.Bottom(terrain) + face.Height;
                // The shared clock rounds up to a whole microsecond. Seat the
                // load on the receiver's committed height, even on a grade.
                double end = support.Lower is { } receiver
                    ? support.Shape.Bottom(terrain) - receiver.Descent
                    : support.At(1).Bottom(terrain);
                z = root.Local.Z + end + face.Height - bottom;
                var point = new Transform3(center.X + (face.Center.X - center.X) * shape.Radius / radius,
                    center.Y + (face.Center.Y - center.Y) * shape.Radius / radius, top);
                hit = new(part, point, floor, support.Unit, support.Part,
                    -support.Lower?.Motion?.Velocity(t).Z ?? 0, support.Lower?.AfterSpeed ?? 0);
            }
        }
        if (side < path.IntervalUs && side < time * path.IntervalUs)
            return new(root, first, side, path.At((double)side / path.IntervalUs).Z,
                -path.Velocity((double)side / path.IntervalUs).Z, null);
        if (hit == null && riding != null)
            return new(root, false, riding.Us, root.Local.Z - riding.Descent, riding.AfterSpeed, null, path);
        if (hit == null) return new(root, first, path.IntervalUs, z, -path.After.Z, null, path);
        long us = Math.Max(1, (long)Math.Ceiling(time * path.IntervalUs - 1e-7));
        return new(root, first, us, z, -path.Velocity(time).Z, hit, path);
    }

    internal static bool DamageLoad(BattleUnit unit, Drop drop, BattleUnit[] units, Terrain terrain, Journal journal, long nowUs,
        Command? source = null)
    {
        var hit = drop.Hit!;
        double kg = unit.Design.MassKg(drop.Root.Id);
        var v = new Transform3(0, 0, -drop.Speed);
        if (hit.Receiver is { } receiver && hit.Other is { } part)
        {
            bool attached = receiver.Design.OnBoard(part.Id) || receiver.Design.Towed(part.Id);
            var root = part;
            while (root.Parent != null) root = receiver.Design.Get(root.Parent);
            double other = attached ? Mass(receiver, units) : receiver.Design.MassKg(root.Id);
            if (attached) v = Minus(v, AtPoint(receiver, part.Id, new(hit.Point.X, hit.Point.Y), terrain));
            else v = v with { Z = v.Z + hit.ReceiverSpeed };
            kg = kg * other / (kg + other);
            Apply(receiver, part);
        }
        Apply(unit, hit.Part);
        return v.X != 0 || v.Y != 0 || v.Z != 0;

        void Apply(BattleUnit owner, Part part)
        {
            double severity = kg * (v.X * v.X + v.Y * v.Y + v.Z * v.Z);
            double damage = part.Profile.Resistance.Contact.Damage(severity);
            var detail = owner.Payload.ReceiveContact(part, damage, owner == unit ? null : source);
            journal.Add(nowUs, "contact", owner.Vehicle, Invariant($"Удар груза · {detail} · урон {damage:0.###}"));
        }
    }
}

public sealed partial class Episode
{
    private readonly List<(BattleUnit Owner, Contacts.Drop Drop)> drops = [];

    private long LimitDrops(long us)
    {
        drops.Clear();
        if (!roster.Any(u => u.PartsOnMap && u.Mechanics.HasLoads)) return us;
        var supports = Contacts.Supports(units, FieldOwners, Terrain, Fields.Obstacles);
        // Vertical motion can only be arrested by a surface below. Publish
        // each lower subtree's trajectory before sweeping the next load.
        var loads = FieldOwners.SelectMany(u => u.Mechanics.Loads().Select(load => (Unit: u, Load: load)))
            .OrderBy(item => item.Unit.Mechanics.Subtree(item.Load.Root.Id)
                .Min(p => item.Unit.Mechanics.LooseBody(p).Bottom(Terrain))).ToArray();
        foreach (var (u, load) in loads)
        {
            var step = Contacts.PlanDrop(u.Mechanics, Terrain, load.Root, load.Speed, load.First, us, supports);
            if (step.Us < us) return step.Us;
            drops.Add((u, step));
            if (drops.Count < loads.Length) Contacts.ProjectLoad(supports, u, step);
        }
        return us;
    }

    partial void OnLoadImpact(string vehicle, string part, Transform3 position, long timeUs,
        string? receiver, string? receiverPart, bool contactObserved = false);

    // Carrier motion sees loose shapes as obstacles. Bind a struck shape to
    // its part before updating its pose, so one contact damages both sides.
    private void SettleDrops()
    {
        foreach (var (owner, step) in drops)
        {
            if (step.Z != step.Root.Local.Z) BindSideHits(owner, step);
            owner.Mechanics.Commit(step);
        }
        foreach (var (owner, step) in drops)
        {
            if (step.Hit is not { } hit) continue;
            // Only the first support struck by the actual released load belongs
            // to its command. A later fall or a loose body is ordinary contact.
            var source = step.First && owner.Drop?.DropPart == step.Root.Id ? owner.Drop.Command : null;
            bool impact = Contacts.DamageLoad(owner, step, units, Terrain, journal, NowUs, source);
            if (impact)
                ObserveImpact(hit.Point, hit.Ground || hit.Receiver != null && GroundCoupled(hit.Receiver, hit.Other!.Id),
                    owner, hit.Part.Id);
            if (step.First)
                OnLoadImpact(owner.Vehicle, step.Root.Id, hit.Point, NowUs, hit.Receiver?.Vehicle, hit.Other?.Id, impact);
        }
    }

    private void BindSideHits(BattleUnit owner, Contacts.Drop step)
    {
        foreach (var unit in units)
            for (int i = 0; i < unit.Hits.Count; i++)
            {
                var hit = unit.Hits[i];
                if (hit.Key.Solid is not { } solid) continue;
                var part = owner.Mechanics.Subtree(step.Root.Id).FirstOrDefault(p => owner.Mechanics.LooseBody(p) == solid);
                if (part == null) continue;
                var side = new Contacts.LoadHit(part, new(hit.Point.X, hit.Point.Y, solid.Bottom(Terrain)), false, unit, hit.Part);
                unit.Hits[i] = hit with
                {
                    Key = hit.Key with { Vehicle = owner.Vehicle, OtherPart = part.Id, Solid = null },
                    Other = owner, Load = step with { Hit = side }
                };
            }
    }
}
