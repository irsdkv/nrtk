namespace Nrtk;

public sealed record ReserveAllocation(string Item, string Commander, int Quantity, long Revision = 1);
public sealed record VehicleAffiliation(string Vehicle, string Commander, long Revision = 1);
public sealed record DetachmentSetup(ActorProfile Leader, string[] Operators, string[] Vehicles,
    ReserveAllocation[] Reserve, string? Terminal = null);

public sealed partial record Scenario
{
    public bool CommandOrganizationPrepared { get; init; }
    public VehicleAffiliation[] CommandVehicles { get; init; } = [];
    public ReserveAllocation[] CommandReserves { get; init; } = [];
}

// Preparation changes the draft, before any clocks, inventories or network queues exist.
public static class CommandPreparation
{
    public static Scenario AssignFunction(Scenario scenario, string manager, Handover order)
    {
        if (!scenario.CommandModel || scenario.CommandOrganizationPrepared || order.ExpectedNumber != 1)
            throw new ArgumentException("Начальное назначение меняется только в неподтверждённой подготовке; номер назначения равен 1.");
        var explicitPlan = scenario.ExplicitControl();
        var function = explicitPlan.Functions.SingleOrDefault(f => f.Vehicle == order.Vehicle && f.Function == order.Function)
            ?? throw new ArgumentException("Нет такой функции машины.");
        bool Allowed(PermissionKey key) => explicitPlan.Permissions.Any(p => p.Key == key && p.Allowed);
        if (!Allowed(new(manager, PermissionKind.ManageFunction, order.Vehicle, order.Function)))
            throw new ArgumentException("Нет права менять управляющего этой функцией.");
        if (order.Candidate is { } candidate && (!Allowed(new(candidate, PermissionKind.Candidate, order.Vehicle, order.Function)) ||
            explicitPlan.Stock.Any(i => i.Kind == StockKind.Person && i.Id == candidate)))
            throw new ArgumentException("У кандидата нет допуска или он находится в резерве.");
        return explicitPlan with { Functions = [.. explicitPlan.Functions.Select(f => f == function ? f with { Actor = order.Candidate } : f)] };
    }

    public static Scenario Organize(Scenario scenario, string commander, DetachmentSetup[] detachments)
    {
        if (!scenario.CommandModel || detachments == null || detachments.Length > 5 ||
            scenario.Actors.SingleOrDefault(a => a.Actor == commander) is not { Role: ActorRole.Commander } hq)
            throw new ArgumentException("Выберите штаб стороны и не более пяти отрядов.");
        var oldLeaders = scenario.Actors.Where(a => a.Side == hq.Side && a.Role == ActorRole.Leader)
            .Select(a => a.Actor).ToHashSet();
        var actors = scenario.Actors.Where(a => !oldLeaders.Contains(a.Actor)).Select(a =>
            a.Side == hq.Side && a.Actor != commander ? a with { Superior = commander } : a).ToList();
        HashSet<string> members = [], vehicles = [], names = [.. actors.Select(a => a.Actor)];
        List<ReserveAllocation> allocations = [.. scenario.CommandReserves.Where(a => !oldLeaders.Contains(a.Commander))];
        allocations.RemoveAll(a => scenario.Actors.Any(p => p.Actor == a.Commander && p.Side == hq.Side));
        List<VehicleAffiliation> ownership = [.. scenario.CommandVehicles.Where(v => scenario.SideOf(v.Vehicle) != hq.Side)];
        foreach (var d in detachments)
        {
            if (d?.Leader is not { } leader || string.IsNullOrWhiteSpace(leader.Actor) || !names.Add(leader.Actor) ||
                leader.Side != hq.Side || leader.Role != ActorRole.Leader || string.IsNullOrWhiteSpace(leader.InitialInfo) ||
                d.Operators == null || d.Vehicles == null || d.Reserve == null)
                throw new ArgumentException("У отряда нужны уникальный лейтенант, личные вводные и перечень ресурсов.");
            foreach (string id in d.Operators)
            {
                int index = actors.FindIndex(a => a.Actor == id && a.Side == hq.Side && a.Actor != commander);
                if (index < 0 || !members.Add(id)) throw new ArgumentException("Оператор может состоять только в одном отряде своей стороны.");
                actors[index] = actors[index] with { Superior = leader.Actor, Division = leader.Division };
            }
            foreach (string id in d.Vehicles)
            {
                if (!scenario.Vehicles.Any(v => v.Vehicle == id) || scenario.SideOf(id) != hq.Side || !vehicles.Add(id))
                    throw new ArgumentException("Машина может принадлежать только одному отряду своей стороны.");
                ownership.Add(new(id, leader.Actor));
            }
            foreach (var reserve in d.Reserve)
            {
                if (reserve == null || reserve.Commander != leader.Actor || reserve.Quantity <= 0 ||
                    scenario.Stock.SingleOrDefault(i => i.Id == reserve.Item) is not { } item ||
                    !scenario.Boards.Any(b => b.Address == item.Warehouse && b.Side == hq.Side))
                    throw new ArgumentException("Проверьте ресурс, количество и владельца резерва отряда.");
                allocations.Add(reserve);
            }
            actors.Add(leader with { Superior = commander });
        }
        foreach (var group in allocations.GroupBy(a => a.Item))
            if (group.Sum(a => (long)a.Quantity) > scenario.Stock.Single(i => i.Id == group.Key).Quantity ||
                group.DistinctBy(a => a.Commander).Count() != group.Count())
                throw new ArgumentException("Резерв превышает остаток или повторяет закрепление одному отряду.");
        ownership.AddRange(scenario.Vehicles.Where(v => scenario.SideOf(v.Vehicle) == hq.Side && !vehicles.Contains(v.Vehicle))
            .Select(v => new VehicleAffiliation(v.Vehicle, commander)));

        // Headquarters and lieutenants use existing permission and handover procedures.
        var managers = actors.Where(a => a.Side == hq.Side && a.Role is ActorRole.Commander or ActorRole.Leader).ToArray();
        var affected = scenario.Actors.Where(a => a.Side == hq.Side).Select(a => a.Actor).Concat(managers.Select(a => a.Actor)).ToHashSet();
        var rights = scenario.Permissions.Where(p => !oldLeaders.Contains(p.Key.Actor) &&
            !oldLeaders.Contains(p.Key.Endpoint) && !(affected.Contains(p.Key.Actor) &&
                p.Key.Kind is PermissionKind.AssignTask or PermissionKind.AmendOthers or PermissionKind.ManageFunction or PermissionKind.IssueStock)).ToList();
        foreach (var manager in managers)
        {
            foreach (var target in actors.Where(a => a.Side == hq.Side && a.Actor != manager.Actor && a.Role != ActorRole.Commander))
            foreach (var kind in new[] { PermissionKind.AssignTask, PermissionKind.AmendOthers })
                rights.Add(new(new(manager.Actor, kind, target.Actor), target.Superior == manager.Actor));
            foreach (var owned in ownership.Where(v => v.Commander == manager.Actor))
            foreach (var kind in FunctionProfile.Kinds)
                rights.Add(new(new(manager.Actor, PermissionKind.ManageFunction, owned.Vehicle, kind)));
            // Include inactive manager keys so a delivered transfer does not create new rights during a battle.
            foreach (var v in scenario.Vehicles.Where(v => scenario.SideOf(v.Vehicle) == hq.Side))
            foreach (var kind in FunctionProfile.Kinds)
                if (!rights.Any(p => p.Key == new PermissionKey(manager.Actor, PermissionKind.ManageFunction, v.Vehicle, kind)))
                    rights.Add(new(new(manager.Actor, PermissionKind.ManageFunction, v.Vehicle, kind), false));
            foreach (var item in scenario.Stock.Where(i => scenario.Boards.Any(b => b.Address == i.Warehouse && b.Side == hq.Side))
                         .DistinctBy(i => (i.Warehouse, i.Scope)))
                rights.Add(new(new(manager.Actor, PermissionKind.IssueStock, item.Warehouse, Scope: item.Scope)));
        }
        actors = actors.Select(a => a.Side != hq.Side ? a : a with
        {
            Addresses = [.. a.Addresses.Where(a => !oldLeaders.Contains(a.Address)),
                .. actors.Where(p => p.Side == hq.Side && p.Actor != a.Actor &&
                    !a.Addresses.Any(k => k.Address == p.Actor && !oldLeaders.Contains(k.Address))).Select(p => new MailAddress(p.Actor))]
        }).ToList();
        var headquartersTerminal = scenario.Terminals.FirstOrDefault(t => t.Addresses?.Contains(commander) == true);
        if (detachments.Length > 0 && headquartersTerminal == null)
            throw new ArgumentException("Для лейтенантов нужен терминал штаба.");
        var terminals = scenario.Terminals.Select(t => t with
            { Addresses = t.Addresses == null ? null : [.. t.Addresses.Where(a => !oldLeaders.Contains(a))] }).ToArray();
        foreach (var d in detachments)
        {
            string terminal = d.Terminal ?? headquartersTerminal!.Id;
            int index = Array.FindIndex(terminals, t => t.Id == terminal);
            if (index < 0 || terminals[index].Addresses == null || !(terminals[index].Station is { } station
                    ? station.Side == hq.Side && station.Available && station.EnergyUj > 0
                    : scenario.SideOf(terminals[index].Vehicle) == hq.Side && d.Vehicles.Contains(terminals[index].Vehicle)))
                throw new ArgumentException("Выберите доступную станцию своей стороны или терминал выделенной отряду машины.");
            terminals[index] = terminals[index] with { Addresses = [.. terminals[index].Addresses!, d.Leader.Actor] };
        }
        return scenario with
        {
            Actors = [.. actors], Permissions = [.. rights.DistinctBy(p => p.Key)], Terminals = terminals,
            CommandVehicles = [.. ownership], CommandReserves = [.. allocations],
            PermissionAdmins = [.. scenario.PermissionAdmins.Where(a => !oldLeaders.Contains(a.Actor) &&
                !oldLeaders.Contains(a.Key.Actor) && !oldLeaders.Contains(a.Key.Endpoint) && rights.Any(p => p.Key == a.Key))]
        };
    }
}

public sealed partial class Episode
{
    public Episode PreparedCommandOrganization(Scenario prepared)
    {
        if (!Scenario.CommandModel || Scenario.CommandOrganizationPrepared || NowUs != 0 || Cycle.Opened ||
            !prepared.CommandModel || prepared.CommandOrganizationPrepared)
            throw new InvalidOperationException("Организацию можно подтвердить один раз до начала боя.");
        var battle = new Episode(Installed(), prepared with { CommandOrganizationPrepared = true }, CutReturnUs);
        battle.RestorePlayerMessages(CapturePlayerMessages());
        return battle;
    }

    public Episode CreateCommandPreparationDraft(Scenario draft)
    {
        if (!Scenario.CommandModel || Scenario.CommandOrganizationPrepared || NowUs != 0 || Cycle.Opened ||
            !draft.CommandModel || draft.CommandOrganizationPrepared)
            throw new InvalidOperationException("Черновик подготовки доступен только до старта боя.");
        var battle = new Episode(Installed(), draft, CutReturnUs);
        battle.RestorePlayerMessages(CapturePlayerMessages());
        return battle;
    }
}
