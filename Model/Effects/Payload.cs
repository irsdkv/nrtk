namespace Nrtk;

public sealed record PartHealth(double Durability, long OutageUntilUs);
public sealed record PayloadState(Dictionary<string, PartHealth> Parts, Dictionary<string, long> Cooldowns)
{
    public bool CarrierSpent { get; init; }
    [System.Text.Json.Serialization.JsonIgnore]
    public long BusyUntilUs => Cooldowns.Values.DefaultIfEmpty().Max();
}

public sealed class Payload(EffectProfile singleEffect, AssemblyDesign design)
{
    private readonly Dictionary<string, PartHealth> parts = design.Parts.ToDictionary(
        part => part.Id, part => new PartHealth(part.Profile.Resistance.Durability, 0));

    public static void Validate(Build build)
    {
        if (build.Payloads.Length > 0 || build.Design.Owner(FunctionKind.Payload) == null)
            build.Effect.Validate();
        foreach (var part in build.Design.Parts)
            part.Profile.Resistance.Validate();
    }

    internal Action<string, Command?>? PartDestroyed { get; set; }
    internal Action? RootDestroyed { get; set; }
    private readonly Dictionary<string, long> cooldowns = design.Providers(FunctionKind.Payload)
        .ToDictionary(p => p.Id, p => 0L);
    public double Durability => cooldowns.Keys.Select(id => parts[id].Durability).DefaultIfEmpty().Max();
    public long BusyUntilUs => cooldowns.Values.DefaultIfEmpty().Max();
    public long BusyUntil(string part) => cooldowns[part];
    public long NextUs => parts.Values.Where(p => p.OutageUntilUs > 0)
        .Select(p => p.OutageUntilUs).DefaultIfEmpty(long.MaxValue).Min();

    public bool Operational(string id) => parts[id] is { Durability: > 0, OutageUntilUs: 0 };
    internal bool Destroyed(string id) => parts[id].Durability <= 0;
    internal PartHealth Health(string id) => parts[id];

    internal bool CarrierSpent { get; private set; }

    internal string SpendCarrier(long nowUs)
    {
        CarrierSpent = true;
        return Apply(design.Root, parts[design.Root.Id].Durability, 0, nowUs);
    }

    public PayloadState Capture() => new(new(parts), new(cooldowns)) { CarrierSpent = CarrierSpent };

    public void Restore(PayloadState state, long nowUs)
    {
        if (state.Cooldowns == null || state.Cooldowns.Count != cooldowns.Count ||
            state.Cooldowns.Any(c => !cooldowns.ContainsKey(c.Key) || c.Value < 0) ||
            state.Parts.Count != parts.Count)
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
        if (state.CarrierSpent && !Destroyed(design.Root.Id))
            throw new InvalidDataException("Израсходованный носитель не может быть исправен.");
        CarrierSpent = state.CarrierSpent;
        foreach (var pair in state.Cooldowns) cooldowns[pair.Key] = pair.Value;
    }

    // The controller has checked the command's identity, rights, destination and lifetime.
    public ActionResult TryApply(Command command, long nowUs, Point origin, Terrain terrain,
        Equipment equipment, out PendingEffect? pending, FieldEffects? fields = null, double? originZ = null)
    {
        pending = null;
        var option = equipment.SelectPayload(command.Part, command.Load);
        if (option == null && equipment.Options.Length == 0 && cooldowns.Count == 1 &&
            command.Part == null && command.Load == null)
            option = new(cooldowns.Keys.Single(), singleEffect, equipment.Profile.Charges);
        if (option == null)
            return new(command.Id, false, "Укажите устройство и нагрузку", nowUs, command.Part, command.Load);
        var profile = equipment.ExplicitLoads ? option.Effect : singleEffect;
        command = command with { Part = option.Part, Load = profile.Load.Name };
        ActionResult Result(bool accepted, string reason) =>
            new(command.Id, accepted, reason, nowUs, command.Part, command.Load);
        if (!terrain.Contains(command.Target) || command.TargetZ is double z && !double.IsFinite(z))
            return Result(false, "Точка вне карты");
        if (nowUs < BusyUntil(option.Part))
            return Result(false, "Нагрузка занята");

        if (profile.Impact.Zone != null && fields == null)
            return Result(false, "Нет среды для временного эффекта");
        FieldSite? site = null;
        if (profile.Impact.WorkReachM > 0)
        {
            site = fields?.WorkSite(command, origin, originZ ?? terrain.HeightAt(origin) + 1, profile.Impact.WorkReachM);
            if (site == null)
                return Result(false, "Нет доступного участка для обработки");
        }

        long dueUs = checked(nowUs + profile.Delivery.DelayUs);
        long busyUntilUs = checked(nowUs + profile.Delivery.BusyUs);
        if (profile.Delivery.Mode != DeliveryMode.Timed)
        {
            if (profile.Delivery.Mode == DeliveryMode.SingleUse &&
                !profile.Delivery.InReach(command, origin, originZ ?? terrain.HeightAt(origin) + 1, terrain))
                return Result(false, "Точка вне досягаемости одноразового носителя");
            if (!equipment.Available(FunctionKind.Payload, option.Part, option))
                return Result(false, "Нагрузка недоступна или исчерпаны запасы");
            cooldowns[option.Part] = busyUntilUs;
            pending = new(command, origin, dueUs, profile, originZ);
            return Result(true, profile.Delivery.Mode == DeliveryMode.Drop
                ? "Начата подготовка сброса" : "Начата подготовка одноразового носителя");
        }
        if (!equipment.TryFire(option))
            return Result(false, "Нагрузка недоступна или исчерпаны запасы");

        cooldowns[option.Part] = busyUntilUs;
        if (site != null)
        {
            fields!.Work.Add(new(site.Id, command.Vehicle, command.Id, dueUs, option.Part, option.Effect.Load.Name));
            return Result(true, $"Обработка начата, осталось материалов {equipment.Stock(option)}");
        }
        pending = new PendingEffect(command, origin, dueUs, profile, originZ);
        return Result(true, $"Нагрузка применена, осталось зарядов {equipment.Stock(option)}");
    }

    internal string Receive(Part part, double damage, long outageUs, long nowUs,
        MaterialClass material = MaterialClass.Standard, Command? source = null)
    {
        var resistance = part.Profile.Resistance;
        long duration = (long)decimal.Ceiling(outageUs * (1 - (decimal)resistance.OutageResistance));
        return Apply(part, damage * (1 - resistance.ArmorFor(material)), duration, nowUs, source);
    }

    public string ReceiveContact(Part part, double damage, Command? source = null) => Apply(part, damage, 0, 0, source);

    private string Apply(Part part, double damage, long duration, long nowUs, Command? source = null)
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
            PartDestroyed?.Invoke(part.Id, source);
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
