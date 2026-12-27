namespace Nrtk;

public sealed partial class Episode
{
    private void PlaceUnits()
    {
        foreach (var u in units)
        {
            if (u.Launch.Mount is not { } mount) continue;
            var carrier = units.SingleOrDefault(v => v.Actor.Vehicle == mount.Carrier)
                ?? throw new InvalidDataException($"Не найден носитель аппарата {u.Actor.Vehicle}.");
            u.Position = carrier.Position.Then(mount.Offset);
        }
        Launches.Validate(units, Terrain);
        var obstacles = Obstacles();
        foreach (var u in units)
        {
            var others = obstacles.Concat(units.Where(v => v != u).SelectMany(v => v.Bodies())).ToArray();
            bool clear = u.Launch.Mount == null
                ? GroundMotion.CanStand(u.Pose, Terrain, u.Design, others)
                : u.Bodies().All(b => Terrain.CanStand(b, others) && b.Bottom(Terrain) >= Terrain.HeightAt(b.Center));
            if (!clear || u.Mechanics.LooseBodies.Any(b => !Terrain.CanStand(b, Fields.Obstacles)))
                throw new InvalidDataException($"Проверьте размещение машины «{u.Actor.Vehicle}» и её частей на старте.");
        }
    }

    // Compute all trajectories before settling a single source. A guide can use
    // the carrier's remaining power only after the carrier has proposed its span.
    private long ProposeMotion(long elapsed, Obstacle[] obstacles)
    {
        foreach (var u in units)
        {
            u.Motion = default;
            u.Watts = 0;
            u.LiftUs = 0;
            if (u.Launch.Occupied) continue;
            double mounted = units.Where(v => v.Launch.Mount?.Carrier == u.Actor.Vehicle).Sum(v => v.Mass);
            if (u.Contact.Falling)
                u.Path = Contacts.Fall(u, elapsed, mounted);
            else if (u.Flight is { Airborne: true } or { Rolling: true })
                (u.Path, u.Watts) = Flight.Propose(u, Terrain, elapsed);
            else if (u.Build.Flight != null || !Contacts.OnGround(u, Terrain))
                u.Path = new(u.Position, u.Position, default, default, elapsed);
            else
            {
                var target = u.Mechanics.RequiresStop || u.Unavailable(FunctionKind.Drive, u.Power) != null
                    ? null : u.Target;
                u.Motion = GroundMotion.Propose(u.Pose, target, Terrain, u.Build.Drive,
                    u.Power.DriveWatts, elapsed, u.Design, obstacles, extraLoadKg: mounted);
                u.Path = GroundMotion.Path(u.Position, u.Motion, Terrain);
                u.Watts = u.Motion.Watts;
            }
        }
        foreach (var u in units)
            if (u.Launch.Occupied) Launches.Propose(u, units, Terrain, elapsed);

        long limit = elapsed;
        foreach (var u in units)
        {
            limit = Math.Min(limit, u.Path.IntervalUs);
            limit = u.Mechanics.LimitInterval(limit, u.Pose, u.Power.HasPower, u.Others);
        }
        if (limit < elapsed) return limit;
        limit = Contacts.Limit(units, Terrain, elapsed, obstacles);
        if (limit < elapsed) return limit;
        // A held drive can charge faster than the original moving proposal.
        foreach (var u in units)
        {
            if (u.LiftUs > 0) limit = Math.Min(limit, Launches.SettleLift(u, elapsed));
            limit = u.Power.LimitInterval(limit, u.Watts);
        }
        return limit < elapsed ? limit : LimitHazards(elapsed);
    }

    private void ResolveMotion()
    {
        Contacts.Resolve(units, Terrain, NowUs, journal, Obstacles());
        foreach (var u in units)
        {
            if (u.Contact.Blocked || u.Contact.Landed) continue;
            if (u.Flight != null && Flight.Advance(u, Terrain) is { } detail)
                journal.Add(NowUs, "flight", u.Actor.Vehicle, detail);
            if (u.Motion.Reached || u.Motion.Blocked && u.Contact.Touches == null)
            {
                u.Target = null;
                journal.Add(NowUs, "stop", u.Actor.Vehicle, u.Motion.Reached ? "Цель достигнута" : "Препятствие");
            }
        }
    }

    private void ResolveSupport()
    {
        var obstacles = Obstacles();
        foreach (var u in units)
            if (u.Build.Launch != null)
                Launches.Resolve(u, units, Terrain, obstacles, journal, NowUs);
        Contacts.Refresh(units, Terrain, obstacles);
    }
}
