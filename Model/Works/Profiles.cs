using System.Text.Json.Serialization;

namespace Nrtk;

public enum WorkKind { Install, Inspect, Charge, Repair, Replace, RepairStock }
public enum WorkStage { Waiting, Working, Completed, Cancelled }

public sealed partial record PartProfile
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool InstallOnIntake { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool ChargeOnIntake { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool InspectOnIntake { get; init; }

    public IEnumerable<WorkKind> IntakeWork()
    {
        if (InstallOnIntake) yield return WorkKind.Install;
        if (ChargeOnIntake) yield return WorkKind.Charge;
        if (InspectOnIntake) yield return WorkKind.Inspect;
    }
}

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

    internal static Part? CargoToInstall(AssemblyDesign design, Part part)
    {
        while (!part.Cargo && part.Parent is { } parent) part = design.Get(parent);
        return part.Cargo ? part : null;
    }

    public static bool CanRequire(Build build, Part part, WorkKind kind)
    {
        if (!Accepts(build, part, kind, null, "")) return false;
        if (CargoToInstall(build.Design, part) is { } cargo && !MountAllows(build, cargo, WorkKind.Install)) return false;
        return kind != WorkKind.Charge || build.Design.Parts.Any(p =>
            p.Profile.Kind == PartKind.Generator && build.Design.Linked(p.Id, part.Id, Service.Power));
    }

    public static string Label(WorkKind kind) => kind switch
    {
        WorkKind.Install => "Установка",
        WorkKind.Inspect => "Проверка",
        WorkKind.Charge => "Зарядка",
        WorkKind.Repair => "Ремонт",
        WorkKind.RepairStock => "Ремонт на складе",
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

    // For a bench job the recipient is the warehouse, and the part is a reusable stock slot.
    public IEnumerable<(StockItem Slot, StockItem Kit)> BenchOptions(string warehouse, Catalog catalog)
    {
        foreach (var slot in Stock)
        {
            if (slot.Warehouse != warehouse || slot.Spare == null ||
                catalog.Source(slot.Spare.Model) is not { } source ||
                !WorkOrder.Accepts(source.Build, source.Part, WorkKind.Replace, slot, warehouse, catalog)) continue;
            foreach (var kit in Stock)
                if (kit.Warehouse == warehouse && kit.Scope == slot.Scope && kit.Kind == StockKind.Consumable)
                    yield return (slot, kit);
        }
    }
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
            if (w == null || !ids.Add(w.Id))
                throw new InvalidDataException("Проверьте название, длительность и мастерскую для обслуживания.");
            ValidateOrder(s, catalog, w);
        }
        foreach (var item in s.Stock.Where(i => i.Kind == StockKind.Equipment))
            ValidateIntake(s, catalog, item);
    }

    // Preparation checks only dependencies affected by a replacement. The
    // episode uses these same binding and intake rules for the complete plan.
    internal static void ValidateOrder(Scenario s, Catalog catalog, WorkOrder w)
    {
        var site = s.WorkSites.FirstOrDefault(site => site.Id == w.Site);
        if (string.IsNullOrWhiteSpace(w.Id) || !Enum.IsDefined(w.Kind) || site == null ||
            w.DurationUs <= 0 || w.DurationUs > (long.MaxValue - s.DurationUs - site.HandoverUs) / 2)
            throw new InvalidDataException("Проверьте название, длительность и мастерскую для обслуживания.");
        if (w.Kind == WorkKind.RepairStock)
        {
            if (site.Vehicle != null || !s.Boards.Any(b => b.Address == w.Vehicle && b.Side == site.Side) ||
                !s.BenchOptions(w.Vehicle, catalog).Any(o => o.Slot.Id == w.Part && o.Kit.Id == w.Item))
                throw new InvalidDataException($"«{w.Id}» · выберите мастерскую вне карты, деталь и материал из одного раздела своего склада.");
            if (!s.SupplyRoutes.Any(r => r?.Warehouse == w.Vehicle && r.Recipient == w.Vehicle))
                throw new InvalidDataException($"Для «{w.Id}» добавьте маршрут поставки материала со склада «{w.Vehicle}» на этот же склад.");
            return;
        }
        if (s.Vehicles.FirstOrDefault(v => v.Vehicle == w.Vehicle) is not { } v || site.Side != s.SideOf(w.Vehicle))
            throw new InvalidDataException($"Проверьте машину для «{w.Id}».");
        var build = Resolve(v, catalog);
        var part = build.Design.Parts.FirstOrDefault(p => p.Id == w.Part)
            ?? throw new InvalidDataException($"«{w.Id}» · Нет части «{w.Part}».");
        StockItem? item = null;
        if (w.Item != null)
        {
            item = s.Stock.FirstOrDefault(i => i.Id == w.Item);
            if (item == null || !s.Boards.Any(b => b.Address == item.Warehouse && b.Side == site.Side))
                throw new InvalidDataException($"Укажите складскую позицию своей стороны для «{w.Id}».");
        }
        if (!WorkOrder.Accepts(build, part, w.Kind, item, w.Vehicle, catalog))
            throw new InvalidDataException($"«{w.Id}» · проверьте узел, крепление, материал и совместимость запасной части.");
    }

    internal static void ValidateIntake(Scenario s, Catalog catalog, StockItem item)
    {
        var build = Resolve(s.Vehicles.Single(v => v.Vehicle == item.Id), catalog);
        var steps = s.WorkOrders.Where(w => w.Item == item.Id && w.Vehicle == item.Id).ToArray();
        foreach (var part in build.Design.Parts)
        foreach (var kind in part.Profile.IntakeWork())
        {
            int step = Array.FindIndex(steps, w => w.Part == part.Id && w.Kind == kind);
            string label = $"Приёмка «{item.Id}» · {part.Profile.Name} · {WorkOrder.Label(kind)}";
            if (step < 0)
                throw new InvalidDataException($"{label}. Добавьте обязательную работу для этой поставки.");
            if (kind != WorkKind.Install && WorkOrder.CargoToInstall(build.Design, part) is { } cargo &&
                !steps.Take(step).Any(w => w.Part == cargo.Id && w.Kind == WorkKind.Install))
                throw new InvalidDataException($"{label}. Сначала запланируйте установку «{cargo.Profile.Name}».");
        }
    }

    private static Build Resolve(Placement v, Catalog catalog) =>
        catalog.Builds.FirstOrDefault(b => b.Id == v.BuildId && b.Version == v.Version)
        ?? throw new InvalidDataException($"Проверьте версию сборки для «{v.Vehicle}».");
}
