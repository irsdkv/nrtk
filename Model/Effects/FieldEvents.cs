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

    private void ProcessFields()
    {
        for (int i = Fields.ActiveSites.Count - 1; i >= 0; i--)
        {
            var site = Fields.ActiveSites[i];
            if (site.Hazard is not { } hazard) continue;
            foreach (var unit in units)
            {
                if (Entry(unit, site) == null) continue;
                var detail = unit.Payload.Receive(unit.Design.Root, hazard.DamagePerEnergy, hazard.OutageUs, NowUs);
                journal.Add(NowUs, "hazard", site.Id, $"{unit.Actor.Vehicle} · {detail}");
                Fields.Remove(site);
                break;
            }
        }

        CheckWork();
    }

    private void CheckWork()
    {
        for (int i = Fields.Work.Count - 1; i >= 0; i--)
        {
            var work = Fields.Work[i];
            var unit = units.Single(u => u.Actor.Vehicle == work.Vehicle);
            var site = Fields.ActiveSites.SingleOrDefault(s => s.Id == work.Site);
            if (site != null && unit.Controlled(FunctionKind.Payload, unit.Allocate()) &&
                unit.Design.Owner(FunctionKind.Payload) is { } tool &&
                unit.World(tool.Id) is var at &&
                Fields.InReach(site, new(at.X, at.Y), at.Z, unit.Build.Effect.Impact.WorkReachM))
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
            if (!units.Any(u => u.Actor.Vehicle == work.Vehicle && u.Build.Effect.Impact.WorkReachM > 0 &&
                u.Payload.BusyUntilUs >= work.DueUs && work.DueUs - NowUs <= u.Build.Effect.Delivery.DelayUs))
                throw new InvalidDataException("Не найден инструмент для сохранённых работ.");
    }
}
