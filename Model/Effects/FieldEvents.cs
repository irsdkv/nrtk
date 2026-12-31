namespace Nrtk;

public sealed partial class Episode
{
    // A hazard senses the platform footprint, not detached parts or an
    // arbitrary endpoint of a long step. It does not block motion.
    private double? Entry(BattleUnit u, FieldSite site)
    {
        var root = u.Design.Root;
        double radius = double.Hypot(root.Profile.LengthM, root.Profile.WidthM) / 2;
        double height = root.Local.Z + root.Profile.HeightM / 2;
        var path = NowUs == 0 && u.Path.IntervalUs == 0
            ? new Trajectory(u.Position, u.Position, default, default, 0) : u.Path;
        return Contacts.Entry(path, site.Body, Terrain, radius, height);
    }

    private long LimitHazards(long elapsed)
    {
        foreach (var site in Fields.ActiveSites)
        {
            if (site.Hazard == null) continue;
            foreach (var u in units)
                if (Entry(u, site) is double t && t > 0)
                    elapsed = Math.Min(elapsed, (long)Math.Ceiling(t * u.Path.IntervalUs));
        }
        return elapsed;
    }

    private void ProcessHazards()
    {
        for (int i = Fields.ActiveSites.Count - 1; i >= 0; i--)
        {
            var site = Fields.ActiveSites[i];
            if (site.Hazard is not { } hazard) continue;
            foreach (var unit in units)
            {
                if (Entry(unit, site) == null) continue;
                var detail = unit.Payload.Receive(unit.Design.Root, hazard.DamagePerEnergy,
                    hazard.OutageUs, NowUs, hazard.Material);
                if (hazard.DamagePerEnergy > 0)
                    ObserveMaterialImpact(unit.Position, unit.Vehicle, unit.Design.Root.Id);
                journal.Add(NowUs, "hazard", site.Id, $"{unit.Vehicle} · {detail}");
                Fields.Remove(site);
                break;
            }
        }
    }

    private void DeliverEffect(PendingEffect effect)
    {
        if (effect.Profile.Delivery.Mode == DeliveryMode.Drop)
        {
            StartDrop(effect);
            return;
        }
        if (effect.Profile.Delivery.Mode == DeliveryMode.SingleUse)
        {
            var command = effect.Command;
            var unit = Unit(command.Vehicle);
            var option = unit.Equipment.SelectPayload(command.Part, command.Load)!;
            var at = unit.World(option.Part);
            var origin = new Point(at.X, at.Y);
            string? problem = unit.DeviceProblem(FunctionKind.Payload, unit.Allocate(), option.Part, option);
            if (problem == null && !effect.Profile.Delivery.InReach(command, origin, at.Z, Terrain))
                problem = "Точка вне досягаемости одноразового носителя";
            if (problem != null || !unit.Equipment.TryFire(option))
            {
                Interrupted(effect, problem ?? "Нет ресурса для применения");
                return;
            }
            string detail = unit.Payload.SpendCarrier(NowUs);
            journal.Add(NowUs, "carrier.spent", unit.Vehicle, $"Одноразовый носитель израсходован · {detail}", command.Id);
            effect = effect with { Origin = origin, OriginZ = at.Z };
            PresentRelease(effect);
        }
        ResolveImpact(effect);
    }

    private void ResolveImpact(PendingEffect effect, bool contactObserved = false)
    {
        effect.Resolve(ImpactTargets(), Terrain, random, journal, Fields,
            contactObserved ? null : ObserveMaterialImpact, result => PresentEffect(effect, result));
    }

    private void Interrupted(PendingEffect effect, string reason) =>
        journal.Add(NowUs, "effect.interrupted", effect.Command.Vehicle,
            $"Подготовка прервана · {reason}", effect.Command.Id);

    // The old module takes its pending measurements and continuous work with it.
    private void OnPartReplaced(string vehicle, string part)
    {
        var owner = Unit(vehicle);
        supply.PartReplaced(owner, part);
        owner.DiscardCaptures(part);
        if (owner.Drop is { } drop && owner.Design.Get(drop.DropPart!).Parent is { } holder &&
            (drop.Command.Part == part || holder == part))
            CancelDrop(owner, $"Замена устройства «{part}»");
        foreach (var effect in effects.Where(e => e.Profile.Delivery.Mode != DeliveryMode.Timed &&
            e.Command.Vehicle == vehicle && e.Command.Part == part).ToArray())
        {
            effects.Remove(effect);
            Interrupted(effect, $"Замена устройства «{part}»");
        }
        var work = Fields.Work.SingleOrDefault(w => w.Vehicle == vehicle && w.Part == part);
        if (work == null) return;
        Fields.Work.Remove(work);
        journal.Add(NowUs, "work.interrupted", vehicle,
            $"Обработка участка «{work.Site}» прервана при замене инструмента «{part}»", work.CommandId);
    }

    private void CheckWork()
    {
        foreach (var unit in units)
        {
            if (unit.Drop != null) CheckDrop(unit);
            unit.DiscardInterruptedCaptures();
        }
        for (int i = effects.Count - 1; i >= 0; i--)
        {
            var effect = effects[i];
            if (effect.Profile.Delivery.Mode == DeliveryMode.Timed) continue;
            var command = effect.Command;
            var unit = Unit(command.Vehicle);
            var option = unit.Equipment.SelectPayload(command.Part, command.Load)!;
            if (unit.DeviceProblem(FunctionKind.Payload, unit.Allocate(), option.Part, option) is not { } reason) continue;
            effects.RemoveAt(i);
            Interrupted(effect, reason);
        }
        for (int i = Fields.Work.Count - 1; i >= 0; i--)
        {
            var work = Fields.Work[i];
            var unit = units.Single(u => u.Vehicle == work.Vehicle);
            var site = Fields.ActiveSites.SingleOrDefault(s => s.Id == work.Site);
            if (site != null && unit.Equipment.SelectPayload(work.Part, work.Load) is { } tool &&
                unit.Controlled(FunctionKind.Payload, unit.Allocate(), tool.Part) &&
                unit.World(tool.Part) is var at &&
                Fields.InReach(site, new(at.X, at.Y), at.Z, tool.Effect.Impact.WorkReachM))
            {
                if (work.DueUs > NowUs) continue;
                Fields.Remove(site);
                journal.Add(NowUs, "work.done", work.Vehicle, $"Участок «{site.Id}» расчищен", work.CommandId);
            }
            else
                journal.Add(NowUs, "work.interrupted", work.Vehicle,
                    $"Нет доступа к участку «{work.Site}» или инструменту", work.CommandId);
            Fields.Work.RemoveAt(i);
        }
    }

    private void ValidateWork()
    {
        foreach (var work in Fields.Work)
            if (!units.Any(u => u.Vehicle == work.Vehicle && work.Part != null && work.Load != null &&
                u.Equipment.SelectPayload(work.Part, work.Load) is { } tool && tool.Effect.Impact.WorkReachM > 0 &&
                u.Payload.BusyUntil(tool.Part) >= work.DueUs && work.DueUs - NowUs <= tool.Effect.Delivery.DelayUs))
                throw new InvalidDataException("Не найден инструмент для сохранённых работ.");
    }
}
