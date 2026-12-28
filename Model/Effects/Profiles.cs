using System.Text.Json.Serialization;

namespace Nrtk;

public enum DeliveryMode { Timed, SingleUse, Drop }

public sealed record DeliveryProfile(string Method, long DelayUs, long BusyUs, double HitChance,
    DeliveryMode Mode = DeliveryMode.Timed, double ReachM = 0, string? ReleaseMount = null)
{
    internal bool InReach(Command command, Point origin, double z, Terrain terrain) =>
        double.Hypot(origin.DistanceTo(command.Target), z - (command.TargetZ ?? terrain.HeightAt(command.Target) + 1))
            <= ReachM;
}

public sealed record LoadProfile(string Name, double Energy, double TransmissionPerM);
public enum MaterialClass { Standard, Pulse, Fragment }

public sealed record ImpactProfile(double DamagePerEnergy, long OutageUs, double RadiusM = 0,
    VisibilityZone? Zone = null, double WorkReachM = 0, MaterialClass Material = MaterialClass.Standard)
{
    internal void Validate()
    {
        if (!Enum.IsDefined(Material))
            throw new ArgumentException("Укажите класс материального воздействия.");
        if (RadiusM < 0 || !double.IsFinite(RadiusM) || WorkReachM < 0 || !double.IsFinite(WorkReachM)
            || DamagePerEnergy < 0 || !double.IsFinite(DamagePerEnergy) || OutageUs < 0)
            throw new ArgumentException("Проверьте радиус действия, досягаемость, урон и срок отказа.");
        bool damage = DamagePerEnergy > 0 || OutageUs > 0;
        if (Zone != null ? damage || RadiusM == 0 || WorkReachM > 0 :
            WorkReachM > 0 ? damage || RadiusM > 0 : !damage)
            throw new ArgumentException("Выберите воздействие на узел, временную зону или инженерные работы.");
        Zone?.Validate();
    }
}

public sealed partial record Command
{
    public double? TargetZ { get; init; }
}

public sealed partial record Request
{
    public double? TargetZ { get; init; }
}

public sealed record EffectProfile(DeliveryProfile Delivery, LoadProfile Load, ImpactProfile Impact)
{
    public void Validate()
    {
        if (string.IsNullOrWhiteSpace(Delivery.Method) || string.IsNullOrWhiteSpace(Load.Name))
            throw new ArgumentException("Укажите способ доставки и название нагрузки.");
        if (Delivery.DelayUs <= 0 || Delivery.BusyUs <= 0)
            throw new ArgumentException("Задержка и время занятости нагрузки должны быть положительными.");
        if (Delivery.HitChance is not (>= 0 and <= 1) || Load.TransmissionPerM is not (>= 0 and <= 1))
            throw new ArgumentException("Вероятность и пропускание должны быть от 0 до 1.");
        if (!Enum.IsDefined(Delivery.Mode) || !double.IsFinite(Delivery.ReachM) ||
            (Delivery.Mode == DeliveryMode.SingleUse ? Delivery.ReachM <= 0 : Delivery.ReachM != 0))
            throw new ArgumentException("Укажите способ доставки. Дальность нужна только одноразовому носителю.");
        if (Delivery.Mode == DeliveryMode.Drop ? string.IsNullOrWhiteSpace(Delivery.ReleaseMount) : Delivery.ReleaseMount != null)
            throw new ArgumentException("Для сброса укажите крепление переносимых предметов на устройстве.");
        if (Delivery.Mode != DeliveryMode.Timed && (Delivery.BusyUs < Delivery.DelayUs || Impact.WorkReachM > 0))
            throw new ArgumentException("Сбросу и одноразовому носителю нужна занятость на весь срок подготовки. Инженерные работы несовместимы с ними.");
        Impact.Validate();
        if (Load.Energy <= 0 || !double.IsFinite(Load.Energy * Impact.DamagePerEnergy))
            throw new ArgumentException("Укажите положительную энергию и конечный урон.");
        if (Impact.WorkReachM > 0 && (Delivery.HitChance != 1 || Delivery.BusyUs < Delivery.DelayUs))
            throw new ArgumentException("Для работ нужна вероятность 1 и занятость на весь срок обработки.");
    }
}

public sealed record ContactProfile(double DamagePerSeverity, double Tolerance)
{
    public double Damage(double severity) => DamagePerSeverity * Math.Max(0, severity - Tolerance);
}

public sealed record ResistanceProfile(double Durability, double Armor, double OutageResistance)
{
    public double? PulseArmor { get; init; }
    public double? FragmentArmor { get; init; }

    public double ArmorFor(MaterialClass material) => material switch
    {
        MaterialClass.Standard => Armor,
        MaterialClass.Pulse => PulseArmor ?? Armor,
        MaterialClass.Fragment => FragmentArmor ?? Armor,
        _ => throw new ArgumentOutOfRangeException(nameof(material))
    };

    // Shared fictional contact profile for existing assemblies. Neither kinetic
    // armor nor protection against temporary outages reduces a collision.
    public ContactProfile Contact { get; init; } = new(0.02, 5);

    public void Validate()
    {
        if (Contact.DamagePerSeverity < 0 || !double.IsFinite(Contact.DamagePerSeverity) ||
            Contact.Tolerance < 0 || !double.IsFinite(Contact.Tolerance))
            throw new ArgumentException("Проверьте коэффициент и порог контактного урона.");
        if (Durability <= 0 || !double.IsFinite(Durability) || Armor is not (>= 0 and <= 1)
            || PulseArmor is not (null or >= 0 and <= 1) || FragmentArmor is not (null or >= 0 and <= 1)
            || OutageResistance is not (>= 0 and <= 1))
            throw new ArgumentException("Прочность должна быть положительной, защита от урона и отказа — от 0 до 1.");
    }
}

public sealed partial record PartProfile
{
    [JsonRequired]
    public ResistanceProfile Resistance { get; init; } = Kind == PartKind.Platform
        ? new(24, 0.25, 0.5) : new(12, 0.1, 0);
}
