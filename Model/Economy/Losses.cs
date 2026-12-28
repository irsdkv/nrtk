namespace Nrtk;

// Both totals are relative to the budgeted side, even from another point of view.
public sealed record MaterialScore(string Side, long Destroyed, long Lost);

public sealed partial class Episode
{
    public MaterialScore? PlayerScore => Results.FirstOrDefault(o => o.Material != null)?.Material;

    // A null command marks a serial already disabled without credit. Repairs,
    // storage and swaps never remove an entry. The purchase prices stay pinned.
    private sealed record Loss(string Serial, long? CommandId);
    private readonly Dictionary<string, (string Side, PriceLine Part)> hardware = [];
    private readonly Dictionary<string, long?> losses = [];

    private void TrackLosses()
    {
        foreach (var goal in Scenario.Goals)
            foreach (var line in Prices.Quote(Scenario, Installed(), goal.Side).Lines)
                if (line.Serial != null) hardware.Add(line.Serial, (goal.Side, line));
        foreach (var serial in DisabledSerials()) losses.Add(serial, null);
        foreach (var target in roster)
            target.Payload.PartDestroyed = (part, command) =>
            {
                var serial = works.PartState(target.Vehicle, part).Serial;
                // An external service may also resolve an effect. Only a real
                // opposing vehicle's hit earns credit, including delayed hits.
                bool hostile = command != null && machines.TryGetValue(command.Vehicle, out var source) &&
                    source.Side != target.Side;
                losses.TryAdd(serial, hostile ? command!.Id : null);
            };
    }

    private IEnumerable<string> DisabledSerials()
    {
        foreach (var u in roster)
            foreach (var part in u.Design.Parts)
                if (u.Payload.Destroyed(part.Id)) yield return works.PartState(u.Vehicle, part.Id).Serial;
        foreach (var item in Scenario.Stock)
            if (stock.Item(item.Id).Spare is { Durability: 0 } spare) yield return spare.Serial;
    }

    private IEnumerable<(string Side, PriceLine Part)> CreditedLosses()
    {
        foreach (var (serial, item) in hardware)
            if (losses.GetValueOrDefault(serial) != null) yield return item;
    }

    public (string Side, PriceLine Part)[] ResearchLosses()
    {
        if (PlayerSide != null || !Finished || Scenario.Budget == null) return [];
        return [.. CreditedLosses()];
    }

    private MaterialScore Score(string side)
    {
        long destroyed = 0, lost = 0;
        foreach (var (owner, part) in CreditedLosses())
        {
            if (owner == side) lost = checked(lost + part.Amount);
            else destroyed = checked(destroyed + part.Amount);
        }
        return new(side, destroyed, lost);
    }

    private void RestoreLosses(SavedBattle saved)
    {
        static InvalidDataException Invalid() => new("Проверьте учёт потерь техники и оборудования.");
        if (saved.Losses == null)
        {
            if (Scenario.Budget != null) throw Invalid();
            return;
        }
        if (Scenario.Budget == null) throw Invalid();
        var accepted = saved.Delivery.Received.Where(r => r.Result.Action is { Accepted: true } &&
            r.Message.Body.Command is { Function: FunctionKind.Payload } && r.ReceivedUs < NowUs)
            .ToDictionary(r => r.Message.Id, r => r.Message.Body.Command!.Vehicle);
        HashSet<string> seen = [];
        foreach (var loss in saved.Losses)
        {
            if (loss?.Serial == null || !hardware.TryGetValue(loss.Serial, out var target) || !seen.Add(loss.Serial))
                throw Invalid();
            if (loss.CommandId is long id && (losses.ContainsKey(loss.Serial) ||
                !accepted.TryGetValue(id, out var vehicle) || !machines.TryGetValue(vehicle, out var source) ||
                source.Side == target.Side)) throw Invalid();
            losses[loss.Serial] = loss.CommandId;
        }
        if (seen.Count != losses.Count || DisabledSerials().Any(s => !seen.Contains(s))) throw Invalid();
    }
}
