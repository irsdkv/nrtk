using System.Collections.Immutable;

namespace Nrtk;

public enum PermissionKind
{
    Candidate, ManageFunction, AssignTask, AmendOthers, IssueStock,
    Telemetry, Live, BoardRead, BoardPublish, BoardEdit
}

public sealed record PermissionKey(string Actor, PermissionKind Kind, string Endpoint,
    FunctionKind? Function = null, string? Scope = null);

public sealed record Permission(PermissionKey Key, bool Allowed = true, long Revision = 1)
{
    public static string Label(PermissionKind kind) => kind switch
    {
        PermissionKind.Candidate => "Допуск к назначению",
        PermissionKind.ManageFunction => "Смена управляющего",
        PermissionKind.AssignTask => "Постановка задач",
        PermissionKind.AmendOthers => "Изменение чужих задач",
        PermissionKind.IssueStock => "Выдача запаса",
        PermissionKind.Telemetry => "Телеметрия",
        PermissionKind.Live => "Поток наблюдений",
        PermissionKind.BoardRead => "Чтение раздела",
        PermissionKind.BoardPublish => "Публикация",
        PermissionKind.BoardEdit => "Правка публикации",
        _ => throw new ArgumentException("Неизвестный вид разрешения.")
    };
}
public sealed record PermissionAdmin(string Actor, PermissionKey Key);
public sealed record PermissionChange(PermissionKey Key, long ExpectedRevision, bool Allow);
public sealed record Handover(string Vehicle, FunctionKind Function, long ExpectedNumber, string? Candidate = null);
public sealed record Preparation(string Manager, Handover Request, long StartedUs, long DueUs, long RequestNumber);
public sealed record FunctionAssignment(string Vehicle, FunctionKind Function, string? Actor, long Number);
public sealed record ControlNotice(FunctionAssignment? Assignment = null, Permission? Permission = null,
    ActionResult? Refusal = null);

public sealed record FunctionProfile(string Vehicle, FunctionKind Function, string? Actor = null)
{
    public static readonly ImmutableArray<FunctionKind> Kinds =
        [FunctionKind.Drive, FunctionKind.Payload, FunctionKind.Controller, FunctionKind.Camera, FunctionKind.Mechanics];

    public static string Label(FunctionKind function) => function switch
    {
        FunctionKind.Drive => "Движение и полёт",
        FunctionKind.Payload => "Нагрузка",
        FunctionKind.Controller => "Выносные узлы",
        FunctionKind.Camera => "Датчики",
        FunctionKind.Mechanics => "Механизмы",
        _ => throw new ArgumentException("У функции нет команд оператора.")
    };
}

public sealed partial record Scenario
{
    public FunctionProfile[] Functions { get; init; } = [];
    public Permission[] Permissions { get; init; } = [];
    public PermissionAdmin[] PermissionAdmins { get; init; } = [];
    public long HandoverUs { get; init; } = 30_000_000;
}

public sealed partial record ActorAction
{
    public Handover? Handover { get; init; }
    public PermissionChange? PermissionChange { get; init; }
}

public sealed partial record MessageContent
{
    public Handover? Handover { get; init; }
    public PermissionChange? PermissionChange { get; init; }
    public ControlNotice? ControlNotice { get; init; }
}

public sealed partial record ActorView
{
    public ImmutableArray<FunctionAssignment> Controls { get; init; } = [];
    public ImmutableArray<Permission> Permissions { get; init; } = [];
    public ImmutableArray<PermissionKey> Administered { get; init; } = [];

    private bool ControlEquals(ActorView other) => Controls.SequenceEqual(other.Controls) &&
        Permissions.SequenceEqual(other.Permissions) && Administered.SequenceEqual(other.Administered);
}
