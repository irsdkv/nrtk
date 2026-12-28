using static System.FormattableString;

namespace Nrtk;

internal sealed partial class Works
{
    // Only exchanged slots override the initial physical identity. Condition and
    // charge always come from the machine itself, even while service is queued.
    private readonly Dictionary<string, string> serials = [];
    private readonly Dictionary<string, string> slotModels = scenario.WorkOrders.Where(w => w.Kind == WorkKind.Replace)
        .DistinctBy(w => (w.Vehicle, w.Part))
        .ToDictionary(w => Spare.OriginalSerial(w.Vehicle, w.Part), w => WorkOrder.Model(unit(w.Vehicle).Build, w.Part));
    private readonly Dictionary<string, string> spareModels = scenario.Stock.Where(i => i.Spare != null)
        .ToDictionary(i => i.Spare!.Serial, i => i.Spare!.Model);

    public Spare PartState(string vehicle, string part)
    {
        var u = unit(vehicle);
        var health = u.Payload.Capture().Parts[part];
        string original = Spare.OriginalSerial(vehicle, part);
        string serial = serials.GetValueOrDefault(original, original);
        // A moved part keeps its source model, whether it started on the shelf or in another machine.
        string model = serial == original ? WorkOrder.Model(u.Build, part) :
            spareModels.GetValueOrDefault(serial) ?? slotModels[serial];
        return new(serial, model, health.Durability, u.Equipment.StoredUj(part), health.OutageUntilUs);
    }

    private static void Charger(BattleUnit u, string part, bool active)
    {
        if (active) u.Equipment.PausedChargers.Remove(part);
        else u.Equipment.PausedChargers.Add(part);
    }

    private static bool CanCharge(BattleUnit u, string part)
    {
        if (u.Equipment.Full(part)) return true;
        bool paused = u.Equipment.PausedChargers.Remove(part);
        bool available = u.Allocate().Charging(part);
        if (paused) u.Equipment.PausedChargers.Add(part);
        return available;
    }

    // Paused work belongs to the removed serial. Only an outstanding need carries over to the new part.
    private void RecheckPaused(WorkOrder exchange, Spare installed, double maximum)
    {
        for (int i = first; i < jobs.Count; i++)
        {
            var j = jobs[i];
            var w = j.Order;
            if (j.Stage != WorkStage.Waiting || j.PreviousWorker == null ||
                w.Vehicle != exchange.Vehicle || w.Part != exchange.Part ||
                j.Request is { } key && stock.Find(key)?.Stage != StockStage.Arrived) continue;
            bool satisfied = w.Kind switch
            {
                WorkKind.Repair => installed.Durability == maximum,
                WorkKind.Replace => installed.Durability == maximum && installed.OutageUntilUs <= now(),
                WorkKind.Charge => unit(w.Vehicle).Equipment.Full(w.Part),
                _ => false
            };
            if (!satisfied)
            {
                Update(i, j with { RemainingUs = w.DurationUs, PreviousWorker = null }, "work-wait",
                    $"Узел заменён · работа с начала для {installed.Serial}");
                continue;
            }
            string reason = $"Узел заменён · для {installed.Serial} работа не требуется";
            if (w.Kind == WorkKind.Charge && j.Request != null)
            {
                Finish(i, j, reason);
                continue;
            }
            Update(i, j with { Stage = WorkStage.Cancelled, EndUs = now() }, "work-cancel", reason);
            if (j.Request is { } request)
            {
                stock.Ready(request);
                stock.Wait(request, reason);
            }
        }
    }

    private string Apply(WorkJob job)
    {
        var w = job.Order;
        if (w.Kind == WorkKind.RepairStock)
        {
            var repaired = stock.RepairStock(job.Request!.Value);
            return Invariant($"прочность {repaired.Durability:0.##}");
        }
        var u = unit(w.Vehicle);
        var before = PartState(w.Vehicle, w.Part);
        var part = u.Design.Get(w.Part);
        switch (w.Kind)
        {
            case WorkKind.Repair:
            case WorkKind.Replace:
                var after = before with { Durability = part.Profile.Resistance.Durability };
                if (w.Kind == WorkKind.Replace)
                {
                    after = stock.Exchange(job.Request!.Value, before);
                    serials[Spare.OriginalSerial(w.Vehicle, w.Part)] = after.Serial;
                    partReplaced(w.Vehicle, w.Part);
                    var equipment = u.Equipment.Capture();
                    if (equipment.RemainingUj.ContainsKey(w.Part))
                    {
                        equipment.RemainingUj[w.Part] = after.EnergyUj;
                        u.Equipment.Restore(equipment);
                    }
                }
                else stock.Use(job.Request!.Value);
                var damage = u.Payload.Capture();
                damage.Parts[w.Part] = new(after.Durability, after.OutageUntilUs > now() ? after.OutageUntilUs : 0);
                u.Payload.Restore(damage, now());
                if (w.Kind == WorkKind.Replace) RecheckPaused(w, after, part.Profile.Resistance.Durability);
                string serial = w.Kind == WorkKind.Replace ? $"{before.Serial} → {after.Serial} · " : "";
                string energy = before.EnergyUj == after.EnergyUj ? "" :
                    Invariant($" · энергия {before.EnergyUj / 1_000_000m:0.###} → {after.EnergyUj / 1_000_000m:0.###} Дж");
                return Invariant($"{serial}прочность {before.Durability:0.##} → {after.Durability:0.##}{energy}");
            case WorkKind.Install:
                u.Assembly.Design = u.Design.Move(w.Part, part.Parent, part.Mount, part.Local);
                break;
        }
        return w.Kind == WorkKind.Charge
            ? Invariant($"заряд {before.EnergyUj / 1_000_000m:0.###} Дж")
            : Invariant($"прочность {before.Durability:0.##} из {part.Profile.Resistance.Durability:0.##}");
    }
}
