namespace Nrtk;

public sealed record ImpactTarget(string Id, AssemblyDesign Design, Func<string, Transform3> World, Payload Payload)
{
    internal IEnumerable<Part> Parts { get; init; } = Design.Parts;
}

public sealed partial class Episode
{
    private IEnumerable<ImpactTarget> ImpactTargets() =>
        FieldOwners.Select(u => new ImpactTarget(u.Vehicle, u.Design, u.World, u.Payload)
            { Parts = u.Present ? u.Design.Parts : u.Mechanics.LooseParts });
}

public sealed record PendingEffect(Command Command, Point Origin, long DueUs, EffectProfile Profile,
    double? OriginZ = null)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? DropPart { get; init; }

    internal (string Vehicle, string Part)? Surface { get; init; }

    public void Resolve(IEnumerable<ImpactTarget> targets, Terrain terrain, Random random, Journal journal,
        FieldEffects? fields = null, Action<Transform3, string, string>? onImpact = null,
        Action<EffectPresentation>? present = null)
    {
        Point point = Command.Target;
        double startZ = OriginZ ?? terrain.HeightAt(Origin) + 1;
        double endZ = Command.TargetZ ?? terrain.HeightAt(point) + 1;
        bool hit = random.NextDouble() < Profile.Delivery.HitChance;
        bool blocked = DropPart == null && !terrain.ClearRay(Origin, startZ, point, endZ, fields?.Obstacles);
        if (blocked || !hit)
        {
            Miss(blocked ? "Помешало препятствие" : "Промах", blocked ? EffectMiss.Obstructed : EffectMiss.Spread);
            return;
        }

        if (Profile.Impact.Zone is { } zone)
        {
            long untilUs = checked(DueUs + zone.DurationUs);
            fields!.AddZone(new(point, endZ, Profile.Impact.RadiusM, untilUs, zone, Command.Vehicle, Command.Id));
            journal.Add(DueUs, "zone.start", Command.Vehicle,
                FormattableString.Invariant($"{Profile.Load.Name} · до {untilUs / 1e6:0.######} с"), Command.Id);
            present?.Invoke(new(BattleActionKind.Area, new(point.X, point.Y, endZ)));
            return;
        }

        double distance = double.Hypot(Origin.DistanceTo(point), endZ - startZ);
        double energy = Profile.Load.Energy * Math.Pow(Profile.Load.TransmissionPerM, distance);
        bool affected = false;
        foreach (var (target, part) in Recipients(targets, endZ))
        {
            bool platform = part.Profile.Kind == PartKind.Platform;
            bool drive = part.Profile.Functions.Contains(FunctionKind.Drive);
            bool module = part.Profile.Functions.Contains(FunctionKind.Payload);
            bool survivedBeforeHit = (platform || drive || module) && !target.Payload.Destroyed(part.Id);
            var before = target.Payload.Health(part.Id);
            string detail = target.Payload.Receive(part,
                energy * Profile.Impact.DamagePerEnergy, Profile.Impact.OutageUs, DueUs, Profile.Impact.Material, Command);
            if (platform)
                detail = part.Profile.Name == part.Id ? $"Основа · {detail}" : $"Основа «{part.Profile.Name}» · {detail}";
            else if (part.Profile.Name != part.Id) detail = $"{part.Profile.Name} · {detail}";
            journal.Add(DueUs, "effect.hit", Command.Vehicle,
                $"{Profile.Delivery.Method} · {Profile.Load.Name} · {target.Id} · {detail}", Command.Id);
            if (survivedBeforeHit && target.Payload.Destroyed(part.Id))
            {
                var entry = journal.Entries[^1];
                if (platform) journal.Index.RecordPlatformLoss(entry, target.Id);
                if (drive) journal.Index.RecordDriveLoss(entry, target.Id);
                if (module && !platform && !drive) journal.Index.RecordPayloadLoss(entry, target.Id, part.Id);
            }
            if (!affected && energy * Profile.Impact.DamagePerEnergy > 0)
                onImpact?.Invoke(new(point.X, point.Y, endZ), target.Id, part.Id);
            present?.Invoke(new(BattleActionKind.Impact, new(point.X, point.Y, endZ), target.Id, part.Id,
                target.World(part.Id), before, target.Payload.Health(part.Id)));
            affected = true;
        }
        if (!affected) Miss("Точка пуста", EffectMiss.Empty, new(point.X, point.Y, endZ));

        void Miss(string reason, EffectMiss cause, Transform3? at = null)
        {
            journal.Add(DueUs, "effect.miss", Command.Vehicle, reason, Command.Id);
            present?.Invoke(new(BattleActionKind.Miss, at, Miss: cause));
        }
    }

    // The aim is fixed. Query each current oriented box at delivery, including loose parts.
    // A point selects the highest covering surface, a sphere affects every intersected part once.
    private IEnumerable<(ImpactTarget, Part)> Recipients(IEnumerable<ImpactTarget> targets, double z)
    {
        (ImpactTarget, Part)? highest = null;
        double top = double.NegativeInfinity;
        double radius = Profile.Impact.RadiusM;
        // A physical point load touches the receiver reported by the motion solver,
        // never its own detached body or an unrelated overlapping box.
        if (DropPart != null && radius == 0)
        {
            if (Surface is { } surface)
            {
                var receiver = targets.Single(t => t.Id == surface.Vehicle);
                yield return (receiver, receiver.Design.Get(surface.Part));
            }
            yield break;
        }
        foreach (var target in targets)
        foreach (var part in target.Parts)
        {
            var pose = target.World(part.Id);
            var size = part.Profile;
            var (sin, cos) = Math.SinCos(pose.Yaw);
            double dx = Command.Target.X - pose.X, dy = Command.Target.Y - pose.Y;
            double x = Math.Max(0, Math.Abs(dx * cos + dy * sin) - size.LengthM / 2);
            double y = Math.Max(0, Math.Abs(dy * cos - dx * sin) - size.WidthM / 2);
            double dz = Math.Max(0, Math.Abs(z - pose.Z) - size.HeightM / 2);
            if (radius > 0)
            {
                if (double.Hypot(double.Hypot(x, y), dz) <= radius) yield return (target, part);
            }
            else
            {
                // A ground estimate covers the first metre above terrain.
                // It cannot follow an aircraft climbing out of that layer.
                bool covered = Command.TargetZ == null
                    ? pose.Z - size.HeightM / 2 <= z && pose.Z + size.HeightM / 2 >= z - 1
                    : dz == 0;
                if (!covered || x != 0 || y != 0 || pose.Z + size.HeightM / 2 <= top) continue;
                top = pose.Z + size.HeightM / 2;
                highest = (target, part);
            }
        }
        if (highest.HasValue) yield return highest.Value;
    }
}
