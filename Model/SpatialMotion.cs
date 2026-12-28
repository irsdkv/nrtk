namespace Nrtk;

public sealed partial class Episode
{
    private void PlaceUnits()
    {
        foreach (var u in units)
        {
            if (u.Launch.Mount is not { } mount) continue;
            var carrier = units.SingleOrDefault(v => v.Vehicle == mount.Carrier)
                ?? throw new InvalidDataException($"Не найден носитель аппарата {u.Vehicle}.");
            u.Position = carrier.Position.Then(mount.Offset);
        }
        Launches.Validate(units, Terrain);
        foreach (var u in units)
            if (!CanPlace(u, u.Pose))
                throw new InvalidDataException($"Проверьте размещение машины «{u.Vehicle}» и её частей на старте.");
    }

    private bool CanPlace(BattleUnit u, Pose pose)
    {
        List<Obstacle> occupied = [.. OtherBodies(u)];
        foreach (var group in u.Mechanics.LooseGroups())
        {
            foreach (var body in group)
            {
                if (!Terrain.CanStand(body, occupied)) return false;
                double bottom = body.Bottom(Terrain);
                // A retained body may be on the lower side of a vertical lip.
                double floor = u.LeftLoose ? Terrain.ContactHeight(body.Center, bottom) : Terrain.HeightAt(body.Center);
                if (bottom < floor - 1e-9) return false;
            }
            occupied.AddRange(group);
        }
        return u.Launch.Mount == null
            ? GroundMotion.CanStand(pose, Terrain, u.Design, occupied)
            : u.Bodies().All(b => Terrain.CanStand(b, occupied) && b.Bottom(Terrain) >= Terrain.HeightAt(b.Center));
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
            if (u.Launch.Occupied)
            {
                if (u.Launch.Mount == null) Launches.Propose(u, units, Terrain, elapsed);
                continue;
            }
            double mounted = u.MountedKg;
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
                    u.Power.DriveWatts, elapsed, u.Design, obstacles, reverse: u.Ground == GroundOrder.Reverse,
                    extraLoadKg: mounted, supportZ: u.Z);
                u.Path = GroundMotion.Path(u.Position, u.Motion, Terrain);
                u.Watts = u.Motion.Watts;
            }
        }
        List<BattleUnit>? guides = null;
        foreach (var u in units)
        {
            if (u.Launch.Mount == null) continue;
            if (u.Launch.Action != LaunchAction.Guide) Launches.Propose(u, units, Terrain, elapsed);
            else (guides ??= []).Add(u);
        }
        if (guides != null)
            foreach (var u in guides.OrderBy(u => u.Launch.Mount!.Priority).ThenBy(u => u.Vehicle, StringComparer.Ordinal))
                Launches.Propose(u, units, Terrain, elapsed);

        long limit = elapsed;
        foreach (var u in units)
        {
            limit = Math.Min(limit, u.Path.IntervalUs);
            u.Actuator = u.Mechanics.RequiresStop && u.Path.Start == u.Path.End
                ? u.Mechanics.Propose(limit, u.Pose, u.Power.HasPower, obstacles) : null;
            if (u.Actuator != null) limit = Math.Min(limit, u.Actuator.Us);
        }
        if (limit < elapsed) return limit;
        limit = Contacts.Limit(units, Terrain, elapsed, obstacles);
        if (limit < elapsed) return limit;
        limit = LimitDrops(elapsed);
        if (limit < elapsed) return limit;
        // A held drive can charge faster than the original moving proposal.
        foreach (var u in units)
        {
            limit = Math.Min(limit, Contacts.Departure(u, Terrain));
            if (u.LiftUs > 0) limit = Math.Min(limit, Launches.SettleLift(u, elapsed));
            limit = u.Power.LimitInterval(limit, u.Watts);
        }
        return limit < elapsed ? limit : LimitHazards(elapsed);
    }

    private void ResolveMotion()
    {
        Contacts.Resolve(units, Terrain, NowUs, journal, Obstacles(), ObserveCollision);
        foreach (var u in units)
        {
            if (u.Contact.Blocked || u.Contact.Landed) continue;
            if (u.Flight != null && Flight.Advance(u, Terrain) is { } detail)
                journal.Add(NowUs, "flight", u.Vehicle, detail);
            if (u.Motion.Reached || u.Motion.Blocked && u.Contact.Touches == null)
            {
                u.Target = null;
                u.Ground = GroundOrder.Stop;
                journal.Add(NowUs, "stop", u.Vehicle, u.Motion.Reached ? "Цель достигнута" : "Препятствие");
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
