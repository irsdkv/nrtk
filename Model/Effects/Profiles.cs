using System.Text.Json.Serialization;

namespace Nrtk;

public sealed record DeliveryProfile(string Method, long DelayUs, long BusyUs, double HitChance);
public sealed record LoadProfile(string Name, double Energy, double TransmissionPerM);
public sealed record ImpactProfile(double DamagePerEnergy, long OutageUs, double RadiusM = 0);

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
        if (!double.IsFinite(Impact.RadiusM) || Impact.RadiusM < 0)
            throw new ArgumentException("Радиус действия должен быть неотрицательным.");
        if (Load.Energy <= 0 || Impact.DamagePerEnergy < 0 || !double.IsFinite(Load.Energy * Impact.DamagePerEnergy)
            || Impact.OutageUs < 0 || Impact.DamagePerEnergy == 0 && Impact.OutageUs == 0)
            throw new ArgumentException("Нужны положительная энергия и хотя бы один эффект. Урон и время отказа не могут быть отрицательными.");
    }
}

public sealed record ContactProfile(double DamagePerSeverity, double Tolerance)
{
    public double Damage(double severity) => DamagePerSeverity * Math.Max(0, severity - Tolerance);
}

public sealed record ResistanceProfile(double Durability, double Armor, double OutageResistance)
{
    // Shared fictional contact profile for existing assemblies. Neither kinetic
    // armor nor protection against temporary outages reduces a collision.
    public ContactProfile Contact { get; init; } = new(0.02, 5);

    public void Validate()
    {
        if (Contact.DamagePerSeverity < 0 || !double.IsFinite(Contact.DamagePerSeverity) ||
            Contact.Tolerance < 0 || !double.IsFinite(Contact.Tolerance))
            throw new ArgumentException("Проверьте коэффициент и порог контактного урона.");
        if (Durability <= 0 || !double.IsFinite(Durability) || Armor is not (>= 0 and <= 1)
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
