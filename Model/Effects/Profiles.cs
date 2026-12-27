using System.Text.Json.Serialization;

namespace Nrtk;

public sealed record DeliveryProfile(string Method, long DelayUs, long BusyUs, double HitChance);
public sealed record LoadProfile(string Name, double Energy, double TransmissionPerM);
public sealed record ImpactProfile(double DamagePerEnergy, long OutageUs);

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
        if (Load.Energy <= 0 || Impact.DamagePerEnergy < 0 || !double.IsFinite(Load.Energy * Impact.DamagePerEnergy)
            || Impact.OutageUs < 0 || Impact.DamagePerEnergy == 0 && Impact.OutageUs == 0)
            throw new ArgumentException("Нужны положительная энергия и хотя бы один эффект. Урон и время отказа не могут быть отрицательными.");
    }
}

public sealed record ResistanceProfile(double Durability, double Armor, double OutageResistance)
{
    public void Validate()
    {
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
