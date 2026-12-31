using System.Text.Json.Serialization;

namespace Nrtk;

public sealed record CommandRequesterState(string Actor, ReinforcementStatus[] Requests);
public sealed record CommandOrganizationState(VehicleAffiliation[] Vehicles, ReinforcementStatus[] Requests,
    CommandRequesterState[] Known, CommandOrganizationKnowledge[] Organization, ReserveAllocation[] Allocations,
    CommandReserveAllocationResult[] Operations);

public sealed partial class Episode
{
    private sealed partial record SavedBattle
    {
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public CommandOrganizationState? CommandOrganization { get; init; }
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public OperatorOrderState? OperatorOrders { get; init; }
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public CommandIntelligenceState? CommandIntelligence { get; init; }
    }

    private CommandOrganizationState? CaptureCommandOrganization() => !Scenario.CommandModel ? null : new(
        [.. commandVehicles.Values], [.. reinforcements.Values],
        [.. reinforcementKnown.Select(kv => new CommandRequesterState(kv.Key, [.. kv.Value.Values]))],
        [.. actors.Keys.Select(actor => new CommandOrganizationKnowledge(actor,
            [.. commandKnownMembers[actor].Values], [.. commandKnownVehicles[actor].Values], [.. commandKnownReserves[actor].Values]))],
        [.. commandReserves.Values], [.. commandReserveOperations.Values]);

    private void RestoreCommandOrganization(CommandOrganizationState? state)
    {
        if (!Scenario.CommandModel)
        {
            if (state != null) throw new InvalidDataException("Командная организация указана вне командного режима.");
            return;
        }
        if (state == null) throw new InvalidDataException("Нет сохранённой командной организации.");
        commandReserves.Clear();
        foreach (var allocation in state.Allocations)
        {
            var item = Scenario.Stock.SingleOrDefault(i => i.Id == allocation.Item);
            string? side = Scenario.Boards.SingleOrDefault(b => b.Address == item?.Warehouse)?.Side;
            var original = Scenario.CommandReserves.SingleOrDefault(a => a.Item == allocation.Item && a.Commander == allocation.Commander);
            if (item == null || side == null || !CommandLeader(allocation.Commander, side) || allocation.Quantity < 0 ||
                allocation.Revision < 1 || allocation.Revision == 1 && allocation != original ||
                !commandReserves.TryAdd((allocation.Item, allocation.Commander), allocation))
                throw new InvalidDataException("Повреждено закрепление складского резерва.");
        }
        foreach (var a in actors.Values)
        {
            var brief = KnowledgeOf(a.Actor).CommandBrief;
            if (brief.Superior is { } parent && (!actors.TryGetValue(parent, out var leader) || leader.Side != a.Side ||
                    leader.Role is not (ActorRole.Commander or ActorRole.Leader) ||
                    a.Role == ActorRole.Leader && leader.Role != ActorRole.Commander))
                throw new InvalidDataException("Повреждена цепочка подчинения.");
            HashSet<string> seen = [a.Actor];
            for (string? current = brief.Superior; current != null; current = CommandParent(current))
                if (!seen.Add(current)) throw new InvalidDataException("Сохранённая цепочка подчинения образует цикл.");
            if (!brief.CommandActive && (a.Role != ActorRole.Leader || actors.Keys.Any(child => CommandParent(child) == a.Actor) ||
                    state.Vehicles.Any(v => v.Commander == a.Actor) || commandReserves.Values.Any(r => r.Commander == a.Actor && AllocationFree(r) > 0) ||
                    controls.Permissions.Any(p => p.Key.Actor == a.Actor && p.Allowed)))
                throw new InvalidDataException("Расформированный отряд сохраняет ресурсы или действующие права.");
            foreach (var p in controls.Permissions.Where(p => p.Key.Endpoint == a.Actor &&
                         p.Key.Kind is PermissionKind.AssignTask or PermissionKind.AmendOthers))
                if (p.Allowed != (p.Key.Actor == brief.Superior))
                    throw new InvalidDataException("Разрешение не соответствует доставленному подчинению.");
        }
        if (state.Vehicles.Length != commandVehicles.Count || state.Vehicles.DistinctBy(v => v.Vehicle).Count() != state.Vehicles.Length)
            throw new InvalidDataException("Состав закреплённой техники не совпадает с сохранением.");
        foreach (var v in state.Vehicles)
        {
            if (!commandVehicles.TryGetValue(v.Vehicle, out var original) || v.Revision < 1 ||
                v.Revision == 1 && v != original || !CommandLeader(v.Commander, Unit(v.Vehicle).Side))
                throw new InvalidDataException("Повреждена принадлежность машины.");
            commandVehicles[v.Vehicle] = v;
        }
        bool Valid(ReinforcementStatus r) => r != null && actors.TryGetValue(r.Requester, out var requester) &&
            ValidReinforcement(r.Request, requester.Side) && r.Revision > 0 && r.ChangedUs >= 0 && r.ChangedUs <= NowUs &&
            CommandHeadquarters(r.Commander, requester.Side) && Enum.IsDefined(r.Stage) &&
            r.Quantity >= 0 && r.Quantity <= r.Request.Quantity &&
            (r.Stage == ReinforcementStage.Reserved) == (r.Stock != null) &&
            (r.Stage == ReinforcementStage.Reserved ? r.Quantity > 0 : r.Quantity == 0) &&
            (r.Stock is not { } key || stock.Find(key) is { } shipment && shipment.Order.CommandOwner == r.Requester &&
                shipment.Order.Quantity == r.Quantity && shipment.Order.Warehouse == r.Request.Warehouse);
        reinforcements.Clear();
        foreach (var r in state.Requests)
            if (!Valid(r) || r.Stage == ReinforcementStage.Requested || !reinforcements.TryAdd((r.Requester, r.Request.Id), r))
                throw new InvalidDataException("Повреждена заявка на пополнение.");
        reinforcementKnown.Clear();
        foreach (var known in state.Known)
        {
            if (!actors.ContainsKey(known.Actor) || reinforcementKnown.ContainsKey(known.Actor))
                throw new InvalidDataException("Повреждён адресат результата снабжения.");
            reinforcementKnown[known.Actor] = [];
            foreach (var r in known.Requests)
            {
                if (!Valid(r) || known.Actor != r.Requester && known.Actor != r.Commander ||
                    !reinforcementKnown[known.Actor].TryAdd((r.Requester, r.Request.Id), r))
                    throw new InvalidDataException("Повреждены известные результаты снабжения.");
            }
        }
        foreach (var group in commandReserves.Values.GroupBy(a => a.Item))
            if (group.Sum(AllocationFree) > stock.Inventory.Balances.Single(b => b.Item.Id == group.Key).Free)
                throw new InvalidDataException("Закреплённый резерв превышает свободный остаток склада.");
        if (state.Organization.Length != actors.Count || state.Organization.DistinctBy(k => k.Actor).Count() != actors.Count)
            throw new InvalidDataException("Нет личных сведений об организации стороны.");
        foreach (var known in state.Organization)
        {
            if (!actors.TryGetValue(known.Actor, out var actor) || known.Members.DistinctBy(m => m.Actor).Count() != known.Members.Length ||
                known.Vehicles.DistinctBy(v => v.Vehicle).Count() != known.Vehicles.Length)
                throw new InvalidDataException("Повреждён адресат сведений об организации.");
            foreach (var m in known.Members)
                if (!actors.TryGetValue(m.Actor, out var member) || member.Side != actor.Side || m.Revision < 1 ||
                    m.Revision > KnowledgeOf(m.Actor).CommandBrief.CommandRevision ||
                    m.Revision == KnowledgeOf(m.Actor).CommandBrief.CommandRevision &&
                        (m.Superior != CommandParent(m.Actor) || m.Division != KnowledgeOf(m.Actor).CommandBrief.Division ||
                            m.Active != CommandActorActive(m.Actor)) ||
                    m.Superior != null && (!CommandLeader(m.Superior, actor.Side) ||
                        member.Role == ActorRole.Leader && Actor(m.Superior).Role != ActorRole.Commander))
                    throw new InvalidDataException("Повреждены известные сведения о подчинении.");
            foreach (var v in known.Vehicles)
                if (!commandVehicles.TryGetValue(v.Vehicle, out var actual) || Unit(v.Vehicle).Side != actor.Side ||
                    v.Revision < 1 || v.Revision > actual.Revision || v.Revision == actual.Revision && v != actual ||
                    !CommandLeader(v.Commander, actor.Side))
                    throw new InvalidDataException("Повреждены известные сведения о принадлежности.");
            commandKnownMembers[known.Actor] = known.Members.ToDictionary(m => m.Actor);
            commandKnownVehicles[known.Actor] = known.Vehicles.ToDictionary(v => v.Vehicle);
            commandKnownReserves[known.Actor] = [];
            foreach (var r in known.Reserves)
            {
                if (!commandReserves.TryGetValue((r.Item, r.Commander), out var allocation) || r.Revision < 1 ||
                    r.Revision > allocation.Revision || r.Revision == allocation.Revision && r.Allocated != allocation.Quantity ||
                    r.Available < 0 || r.Available > r.Allocated || r.ObservedUs < 0 || r.ObservedUs > NowUs ||
                    !commandKnownReserves[known.Actor].TryAdd((r.Item, r.Commander), r))
                    throw new InvalidDataException("Повреждены известные закрепления резерва.");
            }
        }
        commandReserveOperations.Clear();
        foreach (var operation in state.Operations)
            if (!actors.ContainsKey(operation.Author) || operation.AtUs < 0 || operation.AtUs > NowUs ||
                operation.Change.ExpectedRevision < 1 || string.IsNullOrWhiteSpace(operation.Change.Id) ||
                !commandReserveOperations.TryAdd((operation.Author, operation.Change.Id), operation))
                throw new InvalidDataException("Повреждены результаты изменения резерва.");
    }
}
