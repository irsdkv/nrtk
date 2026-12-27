namespace Nrtk;

public sealed record PartHealth(double Durability, long OutageUntilUs);
public sealed record PayloadState(long BusyUntilUs, Dictionary<string, PartHealth> Parts);

public sealed class Payload(EffectProfile profile, AssemblyDesign design)
{
    private readonly Dictionary<string, PartHealth> parts = design.Parts.ToDictionary(
        part => part.Id, part => new PartHealth(part.Profile.Resistance.Durability, 0));

    public static void Validate(Build build)
    {
        build.Effect.Validate();
        foreach (var part in build.Design.Parts)
            part.Profile.Resistance.Validate();
    }

    internal Action? RootDestroyed { get; set; }
    public double Durability => design.Owner(FunctionKind.Payload) is { } owner ? parts[owner.Id].Durability : 0;
    public long BusyUntilUs { get; private set; }
    public long NextUs => parts.Values.Where(p => p.OutageUntilUs > 0)
        .Select(p => p.OutageUntilUs).DefaultIfEmpty(long.MaxValue).Min();

    public bool Operational(string id) => parts[id] is { Durability: > 0, OutageUntilUs: 0 };
    internal bool Destroyed(string id) => parts[id].Durability <= 0;

    public PayloadState Capture() => new(BusyUntilUs, new(parts));

    public void Restore(PayloadState state, long nowUs)
    {
        if (state.BusyUntilUs < 0 || state.Parts.Count != parts.Count)
            throw new InvalidDataException("Неверное состояние нагрузки или состав сборки.");
        foreach (var part in design.Parts)
        {
            if (!state.Parts.TryGetValue(part.Id, out var health) || health == null ||
                !double.IsFinite(health.Durability) || health.Durability < 0 ||
                health.Durability > part.Profile.Resistance.Durability ||
                health.OutageUntilUs != 0 && (health.OutageUntilUs <= nowUs || health.Durability == 0))
                throw new InvalidDataException($"Неверное состояние узла «{part.Id}».");
            parts[part.Id] = health;
        }
        BusyUntilUs = state.BusyUntilUs;
    }

    // The controller has checked the command's identity, rights, destination and lifetime.
    public ActionResult TryApply(Command command, long nowUs, Point origin, Terrain terrain,
        Equipment equipment, out PendingEffect? pending, FieldEffects? fields = null, double? originZ = null)
    {
        pending = null;
        if (!terrain.Contains(command.Target) || command.TargetZ is double z && !double.IsFinite(z))
            return new(command.Id, false, "Точка вне карты", nowUs);
        if (nowUs < BusyUntilUs)
            return new(command.Id, false, "Нагрузка занята", nowUs);

        if (profile.Impact.Zone != null && fields == null)
            return new(command.Id, false, "Нет среды для временного эффекта", nowUs);
        FieldSite? site = null;
        if (profile.Impact.WorkReachM > 0)
        {
            site = fields?.WorkSite(command, origin, originZ ?? terrain.HeightAt(origin) + 1, profile.Impact.WorkReachM);
            if (site == null)
                return new(command.Id, false, "Нет доступного участка для обработки", nowUs);
        }

        long dueUs = checked(nowUs + profile.Delivery.DelayUs);
        long busyUntilUs = checked(nowUs + profile.Delivery.BusyUs);
        if (!equipment.TryFire())
            return new(command.Id, false, "Нагрузка недоступна или исчерпаны запасы", nowUs);

        BusyUntilUs = busyUntilUs;
        if (site != null)
        {
            fields!.Work.Add(new(site.Id, command.Vehicle, command.Id, dueUs));
            return new(command.Id, true, $"Обработка начата, осталось материалов {equipment.Charges}", nowUs);
        }
        pending = new PendingEffect(command, origin, dueUs, profile, originZ);
        return new(command.Id, true, $"Нагрузка применена, осталось зарядов {equipment.Charges}", nowUs);
    }

    internal string Receive(Part part, double damage, long outageUs, long nowUs)
    {
        var resistance = part.Profile.Resistance;
        long duration = (long)decimal.Ceiling(outageUs * (1 - (decimal)resistance.OutageResistance));
        return Apply(part, damage * (1 - resistance.Armor), duration, nowUs);
    }

    public string ReceiveContact(Part part, double damage) => Apply(part, damage, 0, 0);

    private string Apply(Part part, double damage, long duration, long nowUs)
    {
        var before = parts[part.Id];
        double durability = Math.Max(0, before.Durability - damage);
        long until = durability == 0 ? 0 : before.OutageUntilUs;
        if (durability > 0 && duration > 0)
            until = Math.Max(until, checked(nowUs + duration));
        parts[part.Id] = new(durability, until);

        string detail = FormattableString.Invariant($"{part.Id} · прочность {before.Durability:0.##} → {durability:0.##}");
        if (before.Durability > 0 && durability == 0)
        {
            detail += " · узел выведен из строя";
            if (part.Id == design.Root.Id) RootDestroyed?.Invoke();
        }
        else if (until > nowUs)
            detail += FormattableString.Invariant($" · отказ до {until / 1e6:0.######} с");
        return detail;
    }

    public void Recover(long nowUs, string vehicle, Journal journal)
    {
        foreach (var (id, health) in parts)
        {
            if (health.OutageUntilUs == 0 || health.OutageUntilUs > nowUs) continue;
            parts[id] = health with { OutageUntilUs = 0 };
            journal.Add(nowUs, "effect.recovered", vehicle, $"Временный отказ узла «{id}» завершён");
        }
    }
}
