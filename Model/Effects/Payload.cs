namespace Nrtk;

public sealed record EffectProfile(long DelayUs, long BusyUs, double HitChance, double Energy,
    double TransmissionPerM, double DamagePerEnergy, double Durability, double Armor)
{
    public void Validate()
    {
        if (DelayUs <= 0 || BusyUs <= 0)
            throw new ArgumentException("Задержка и время занятости нагрузки должны быть положительными.");
        if (HitChance is not (>= 0 and <= 1) || TransmissionPerM is not (>= 0 and <= 1)
            || Armor is not (>= 0 and <= 1))
            throw new ArgumentException("Вероятность, пропускание и защита должны быть от 0 до 1.");
        if (Energy <= 0 || DamagePerEnergy <= 0 || !double.IsFinite(Energy * DamagePerEnergy)
            || Durability <= 0 || !double.IsFinite(Durability))
            throw new ArgumentException("Энергия, коэффициент урона и прочность должны быть положительными и конечными.");
    }
}

public sealed class Payload(EffectProfile profile)
{
    public double Durability { get; private set; } = profile.Durability;
    public long BusyUntilUs { get; private set; }

    // The controller has checked the command's identity, rights, destination and lifetime.
    public ActionResult TryApply(Command command, long nowUs, Point origin, Terrain terrain,
        Equipment equipment, out PendingEffect? pending)
    {
        pending = null;
        if (!terrain.Contains(command.Target))
            return new(command.Id, false, "Точка вне карты", nowUs);
        if (nowUs < BusyUntilUs)
            return new(command.Id, false, "Нагрузка занята", nowUs);

        long dueUs = checked(nowUs + profile.DelayUs);
        long busyUntilUs = checked(nowUs + profile.BusyUs);
        if (!equipment.TryFire())
            return new(command.Id, false, "Нагрузка недоступна или исчерпаны запасы", nowUs);

        BusyUntilUs = busyUntilUs;
        pending = new PendingEffect(command, origin, dueUs, profile);
        return new(command.Id, true, $"Нагрузка применена, осталось зарядов {equipment.Charges}", nowUs);
    }

    internal void Receive(double damage, Equipment equipment)
    {
        Durability = Math.Max(0, Durability - damage * (1 - profile.Armor));
        if (Durability == 0)
            equipment.Disable(FunctionKind.Payload);
    }
}

public sealed record ImpactTarget(string Id, Point Position, double RadiusM, Payload Payload, Equipment Equipment);

public sealed class PendingEffect(Command command, Point origin, long dueUs, EffectProfile profile)
{
    public long DueUs { get; } = dueUs;

    public void Resolve(IEnumerable<ImpactTarget> targets, Terrain terrain, Random random, Journal journal)
    {
        Point point = command.Target;
        double energy = profile.Energy * Math.Pow(profile.TransmissionPerM, origin.DistanceTo(point));
        bool hit = random.NextDouble() < profile.HitChance;
        var target = targets.FirstOrDefault(t => t.Position.DistanceTo(point) <= t.RadiusM);
        bool blocked = !terrain.HasLineOfSight(origin, point);
        if (target is null || blocked || !hit)
        {
            string reason = blocked ? "Помешало препятствие" : target is null ? "Точка пуста" : "Промах";
            journal.Add(DueUs, "effect.miss", command.Vehicle, reason, command.Id);
            return;
        }

        double before = target.Payload.Durability;
        target.Payload.Receive(energy * profile.DamagePerEnergy, target.Equipment);
        double after = target.Payload.Durability;
        string detail = FormattableString.Invariant($"{target.Id} · прочность нагрузки {before:0.##} → {after:0.##}");
        if (before > 0 && after == 0)
            detail += " · нагрузка выведена из строя";
        journal.Add(DueUs, "effect.hit", command.Vehicle, detail, command.Id);
    }
}
