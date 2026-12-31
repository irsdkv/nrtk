using System.Text.Json.Serialization;

namespace Nrtk;

public sealed record Budget(string Side, long Limit);
public sealed partial record Scenario
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Budget? Budget { get; init; }
}

public sealed record PriceLine(string Item, string Detail, long Amount, string? Serial = null);
public sealed record PriceQuote(PriceLine[] Lines, long? Limit = null)
{
    public long Total => Lines.Sum(line => line.Amount);
    public long? Remaining => Limit - Total;
    public bool Affordable => Remaining is null or >= 0;
    public long Delta(PriceQuote before) => Total - before.Total;
}

public static class Prices
{
    // Game units only. One more tier per doubling of (1 + rating).
    // Even the largest finite edited rating fits in 1024 tiers.
    private static long Tier(double rating) => checked((long)Math.Ceiling(Math.Log2(1 + rating)));
    private static long Quality(double fraction) => checked((long)Math.Ceiling(4 * fraction));

    // Rate the physical provider even when it is loose, stowed, damaged or unpowered.
    // Supply is priced separately. Replacing a part does not replenish its charges.
    private static long Hardware(Build build, Part part)
    {
        var p = part.Profile;
        var r = p.Resistance;
        long price = 2 + Tier(r.Durability / 6) + Quality(r.Armor + r.ArmorFor(MaterialClass.Pulse)
            + r.ArmorFor(MaterialClass.Fragment) + r.OutageResistance);
        var power = p.Power ?? PowerProfile.Standard(p.Kind, build.Assembly);
        if (p.Kind == PartKind.Platform) price += 20 + 3 * Tier(build.Design.CapacityKg / 10);
        if (power.OutputWatts > 0)
            price += 5 + Tier(power.OutputWatts / 100d) + 2 * Tier(power.CapacityUj / 1e9) + Tier(power.JoulesPerMl / 50d);
        if (p.Joint is { } joint) price += 5 + Tier(joint.Rate) + Tier(joint.Max) + Tier(-joint.Min);
        if (p.Suppression is { } jammer)
            price += 8 + 2 * Tier(jammer.RadiusM / 25) + Quality(jammer.Strength)
                + (jammer.Link ? 2 : 0) + (jammer.Navigation ? 2 : 0) + (jammer.Scanner ? 2 : 0);
        if (p.Functions.Contains(FunctionKind.Drive))
        {
            price += 10 + 4 * Tier(build.Drive.SpeedMps);
            if (build.Flight is { } flight)
            {
                price += Tier(flight.CeilingM);
                if (flight.Hover != null) price += 12 + Tier(flight.Hover.Fast.Speed.Empty);
                if (flight.Wing != null) price += 12 + Tier(flight.Wing.Fast.Speed.Empty);
            }
        }
        if (p.Functions.Contains(FunctionKind.Controller))
            price += 8 + Tier(build.ComputeSlots) + Quality(build.Navigation.Resistance);
        if (p.Functions.Contains(FunctionKind.Radio) || build.RemoteNodes?.Parts.Contains(part.Id) == true)
            price += 6 + Tier(build.Radio.BytesPerSecond / 256d) + Quality(build.Signature.Resistance)
                + (build.Signature.RangeM is double range ? Math.Min(10, Tier(range / 250)) : 10);
        if (p.Functions.Contains(FunctionKind.Camera))
            foreach (var s in build.Sensors.Where(s => build.SensorPart(s) == part.Id))
                price += 8 + 2 * Tier((s.RangeM ?? build.Camera.RangeMeters) / 25) + Quality(s.Quality ?? build.Camera.Quality)
                    + Quality(s.Resistance) + (s.EffectiveProcessing == Processing.Default ? 0 : 2);
        if (p.Functions.Contains(FunctionKind.Payload))
        {
            price += 10;
            foreach (var option in build.PayloadOptions().Where(o => o.Part == part.Id))
            {
                var d = option.Effect.Delivery;
                price += Tier(1e6 / d.BusyUs) + Quality(d.HitChance) + Tier(d.ReachM);
            }
        }
        return price;
    }

    private static long Charge(EffectProfile effect)
    {
        var impact = effect.Impact;
        return 1 + Tier(effect.Load.Energy * impact.DamagePerEnergy / 5) + Tier(impact.OutageUs / 1e6)
            + Tier(impact.RadiusM) + Tier(impact.WorkReachM) + Tier((impact.Zone?.DurationUs ?? 0) / 1e6);
    }

    private static void AddFuel(List<PriceLine> lines, string item, PowerProfile power, decimal fuel)
    {
        if (fuel < 0 || fuel > power.FuelMl) throw new InvalidDataException($"Проверьте остаток топлива «{item}».");
        if (fuel > 0) lines.Add(new(item, $"Топливо · {fuel} мл", (long)decimal.Ceiling(fuel)));
    }

    public static PriceQuote Quote(Build build, Placement? placement = null)
    {
        string item = placement?.Vehicle ?? build.Id;
        List<PriceLine> lines = [];
        foreach (var part in build.Design.Parts)
        {
            lines.Add(new(item, part.Profile.Name, Hardware(build, part), Spare.OriginalSerial(item, part.Id)));
            if (part.Profile.Kind != PartKind.Generator) continue;
            var power = part.Profile.Power ?? PowerProfile.Standard(part.Profile.Kind, build.Assembly);
            decimal fuel = placement?.Conditions.FirstOrDefault(c => c?.Part == part.Id)?.FuelMl ?? power.FuelMl;
            AddFuel(lines, item, power, fuel);
        }

        // Apply the same per-device overrides and validation as the running machine.
        Equipment? initial = null;
        if (placement != null && (placement.Charges != null || placement.PayloadCharges.Length > 0))
        {
            initial = new(build, new(item, build.Design));
            initial.Initialize(initial.Capture(), placement);
        }
        foreach (var option in initial?.Options ?? build.PayloadOptions())
        {
            int count = initial?.Stock(option) ?? option.Charges;
            long each = Charge(option.Effect);
            lines.Add(new(item, $"{option.Effect.Load.Name} · {count} × {each}", checked(count * each)));
        }
        return new([.. lines]);
    }

    public static PriceQuote Quote(Scenario scenario, Catalog catalog, string side)
    {
        List<PriceLine> lines = [];
        foreach (var v in scenario.Vehicles.Where(v => scenario.SideOf(v.Vehicle) == side))
        {
            var build = catalog.Builds.FirstOrDefault(b => b.Id == v.BuildId && b.Version == v.Version)
                ?? throw new InvalidDataException($"Не найдена версия сборки для «{v.Vehicle}».");
            lines.AddRange(Quote(build, v).Lines);
        }

        // An equipment stock row refers to a vehicle already in the roster.
        // Orders and deliveries move these same lots. Never bill them a second time.
        foreach (var item in scenario.Stock)
        {
            if (item.Kind is StockKind.Person or StockKind.Equipment ||
                !scenario.Boards.Any(b => b.Address == item.Warehouse && b.Side == side)) continue;
            if (item.Spare is { } spare)
            {
                var source = catalog.Source(spare.Model)
                    ?? throw new InvalidDataException($"Не найдена модель запасной части «{item.Id}».");
                lines.Add(new(item.Id, source.Part.Profile.Name, Hardware(source.Build, source.Part), spare.Serial));
                if (source.Part.Profile.Kind == PartKind.Generator)
                {
                    var power = source.Part.Profile.Power ?? PowerProfile.Standard(PartKind.Generator, source.Build.Assembly);
                    AddFuel(lines, item.Id, power, spare.EnergyUj / (power.JoulesPerMl * 1_000_000m));
                }
                continue;
            }
            long each = item.Kind switch
            {
                StockKind.Fuel => 1, StockKind.Light => 3, StockKind.Consumable => 5,
                _ => throw new InvalidDataException($"Проверьте вид и состав запаса «{item.Id}».")
            };
            lines.Add(new(item.Id, $"{StockItem.Label(item.Kind)} · {item.Quantity} {item.Unit} × {each}",
                checked(item.Quantity * each)));
        }
        return new([.. lines], scenario.Budget?.Side == side ? scenario.Budget.Limit : null);
    }

    internal static void ValidateBudget(Scenario scenario, Catalog catalog)
    {
        if (scenario.Budget is not { } budget) return;
        if (budget.Limit <= 0 || !scenario.Goals.Any(g => g.Side == budget.Side))
            throw new InvalidDataException("Выберите сторону и задайте положительный бюджет.");
        var quote = Quote(scenario, catalog, budget.Side);
        if (quote.Remaining is < 0)
            throw new InvalidDataException($"«{TeamNames.Name(budget.Side)}» · стоимость {quote.Total}, бюджет {budget.Limit}. Не хватает {-quote.Remaining} ед.");
    }
}
