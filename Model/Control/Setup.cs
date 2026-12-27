namespace Nrtk;

public sealed partial record Scenario
{
    public Scenario ExplicitControl()
    {
        var (rights, functions) = Controls.Resolve(this);
        return this with
        {
            Functions = functions,
            Permissions = [.. Permissions, .. rights.Values.Where(p =>
                p.Key.Kind == PermissionKind.Candidate && !Permissions.Any(item => item.Key == p.Key))]
        };
    }
}

internal sealed partial class Controls
{
    public static void Validate(Scenario scenario) => Resolve(scenario);

    // Compact scenarios describe initial candidates by operator flags. Turn these
    // into the same records as explicit assignments before the first decision.
    internal static (Dictionary<PermissionKey, Permission> Rights, FunctionProfile[] Functions) Resolve(Scenario s)
    {
        if (s.HandoverUs <= 0 || s.HandoverUs > long.MaxValue - s.DurationUs)
            throw new InvalidDataException("Укажите положительное время подготовки смены.");
        var actors = s.Actors.ToDictionary(a => a.Actor);
        var vehicles = s.Vehicles.ToDictionary(v => v.Vehicle, v => s.SideOf(v.Vehicle));
        var functions = new Dictionary<(string, FunctionKind), FunctionProfile>();
        foreach (var f in s.Functions)
            if (f == null || !vehicles.ContainsKey(f.Vehicle) || !FunctionProfile.Kinds.Contains(f.Function) ||
                !functions.TryAdd((f.Vehicle, f.Function), f))
                throw new InvalidDataException("Проверьте машину и уникальность назначений на её функции.");

        Dictionary<PermissionKey, Permission> rights = [];
        if (s.Permissions.Any(p => p == null))
            throw new InvalidDataException("Проверьте список разрешений.");
        foreach (var p in s.Permissions.Concat(s.TaskDefaults()))
        {
            if (p?.Key is not { } key || !actors.TryGetValue(key.Actor, out var a) || p.Revision != 1 ||
                !rights.TryAdd(key, p))
                throw new InvalidDataException("Проверьте актора, уникальность и начальную редакцию разрешения.");
            bool valid = key.Kind switch
            {
                PermissionKind.Candidate or PermissionKind.ManageFunction => key.Scope == null &&
                    key.Function is { } kind && FunctionProfile.Kinds.Contains(kind) &&
                    vehicles.GetValueOrDefault(key.Endpoint) == a.Side,
                PermissionKind.AssignTask or PermissionKind.AmendOthers => key.Function == null &&
                    key.Scope == null && key.Actor != key.Endpoint && actors.GetValueOrDefault(key.Endpoint)?.Side == a.Side,
                PermissionKind.IssueStock => key.Function == null && !string.IsNullOrWhiteSpace(key.Scope) &&
                    s.Boards.Any(b => b.Side == a.Side && b.Address == key.Endpoint),
                _ => false
            };
            if (!valid) throw new InvalidDataException($"Проверьте область разрешения для актора «{key.Actor}».");
        }

        foreach (var vehicle in vehicles.Keys)
        foreach (var kind in FunctionProfile.Kinds)
        {
            if (!functions.TryGetValue((vehicle, kind), out var f))
            {
                var owners = s.Actors.Where(a => a.Vehicle == vehicle && (kind switch
                {
                    FunctionKind.Drive => a.CanDrive,
                    FunctionKind.Payload => a.CanUsePayload,
                    _ => a.CanManageNodes
                })).ToArray();
                if (owners.Length > 1)
                    throw new InvalidDataException($"Укажите одного управляющего для «{vehicle} · {FunctionProfile.Label(kind)}».");
                f = new(vehicle, kind, owners.FirstOrDefault()?.Actor);
                functions.Add((vehicle, kind), f);
                if (f.Actor != null)
                {
                    var key = new PermissionKey(f.Actor, PermissionKind.Candidate, vehicle, kind);
                    rights.TryAdd(key, new(key));
                }
            }
            if (f.Actor != null && rights.GetValueOrDefault(
                new(f.Actor, PermissionKind.Candidate, vehicle, kind))?.Allowed != true)
                throw new InvalidDataException($"Нет допуска к назначению «{vehicle} · {FunctionProfile.Label(kind)}» для «{f.Actor}».");
        }

        HashSet<PermissionAdmin> admins = [];
        foreach (var admin in s.PermissionAdmins)
        {
            if (admin?.Key is not { } key || !actors.TryGetValue(key.Actor, out var owner))
                throw new InvalidDataException("Проверьте область полномочий распорядителя.");
            if (key.Function == null && key.Scope != null && !rights.ContainsKey(key))
            {
                if (key.Endpoint == key.Actor && key.Kind is PermissionKind.Telemetry or PermissionKind.Live)
                {
                    var feed = owner.Feeds.FirstOrDefault(f => f.Source == key.Scope) ??
                        (owner.Vehicle != "" && owner.Vehicle == key.Scope ? new Feed(key.Scope) : null);
                    if (feed != null) rights.Add(key, new(key, key.Kind == PermissionKind.Telemetry ? feed.Telemetry : feed.Live));
                }
                if (key.Kind is PermissionKind.BoardRead or PermissionKind.BoardPublish or PermissionKind.BoardEdit &&
                    s.Boards.SingleOrDefault(b => b.Address == key.Endpoint)?.Grants
                        .SingleOrDefault(g => g.Actor == key.Actor && g.Scope == key.Scope) is { } grant)
                    rights.Add(key, new(key, key.Kind switch
                    {
                        PermissionKind.BoardRead => grant.Read,
                        PermissionKind.BoardPublish => grant.Publish,
                        _ => grant.Edit
                    }));
            }
            if (!rights.ContainsKey(key) || admin.Actor == key.Actor ||
                !admins.Add(admin) || actors.GetValueOrDefault(admin.Actor)?.Side != actors[admin.Key.Actor].Side)
                throw new InvalidDataException("Распорядитель может менять только указанное чужое разрешение своей стороны.");
        }
        return (rights, [.. functions.Values]);
    }
}
