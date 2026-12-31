namespace Nrtk;

public sealed partial class Episode
{
    private void PlaceUnits(bool draft)
    {
        foreach (var u in units)
        {
            if (u.Launch.Mount is not { } mount) continue;
            var carrier = units.SingleOrDefault(v => v.Vehicle == mount.Carrier)
                ?? throw new InvalidDataException($"Не найден носитель аппарата {u.Vehicle}.");
            u.Position = carrier.Position.Then(mount.Offset);
        }
        Launches.Validate(units, Terrain);
        // Only the author of a fresh draft sees the other participants' names.
        var owners = draft ? new Dictionary<Obstacle, string>(ReferenceEqualityComparer.Instance) : null;
        foreach (var u in units)
        {
            owners?.Clear();
            if (CanPlace(u, u.Pose, out var blocker, owners)) continue;
            string hint = owners == null ? " и её частей на старте." : ". " + PlacementHint(blocker, owners);
            throw new InvalidDataException($"Проверьте размещение машины «{u.Vehicle}»{hint}");
        }
    }

    private string PlacementHint(Obstacle? blocker, Dictionary<Obstacle, string> owners)
    {
        if (blocker == null) return "Выберите ровный участок вдали от края карты.";
        if (owners.TryGetValue(blocker, out var vehicle)) return $"Перенесите старт дальше от машины «{vehicle}».";
        var name = Terrain.Landmarks.FirstOrDefault(l => ReferenceEquals(l.Body, blocker))?.Id
            ?? Fields.ActiveSites.FirstOrDefault(s => ReferenceEquals(s.Body, blocker))?.Id;
        return name != null ? $"Перенесите старт дальше от препятствия «{name}»." : "Разнесите пересекающиеся части сборки.";
    }

    private bool CanPlace(BattleUnit u, Pose pose) => CanPlace(u, pose, out _);

    private bool CanPlace(BattleUnit u, Pose pose, out Obstacle? blocker, Dictionary<Obstacle, string>? owners = null)
    {
        blocker = null;
        var occupied = Occupied(u, owners);
        foreach (var group in u.Mechanics.LooseGroups())
        {
            foreach (var body in group)
            {
                if (!Terrain.CanStand(body, occupied, out blocker)) return false;
                double bottom = body.Bottom(Terrain);
                // A retained body may be on the lower side of a vertical lip.
                double floor = u.LeftLoose ? Terrain.ContactHeight(body.Center, bottom) : Terrain.HeightAt(body.Center);
                if (bottom < floor - 1e-9) return false;
            }
            occupied.AddRange(group);
        }
        if (u.Launch.Mount == null) return GroundMotion.CanStand(pose, Terrain, u.Design, occupied, out blocker);
        foreach (var body in u.Bodies())
        {
            if (Terrain.CanStand(body, occupied, out blocker) && body.Bottom(Terrain) >= Terrain.HeightAt(body.Center))
                continue;
            return false;
        }
        return true;
    }

    // Compute all trajectories before settling a single source. A guide can use
    // the carrier's remaining power only after the carrier has proposed its span.
    private long ProposeMotion(long elapsed, Obstacle[] obstacles, out bool driveBound,
        Dictionary<BattleUnit, Touch[]>? held = null, IReadOnlyDictionary<BattleUnit, Touch[]>? knownHeld = null)
    {
        driveBound = false;
        held?.Clear();
        foreach (var u in units)
        {
            u.Motion = default;
            u.Actuator = null;
            u.Watts = 0;
            u.LiftUs = 0;
            if (u.Launch.Occupied)
            {
                if (u.Launch.Mount == null) Launches.Propose(u, Terrain, elapsed);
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
        Contacts.HoldShortDrives(units, Terrain, elapsed, knownHeld);
        foreach (var carrier in units)
            if (carrier.Riders.Length != 0) Launches.ProposeRiders(carrier, elapsed);

        long limit = elapsed;
        foreach (var u in units)
        {
            if (u.Path.IntervalUs < limit)
            {
                limit = u.Path.IntervalUs;
                driveBound = Contacts.HoldableDrive(u) && u.Motion.IntervalUs == limit;
            }
            else if (u.Path.IntervalUs == limit && limit < elapsed)
                driveBound &= Contacts.HoldableDrive(u) && u.Motion.IntervalUs == limit;
            u.Actuator = u.Mechanics.RequiresStop && u.Path.Start == u.Path.End
                ? u.Mechanics.Propose(limit, u.Pose, u.Power.HasPower, obstacles) : null;
            if (u.Actuator != null && u.Actuator.Us <= limit)
            {
                limit = u.Actuator.Us;
                driveBound = false;
            }
        }
        if (limit < elapsed) return limit;
        limit = Contacts.Limit(units, Terrain, elapsed, obstacles, held);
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
