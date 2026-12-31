using System.Collections.Immutable;
using System.Text.Json.Serialization;

namespace Nrtk;

public sealed partial record Scenario
{
    public StockItem[] Stock { get; init; } = [];

    public IEnumerable<string> ReservePersonnel(string side)
    {
        foreach (var p in Personnel())
        {
            if (p.Side != side || p.Vehicle != null) continue;
            var actor = Actors.FirstOrDefault(a => a.Actor == p.Id);
            if (actor == null ? p.Technician : p.Operator && actor.Human && !actor.Local &&
                actor.InitialTasks.Length == 0 && !Functions.Any(f => f.Actor == p.Id))
                yield return p.Id;
        }
    }

    // A remote operator reports to their own post. Only a technician boards a vehicle.
    internal bool OperatorPost(StockItem item) =>
        item.Kind == StockKind.Person && Actors.Any(a => a.Actor == item.Id);
}

public enum StockKind { Equipment, Module, Battery, Light, Consumable, Fuel, Person }

// A slot survives a swap. The serial travels with the actual removed or installed part.
public sealed record Spare(string Serial, string Model, double Durability, decimal EnergyUj = 0, long OutageUntilUs = 0)
{
    // The first literal slash separates the vehicle from the original part id.
    public static string OriginalSerial(string vehicle, string partId) =>
        vehicle.Replace("%", "%25").Replace("/", "%2F") + "/" + partId;
}

public sealed record StockItem(string Id, string Warehouse, string Scope, StockKind Kind, int Quantity = 1, Spare? Spare = null)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public double UnitKg { get; init; }

    [JsonIgnore] public string Unit => Kind == StockKind.Fuel ? "мл" : Kind == StockKind.Person ? "чел." : "шт.";

    public static string Label(StockKind kind) => kind switch
    {
        StockKind.Equipment => "Техника",
        StockKind.Module => "Модуль",
        StockKind.Battery => "Батарея",
        StockKind.Light => "Освещение",
        StockKind.Consumable => "Материалы",
        StockKind.Fuel => "Топливо",
        StockKind.Person => "Сотрудник",
        _ => throw new ArgumentOutOfRangeException(nameof(kind))
    };
}

[method: JsonConstructor]
public readonly record struct StockRef(string Warehouse, string Id);

public sealed record ReturnDisconnect(long Revision, string Connections);
public sealed record WorkChange(long Revision, string WorkId, string? Worker = null);
public sealed record WorkAssignment(long Revision, string WorkId, string? Worker, bool Working, bool Handover, long HandoverUs);
public sealed record StockExchange(string InstalledSerial, string RemovedSerial, long AtUs);
public sealed record WorkCandidate(string Item, string WorkId, string Worker);

public sealed partial record StockOrder(string Id, string Warehouse, string Item, string Recipient, int Quantity = 1, bool Cancel = false)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? WorkId { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public WorkChange? Change { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public long? WithdrawReturn { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ReturnDisconnect? Disconnect { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? RepairSerial { get; init; }
    [JsonIgnore] public StockRef Key => new(Warehouse, Id);
}

public enum StockStage { Reserved, Preparing, Transit, Arrived, Ready, Returning, Returned, Cancelled, Used }

public sealed record StockRequest(StockOrder Order, string Author, StockStage Stage, int Remaining, long ChangedUs,
    string? Reason = null)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public OperatorStockAuthority? OperatorAuthority { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public WorkAssignment? Service { get; init; }

    // Only a completed swap changes which serial travels back under this request.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public StockExchange? Exchange { get; init; }

    // Only a machine still at its destination can withdraw this return.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public StockStage? ReturnFrom { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public long ReturnRevision { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ReturnDisconnect? Disconnect { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? RepairSerial { get; init; }
    [JsonIgnore] internal StockStage ServiceStage => ReturnFrom ?? Stage;
    [JsonIgnore] internal bool HoldsSpare => RepairSerial != null &&
        Stage is StockStage.Reserved or StockStage.Preparing or StockStage.Transit or StockStage.Arrived;

    public string StageLabel(StockKind? kind) => this switch
    {
        { Stage: StockStage.Arrived, Service.Handover: true } => "Передача работы",
        { Stage: StockStage.Arrived, Service.Working: true } => "В работе",
        { Stage: StockStage.Arrived, Service.Working: false } => "В очереди",
        { Stage: StockStage.Arrived } when kind is not (StockKind.Light or StockKind.Fuel) => "Доставлено",
        { Stage: StockStage.Returning, Exchange: not null } => "Возврат снятой детали",
        { Stage: StockStage.Returned, Exchange: not null } => "Снятая деталь принята",
        { Stage: StockStage.Used, RepairSerial: not null } => "Ремонт завершён",
        _ => Label(Stage, kind)
    };

    public static string Label(StockStage stage, StockKind? kind = null) => stage switch
    {
        StockStage.Arrived when kind is StockKind.Light or StockKind.Fuel => "Ожидает загрузки",
        StockStage.Used when kind is StockKind.Light or StockKind.Fuel => "Загружено в устройство",
        StockStage.Ready when kind is StockKind.Light or StockKind.Fuel => "Загружено частично",
        StockStage.Reserved => "Зарезервировано",
        StockStage.Preparing => "Подготовка",
        StockStage.Transit => "Выдано, в пути",
        StockStage.Arrived => "Прибыло, ожидает обслуживания",
        StockStage.Ready => "Передано получателю",
        StockStage.Returning => "Возврат",
        StockStage.Returned => "Возвращено",
        StockStage.Cancelled => "Отменено до выдачи",
        StockStage.Used when kind == StockKind.Person => "Игровая потеря",
        StockStage.Used => "Израсходовано",
        _ => throw new ArgumentOutOfRangeException(nameof(stage))
    };
}

public sealed record StockBalance(StockItem Item, int Stored, int Reserved, long ObservedUs = 0)
{
    [JsonIgnore] public int Free => Stored - Reserved;
}

public sealed record StockDestination(string Item, string Recipient,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? WorkId = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Service = null)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool Replacement { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? RepairSlot { get; init; }
    [JsonIgnore] public string Label => WorkId == null ? Recipient : $"{Recipient} · {Service} · {WorkId}";
}

public sealed record StockReceipt(string Warehouse, string Id, long SentUs, string? Answer = null, long? ReceivedUs = null);

public sealed record StockView(ImmutableArray<StockBalance> Balances, ImmutableArray<StockRequest> Requests)
{
    public ImmutableArray<StockDestination> Destinations { get; init; } = [];
    public ImmutableArray<WorkCandidate> Technicians { get; init; } = [];
    public StockReceipt? Last { get; init; }
    internal static readonly StockView Empty = new([], []);

    public bool Equals(StockView? other) => other != null && Last == other.Last &&
        Balances.SequenceEqual(other.Balances) && Requests.SequenceEqual(other.Requests) &&
        Destinations.SequenceEqual(other.Destinations) && Technicians.SequenceEqual(other.Technicians);
    public override int GetHashCode() => HashCode.Combine(Balances.Length, Requests.Length);
}
