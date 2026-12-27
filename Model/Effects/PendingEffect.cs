namespace Nrtk;

public sealed record ImpactTarget(string Id, AssemblyDesign Design, Func<string, Transform3> World, Payload Payload);

public sealed record PendingEffect(Command Command, Point Origin, long DueUs, EffectProfile Profile)
{
    public void Resolve(IEnumerable<ImpactTarget> targets, Terrain terrain, Random random, Journal journal)
    {
        Point point = Command.Target;
        double energy = Profile.Load.Energy * Math.Pow(Profile.Load.TransmissionPerM, Origin.DistanceTo(point));
        bool hit = random.NextDouble() < Profile.Delivery.HitChance;
        bool blocked = !terrain.HasLineOfSight(Origin, point);
        var recipient = Recipient(targets, point);
        if (recipient is not { } contact || blocked || !hit)
        {
            string reason = blocked ? "Помешало препятствие" : recipient is null ? "Точка пуста" : "Промах";
            journal.Add(DueUs, "effect.miss", Command.Vehicle, reason, Command.Id);
            return;
        }

        string detail = contact.Target.Payload.Receive(contact.Part,
            energy * Profile.Impact.DamagePerEnergy, Profile.Impact.OutageUs, DueUs);
        journal.Add(DueUs, "effect.hit", Command.Vehicle,
            $"{Profile.Delivery.Method} · {Profile.Load.Name} · {contact.Target.Id} · {detail}", Command.Id);
    }

    // The point profile hits the uppermost surface covering the estimate at impact time.
    private static (ImpactTarget Target, Part Part)? Recipient(IEnumerable<ImpactTarget> targets, Point point)
    {
        (ImpactTarget, Part)? recipient = null;
        double highest = double.NegativeInfinity;
        foreach (var target in targets)
        foreach (var part in target.Design.Parts)
        {
            var pose = target.World(part.Id);
            double top = pose.Z + part.Profile.HeightM / 2;
            if (top <= highest) continue;
            var (sin, cos) = Math.SinCos(pose.Yaw);
            double dx = point.X - pose.X, dy = point.Y - pose.Y;
            if (Math.Abs(dx * cos + dy * sin) > part.Profile.LengthM / 2 ||
                Math.Abs(dy * cos - dx * sin) > part.Profile.WidthM / 2) continue;
            highest = top;
            recipient = (target, part);
        }
        return recipient;
    }
}
