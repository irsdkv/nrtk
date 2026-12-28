using System.Text.Json.Serialization;

namespace Nrtk;

public enum WorkKind { Install, Inspect, Charge, Repair, Replace }
public enum WorkStage { Waiting, Working, Completed, Cancelled }

public sealed record WorkSite(string Id, string Side, int Slots, string? Vehicle = null, long HandoverUs = 0);
public sealed record WorkOrder(string Id, string Site, string Vehicle, string Part, WorkKind Kind,
    long DurationUs, string? Item = null)
{
    // Replacing like for like preserves the assembly's mass, profile and interfaces.
    public static string Model(Build build, string part) => $"{build.Id.Length}:{build.Id}:{build.Version}:{part}";

    public static bool MountAllows(Build build, Part part, WorkKind kind)
    {
        // The kit controller deploys its spares. They never become installed parts.
        if (!build.Design.OnBoard(part.Id) || build.RemoteNodes?.Parts.Contains(part.Id) == true ||
            build.IsDropPart(part.Id)) return false;
        return kind switch
        {
            WorkKind.Install => part.Cargo && build.Design.Installed(part.Parent!),
            WorkKind.Replace => part.Parent != null && !build.Design.Included.Contains(part.Id) &&
                build.Design.PortOf(part.Parent, part.Mount!).Releasable,
            _ => true
        };
    }

    public static bool Accepts(Build build, Part part, WorkKind kind, StockItem? item, string vehicle, Catalog? catalog = null)
    {
        if (!MountAllows(build, part, kind)) return false;
        bool equipment = item == null || item.Kind == StockKind.Equipment && item.Id == vehicle;
        var power = part.Profile.Power ?? PowerProfile.Standard(part.Profile.Kind, build.Assembly);
        return kind switch
        {
            WorkKind.Install or WorkKind.Inspect => equipment,
            WorkKind.Charge => equipment && part.Profile.Kind == PartKind.Battery && power.ChargeWatts > 0 &&
                build.Design.Connections.Any(c => c.To == part.Id && c.Service == Service.Power),
            WorkKind.Repair => item?.Kind == StockKind.Consumable,
            WorkKind.Replace => item?.Kind == (part.Profile.Kind == PartKind.Battery ? StockKind.Battery : StockKind.Module) &&
                item.Spare is { } spare && (catalog?.Interchangeable(spare.Model, Model(build, part.Id)) ??
                    spare.Model == Model(build, part.Id)) &&
                spare.Durability <= part.Profile.Resistance.Durability && spare.EnergyUj <= power.InitialUj,
            _ => false
        };
    }

    public static string Label(WorkKind kind) => kind switch
    {
        WorkKind.Install => "Установка",
        WorkKind.Inspect => "Проверка",
        WorkKind.Charge => "Зарядка",
        WorkKind.Repair => "Ремонт",
        WorkKind.Replace => "Замена",
        _ => throw new ArgumentOutOfRangeException(nameof(kind))
    };
}

public sealed record WorkJob(WorkOrder Order, StockRef? Request, WorkStage Stage, long QueuedUs,
    string? Worker = null, long? StartedUs = null, long? EndUs = null, string? Reason = null)
{
    // Base work at the start of the current segment. Handover time earns no progress.
    public long RemainingUs { get; init; } = Stage == WorkStage.Completed ? 0 : Order.DurationUs;
    public string? PreviousWorker { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? RequestedWorker { get; init; }
    public long? HandoverUntilUs { get; init; }

    internal long RemainingAt(long now)
    {
        if (Stage != WorkStage.Working || HandoverUntilUs != null) return RemainingUs;
        long duration = EndUs!.Value - StartedUs!.Value;
        return RemainingUs - (long)((Int128)RemainingUs * (now - StartedUs.Value) / duration);
    }
}

public sealed partial record Scenario
{
    public WorkSite[] WorkSites { get; init; } = [];
    public WorkOrder[] WorkOrders { get; init; } = [];
}

public sealed partial class Episode
{
    private readonly Works works;
    public WorkJob[] Jobs => works.Jobs;
    public Spare PartState(string vehicle, string part) => works.PartState(vehicle, part);
}

internal sealed partial class Works
{
    public static void Validate(Scenario s, Catalog catalog)
    {
        Dictionary<string, WorkSite> sites = [];
        foreach (var site in s.WorkSites)
            if (site == null || string.IsNullOrWhiteSpace(site.Id) || !sites.TryAdd(site.Id, site) ||
                site.Slots <= 0 || site.HandoverUs < 0 || site.HandoverUs > long.MaxValue - s.DurationUs ||
                !s.Goals.Any(g => g.Side == site.Side) ||
                site.Vehicle != null && s.SideOf(site.Vehicle) != site.Side)
                throw new InvalidDataException("Проверьте название, сторону, число мест, время передачи и размещение мастерской.");

        HashSet<string> ids = [];
        foreach (var w in s.WorkOrders)
        {
            if (w == null || string.IsNullOrWhiteSpace(w.Id) || !ids.Add(w.Id) || !Enum.IsDefined(w.Kind) ||
                !sites.TryGetValue(w.Site, out var site) ||
                w.DurationUs <= 0 || w.DurationUs > (long.MaxValue - s.DurationUs - site.HandoverUs) / 2 ||
                s.Vehicles.FirstOrDefault(v => v.Vehicle == w.Vehicle) is not { } v ||
                site.Side != s.SideOf(w.Vehicle))
                throw new InvalidDataException("Проверьте название, длительность, мастерскую и машину для обслуживания.");
            var build = catalog.Builds.FirstOrDefault(b => b.Id == v.BuildId && b.Version == v.Version)
                ?? throw new InvalidDataException($"Проверьте версию сборки для «{w.Vehicle}».");
            var part = build.Design.Get(w.Part);
            StockItem? item = null;
            if (w.Item != null)
            {
                item = s.Stock.FirstOrDefault(i => i.Id == w.Item);
                if (item == null ||
                    !s.Boards.Any(b => b.Address == item.Warehouse && b.Side == site.Side))
                    throw new InvalidDataException($"Укажите складскую позицию своей стороны для «{w.Id}».");
            }
            if (!WorkOrder.Accepts(build, part, w.Kind, item, w.Vehicle, catalog))
                throw new InvalidDataException($"«{w.Id}» · проверьте узел, крепление, материал и совместимость запасной части.");
        }
    }
}
