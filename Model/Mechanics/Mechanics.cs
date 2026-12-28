using System.Text.Json.Serialization;

namespace Nrtk;

public enum MechanicalAction { Move, Release, Place, Cancel }
public sealed record MechanicalCommand(string PartId, MechanicalAction Action, double Target = 0);
public sealed record MechanicalState(MechanicalCommand? Active, double FallSpeedMps,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] Dictionary<string, double>? AboveGround = null);

// A slide carries the load to its stop before release. Once detached the
// same load falls independently, without a powered actuator or carrier lock.
public sealed partial class Mechanics
{
    internal const double FallLimitMps = 15;
    private readonly AssemblyRuntime assembly;
    private readonly Terrain terrain;
    private AssemblyDesign Design => assembly.Design;
    private MechanicalCommand? active;
    private double fallSpeed;

    public Mechanics(AssemblyRuntime assembly, Pose initialPose, Terrain terrain)
    {
        this.assembly = assembly;
        this.terrain = terrain;
        // Only authored loose roots need conversion. Releases and saves already use world poses.
        var frame = new Transform3(initialPose.Position.X, initialPose.Position.Y, 0, initialPose.Heading);
        assembly.Design = Design with { Parts = Design.Parts.Select(part =>
        {
            if (part.Parent != null || part == Design.Root) return part;
            var at = frame.Then(part.Local);
            Point center = new(at.X, at.Y);
            // Out-of-bounds placements are rejected on entry, including later reserve arrivals.
            if (terrain.Contains(center)) at = at with { Z = at.Z + terrain.HeightAt(center) };
            return part with { Local = at };
        }).ToArray() };
        TrackLooseSupports();
    }

    // A loose assembly above the terrain may rest on another moving body.
    // Older saves record only released loads. Preserve their actual speeds.
    private void TrackLooseSupports()
    {
        foreach (var root in Design.Parts)
        {
            if (root.Parent != null || root == Design.Root || active?.PartId == root.Id) continue;
            if (Subtree(root.Id).Select(LooseBody).All(body =>
                terrain.Contains(body.Center) && Clearance(body) > 1e-9))
                aboveGround.TryAdd(root.Id, 0);
        }
    }

    public Func<string, bool> Operational { get; set; } = _ => true;
    private bool Falling(MechanicalCommand? command) =>
        command?.Action == MechanicalAction.Release && Design.Get(command.PartId).Parent == null;

    public bool RequiresStop => active != null && !Falling(active);

    // A conditional load is paid for only after the actual separation pose clears.
    internal Func<Part, Transform3, string?>? BeforeRelease { get; set; }
    internal Func<double>? SupportZ { get; init; }

    public Transform3 World(Pose carrier, string id) => Design.OnBoard(id) || Design.Towed(id)
        ? GroundMotion.World(carrier, terrain, Design, id, SupportZ?.Invoke()) : Design.PoseOf(id);

    internal Obstacle LooseBody(Part part) => Obstacle.From(Design.PoseOf(part.Id), part.Profile);

    // Mounted parts of one loose assembly can share a volume. A cable alone
    // does not make two separate roots a single assembly.
    internal IEnumerable<Obstacle[]> LooseGroups()
    {
        foreach (var root in Design.Parts)
            if (root.Parent == null && root != Design.Root)
                yield return Subtree(root.Id).Select(LooseBody).ToArray();
    }

    internal IEnumerable<Part> LooseParts =>
        !Design.Parts.Any(p => p.Parent == null && p.Profile.Kind != PartKind.Platform) ? [] : Design.Parts
        .Where(p => !Design.OnBoard(p.Id) && !Design.Towed(p.Id));

    public IReadOnlyList<Obstacle> LooseBodies => LooseParts.Select(LooseBody).ToArray();

    internal DetachedPart[] Detached() => LooseParts.Select(p =>
        new DetachedPart(p.Id, p.Profile.Name, p.Profile.Kind, p.Profile.Skin, LooseBody(p))).ToArray();

    public IReadOnlyDictionary<string, double> Requests
    {
        get
        {
            if (RequiresStop && Actuator(active!) is { } drive && Controlled(drive))
                return new Dictionary<string, double> { [drive.Id] = drive.Profile.Joint!.Watts };
            return System.Collections.ObjectModel.ReadOnlyDictionary<string, double>.Empty;
        }
    }

    private Part? Actuator(MechanicalCommand command)
    {
        var part = Design.Get(command.PartId);
        if (command.Action == MechanicalAction.Move) return part;
        return part.Parent is { } id ? Design.Get(id) : null;
    }

    private bool Controlled(Part drive) => Operational(Design.Root.Id) && Design.Installed(drive.Id)
        && Design.Owner(FunctionKind.Controller) is { } controller && Design.Installed(controller.Id)
        && Design.Linked(controller.Id, drive.Id, Service.Control, Operational);

    public string? Request(MechanicalCommand command, Pose carrier, bool stationary, IReadOnlyList<Obstacle> others)
    {
        if (command.Action == MechanicalAction.Cancel)
        {
            if (!RequiresStop || active!.PartId != command.PartId) return "Нет такой операции для отмены.";
            active = null;
            return null;
        }
        if (active != null) return "Механизм занят.";
        if (!stationary) return "Для операции нужна неподвижная машина.";
        if (!Enum.IsDefined(command.Action) || !double.IsFinite(command.Target))
            return "Недопустимая команда механизма.";
        var part = Design.Parts.FirstOrDefault(p => p.Id == command.PartId);
        if (part is null || !Design.OnBoard(part.Id) &&
            !(command.Action == MechanicalAction.Release && Design.Towed(part.Id)))
            return "Часть отсутствует на носителе.";

        if (command.Action is MechanicalAction.Release or MechanicalAction.Place)
        {
            if (part.Parent is null) return "Нельзя освободить сам носитель.";
            var world = World(carrier, part.Id);
            AssemblyDesign detached;
            try { detached = Design.Move(part.Id, null, null, world); }
            catch (ArgumentException ex) { return ex.Message; }

            var holder = Design.Get(part.Parent);
            if (command.Action == MechanicalAction.Release && holder.Profile.Joint is { Axis: JointAxis.Slide } slide)
            {
                if (holder.Offset < slide.Max)
                    return Start(holder, command with { Target = slide.Max }, carrier, others);
                if (!Controlled(holder)) return "Недоступен привод или связь с контроллером.";
            }
            double clearance = Subtree(part.Id).Min(p => Clearance(Body(carrier, p)));
            if (clearance < -1e-9) return "Груз пересекает опору.";
            if (command.Action == MechanicalAction.Place)
            {
                if (holder.Profile.Joint?.Axis != JointAxis.Winch) return "Для установки нужна подвеска на лебёдке.";
                command = command with { Target = holder.Offset + clearance };
            }
            else
            {
                // Only the separation pose has to be clear. A receiver below
                // may arrive or leave after separation.
                var moving = Subtree(part.Id).ToArray();
                var fixedBodies = Design.Parts.Except(moving).Select(p => Body(carrier, p)).Concat(others).ToArray();
                bool supported = false;
                foreach (var child in moving)
                {
                    var body = Body(carrier, child);
                    if (!terrain.CanStand(body, fixedBodies)) return "Освобождаемый груз пересекает препятствие.";
                    supported |= fixedBodies.Concat(terrain.Obstacles).Any(o => Contacts.RestsOn(body, o, terrain));
                }
                if (BeforeRelease?.Invoke(part, world) is { } reason) return reason;
                if (clearance > 1e-9)
                {
                    if (supported) aboveGround[part.Id] = 0;
                    else active = command with { Target = world.Z - clearance };
                }
            }
            if (command.Action == MechanicalAction.Release || clearance <= 1e-9)
            {
                assembly.Design = detached;
                return null;
            }
        }

        return Start(Actuator(command)!, command, carrier, others);
    }

    private string? Start(Part drive, MechanicalCommand command, Pose carrier, IReadOnlyList<Obstacle> others)
    {
        if (drive.Profile.Joint is not { } joint) return "У части нет подвижного крепления.";
        if (!Controlled(drive)) return "Недоступен привод или связь с контроллером.";
        if (command.Target < joint.Min || command.Target > joint.Max) return "Положение за пределами хода.";
        if (command.Target == drive.Offset) return null;
        try { ValidateTravel(drive, command.Target); }
        catch (ArgumentException ex) { return ex.Message; }
        if (Sweep(drive, carrier, others, command.Target - drive.Offset) < 1)
            return "Путь закреплённой нагрузки перекрыт.";
        active = command;
        return null;
    }

    private void ValidateTravel(Part drive, double target)
    {
        Replace(drive with { Offset = target }).Validate(false);
        if (drive.Profile.Joint!.Axis != JointAxis.Yaw) return;

        // A rotating corner reaches each extreme along an ancestor mount axis
        // when its radius is parallel to that axis. Only test crossings on this arc.
        var pivot = Design.PoseOf(drive.Id);
        double turn = target - drive.Offset;
        var cuts = new List<double>();
        for (var node = drive; node.Parent != null; node = Design.Get(node.Parent))
        {
            var (sin, cos) = Math.SinCos(Design.MountPose(node.Parent, node.Mount!).Yaw);
            foreach (var part in Subtree(drive.Id).Skip(1))
            {
                var pose = Design.PoseOf(part.Id);
                foreach (double x in new[] { -.5, .5 })
                foreach (double y in new[] { -.5, .5 })
                {
                    var corner = pose.Then(new(x * part.Profile.LengthM, y * part.Profile.WidthM, 0));
                    var arc = new Path2(new(corner.X - pivot.X, corner.Y - pivot.Y), default, default, turn);
                    arc.Crossings(cuts, cos, sin, 0);
                    arc.Crossings(cuts, -sin, cos, 0);
                }
            }
        }
        foreach (double t in cuts.Distinct())
            Replace(drive with { Offset = drive.Offset + t * turn }).Validate(false);
    }

    private AssemblyDesign Replace(Part updated) => Design with
    {
        Parts = Design.Parts.Select(p => p.Id == updated.Id ? updated : p).ToArray()
    };

    internal IEnumerable<Part> Subtree(string id)
    {
        yield return Design.Get(id);
        foreach (var child in Design.Parts.Where(p => p.Parent == id))
            foreach (var p in Subtree(child.Id)) yield return p;
    }

    private Obstacle Body(Pose carrier, Part part) => Obstacle.From(World(carrier, part.Id), part.Profile);
    private double Clearance(Obstacle body) => body.BaseZ!.Value - terrain.ContactHeight(body.Center, body.BaseZ.Value);

    private static Transform3 Motion(JointAxis axis, double yaw, double d) => axis switch
    {
        JointAxis.Yaw => new(0, 0, 0, d),
        JointAxis.Slide => new(-Math.Sin(yaw) * d, Math.Cos(yaw) * d, 0),
        JointAxis.Winch => new(0, 0, -d),
        _ => new(0, 0, d)
    };

    // Only the outgoing mounts move. Test each swept volume against the fixed
    // assembly as well as the terrain and other machines.
    private double Sweep(Part part, Pose carrier, IReadOnlyList<Obstacle> others, double delta)
    {
        var moving = Subtree(part.Id).Skip(1).ToArray();
        var stationary = Design.Parts.Except(moving).Select(p => Body(carrier, p)).ToArray();
        var axis = part.Profile.Joint!.Axis;
        var pivot = World(carrier, part.Id);
        var motion = Motion(axis, pivot.Yaw, delta);
        double fraction = 1;
        foreach (var child in moving)
        {
            var body = Body(carrier, child);
            if (motion.Z < 0 && Clearance(body) + motion.Z < -1e-9)
                fraction = Math.Min(fraction, Math.Max(0, Clearance(body) / -motion.Z));
            // Adjacent assembled parts can share a mounting volume.
            var blockers = stationary.Where(o => !o.Overlaps(body, terrain)).Concat(others).ToArray();
            if (axis == JointAxis.Slide)
            {
                var path = new Path2(body.Center, new(motion.X, motion.Y), default, 0);
                fraction = terrain.Sweep(body, path, default, default, blockers, fraction, checkGround: true);
            }
            else fraction = Math.Min(fraction, terrain.Sweep(body, new(pivot.X, pivot.Y), motion.Yaw, motion.Z, blockers));
        }
        return fraction;
    }

    // A powered joint moves only its outgoing mounts on a stationary carrier.
    // Keep the incoming rate through contact even if movement stops mid-step.
    internal sealed record Stroke(Part Part, double Position, long Us, bool Finished, bool Blocked,
        Transform3 Pivot, HashSet<string> Driven, double Rate)
    {
        private double Travel => Position - Part.Offset;

        public Stroke Stop(double t) => this with
        {
            Position = Part.Offset + t * Travel, Finished = true, Blocked = true
        };

        public Transform3 At(Transform3 start, double t)
        {
            var d = Motion(Part.Profile.Joint!.Axis, Pivot.Yaw, Travel);
            var path = new Path2(new(start.X, start.Y), new(d.X, d.Y), new(Pivot.X, Pivot.Y), d.Yaw);
            var p = path.At(t);
            return new(p.X, p.Y, start.Z + d.Z * t, start.Yaw + d.Yaw * t);
        }

        public double Error(Transform3 start) => Part.Profile.Joint!.Axis == JointAxis.Yaw
            ? double.Hypot(start.X - Pivot.X, start.Y - Pivot.Y) * Travel * Travel / 8 : 0;

        public Transform3 Velocity(Point at)
        {
            var v = Motion(Part.Profile.Joint!.Axis, Pivot.Yaw, Rate);
            return new(v.X - v.Yaw * (at.Y - Pivot.Y), v.Y + v.Yaw * (at.X - Pivot.X), v.Z);
        }
    }

    internal Stroke? Propose(long intervalUs, Pose carrier, Func<string, bool> hasPower, IReadOnlyList<Obstacle> others)
    {
        if (!RequiresStop) return null;
        var part = Actuator(active!)!;
        if (!Controlled(part) || !hasPower(part.Id)) return null;

        double delta = active!.Target - part.Offset;
        double fraction = Sweep(part, carrier, others, delta);
        double rate = part.Profile.Joint!.Rate;
        double eventUs = Math.Max(1, Math.Ceiling(Math.Abs(delta) * fraction / rate * 1e6 - .0001));
        bool finished = eventUs <= intervalUs;
        double position = finished ? (fraction == 1 ? active.Target : part.Offset + fraction * delta)
            : part.Offset + Math.CopySign(rate * intervalUs / 1e6, delta);
        return new(part, position, finished ? (long)eventUs : intervalUs, finished, finished && fraction < 1,
            World(carrier, part.Id), [.. Subtree(part.Id).Skip(1).Select(p => p.Id)], Math.CopySign(rate, delta));
    }

    internal void Commit(Stroke step) =>
        assembly.Design = Replace(step.Part with { Offset = step.Position });

    internal string? FinishActuator(Stroke? step, Pose carrier, IReadOnlyList<Obstacle> others, bool stationary)
    {
        if (!stationary && RequiresStop)
        {
            active = null;
            return "Операция прервана движением носителя.";
        }
        if (step is not { Finished: true }) return null;
        var command = active!;

        active = null;
        if (step.Blocked) return $"Движение части {command.PartId} остановлено препятствием.";
        // Recheck the actual release pose against current geometry.
        if (command.Action == MechanicalAction.Release)
            return Request(command, carrier, true, others) ?? $"Часть {command.PartId} отделена.";
        if (command.Action == MechanicalAction.Place)
            assembly.Design = Design.Move(command.PartId, null, null, World(carrier, command.PartId));
        return command.Action == MechanicalAction.Move
            ? $"Часть {command.PartId} достигла заданного положения."
            : $"Часть {command.PartId} на опоре.";
    }

    public MechanicalState Capture() => new(active, fallSpeed, aboveGround.Count == 0 ? null : new(aboveGround));

    public void Restore(MechanicalState state)
    {
        bool falling = Falling(state.Active);
        if (!double.IsFinite(state.FallSpeedMps) || state.FallSpeedMps < 0 || state.FallSpeedMps > FallLimitMps
            || (!falling && state.FallSpeedMps != 0))
            throw new InvalidDataException("Неверная скорость отделённой части.");
        if (state.Active is { } command)
        {
            var part = Design.Get(command.PartId);
            bool valid = falling
                ? part.Parent == null && part != Design.Root && command.Target < part.Local.Z
                : Actuator(command) is { Profile.Joint: { } joint } drive && Design.Installed(drive.Id)
                  && command.Target >= joint.Min && command.Target <= joint.Max
                  && (command.Action == MechanicalAction.Move ||
                      command.Action == MechanicalAction.Place && joint.Axis == JointAxis.Winch && command.Target > drive.Offset ||
                      command.Action == MechanicalAction.Release && joint.Axis == JointAxis.Slide &&
                      command.Target == joint.Max && command.Target > drive.Offset);
            if (!valid || !double.IsFinite(command.Target))
                throw new InvalidDataException("Неверное состояние механической операции.");
            if (!falling)
            {
                try { ValidateTravel(Actuator(command)!, command.Target); }
                catch (ArgumentException ex) { throw new InvalidDataException(ex.Message, ex); }
            }
        }
        aboveGround.Clear();
        foreach (var (id, speed) in state.AboveGround ?? [])
        {
            var part = Design.Get(id);
            if (part.Parent != null || part == Design.Root || state.Active?.PartId == id ||
                !double.IsFinite(speed) || speed < 0 || speed > FallLimitMps)
                throw new InvalidDataException("Неверное состояние груза над опорой.");
            aboveGround.Add(id, speed);
        }
        active = state.Active;
        fallSpeed = state.FallSpeedMps;
        TrackLooseSupports();
    }
}
