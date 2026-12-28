namespace Nrtk;

internal static partial class Launches
{
    public static void Validate(BattleUnit[] units, Terrain terrain)
    {
        foreach (var u in units)
        {
            var state = u.Launch;
            if (!double.IsFinite(state.Distance + state.Speed) || state.Distance < 0 || state.Speed < 0 ||
                state.Action == LaunchAction.Vertical && state.Speed != 0 ||
                state.Order is { } order && (Check(u.Build, order) != null || !terrain.Contains(state.Target) ||
                    state.Action is LaunchAction.Cancel or LaunchAction.None or LaunchAction.Release) ||
                state.Occupied && (u.Flight?.Airborne == true || u.Flight?.Rolling == true))
                throw new InvalidDataException("Повреждено состояние старта.");
            u.FeedCarrier = null;
            if (state.Mount is not { } mount)
            {
                if (state.Distance != 0 || state.Action == LaunchAction.Guide ||
                    state.Runway && u.Build.Launch?.Runway == null)
                    throw new InvalidDataException("Нет опоры или устройства для сохранённого старта.");
                continue;
            }

            var carrier = units.SingleOrDefault(c => c.Vehicle == mount.Carrier);
            if (carrier == null || carrier == u || carrier.Side != u.Side ||
                carrier.Launch.Mount != null || !mount.Offset.Finite() || !double.IsFinite(mount.LengthM) ||
                mount.Guide == null && (mount.LengthM != 0 || state.Distance != 0 || state.Speed != 0 ||
                    state.Action != LaunchAction.None || u.Build.Launch?.Release != true) ||
                mount.Guide != null && (carrier.Design.Owner(FunctionKind.Drive) == null ||
                    state.Distance >= mount.LengthM || u.Build.Launch?.Guide != true ||
                    state.Action is not (LaunchAction.None or LaunchAction.Guide)))
                throw new InvalidDataException("Проверьте крепление аппарата и способ отделения.");
            if (carrier.Build.Flight != null || mount.Cradle != null ||
                mount.Guide == null && carrier.Build.Design.HasLaunchCradle())
            {
                if (mount.Guide != null || carrier.Design.AirMounts(carrier.Vehicle)
                        .SingleOrDefault(s => s.Cradle == mount.Cradle) is not { } socket ||
                    mount.Offset != socket.Offset || mount.MaxMassKg > socket.MaxMassKg || mount.MaxSizeM > socket.MaxSizeM)
                    throw new InvalidDataException("Выберите свободный узел отделения без направляющей и проверьте его пределы.");
            }
            mount.Guide?.Validate();
            var design = u.Design;
            if (!double.IsFinite(mount.MaxMassKg + mount.MaxSizeM) ||
                design.ReferenceKg + design.LoadKg > mount.MaxMassKg ||
                design.Parts.Where(p => design.OnBoard(p.Id)).Any(p =>
                {
                    var at = design.PoseOf(p.Id);
                    return 2 * double.Hypot(at.X, at.Y) + double.Hypot(p.Profile.LengthM, p.Profile.WidthM)
                        > mount.MaxSizeM || Math.Abs(at.Z) + p.Profile.HeightM / 2 > mount.MaxSizeM;
                }))
                throw new InvalidDataException("Аппарат превышает допустимую массу или габарит крепления.");
            var expected = carrier.Position.Then(mount.Offset).Then(new(state.Distance, 0, 0));
            if (!terrain.Contains(u.Pose.Position) || Math.Abs(u.Position.Z - expected.Z) > 1e-6 ||
                u.Pose.Position.DistanceTo(new(expected.X, expected.Y)) > 1e-6 ||
                Math.Abs(Math.IEEERemainder(u.Position.Yaw - expected.Yaw, Math.Tau)) > 1e-6)
                throw new InvalidDataException("Положение аппарата не соответствует креплению.");
        }
        foreach (var carrier in units)
        {
            carrier.Riders = units.Where(u => u.Launch.Mount?.Carrier == carrier.Vehicle).ToArray();
            if (carrier.Riders.Where(c => c.Launch.Mount!.Cradle != null)
                    .GroupBy(c => c.Launch.Mount!.Cradle).Any(group => group.Count() > 1))
                throw new InvalidDataException("Узел отделения уже занят другим аппаратом.");
            // Guide and controller draws share this order, including any re-proposal after contact.
            if (carrier.Riders.Length > 1)
                carrier.Riders = [.. carrier.Riders.OrderBy(r => r.Launch.Mount!.Priority)
                    .ThenBy(r => r.Vehicle, StringComparer.Ordinal)];
            if (carrier.Riders.Any(r => r.Launch.Mount!.Feed != null))
            {
                var occupied = new List<Connection>();
                foreach (var child in carrier.Riders)
                {
                    if (child.Launch.Mount!.Feed is not { } feed) continue;
                    if (!carrier.Build.Design.ControllerFeeds(child.Build.Design, occupied).Contains(feed))
                        throw new InvalidDataException($"Проверьте выход питания носителя и вход контроллера «{child.Vehicle}».");
                    occupied.Add(feed);
                    child.FeedCarrier = carrier;
                }
            }
            if (carrier.MountedKg + carrier.Design.LoadKg > carrier.Design.CapacityKg + 1e-9)
                throw new InvalidDataException("Превышена грузоподъёмность носителя.");
        }
    }

    public static string? Request(BattleUnit u, FlightOrder order, Point target, Terrain terrain, BattleUnit[] units)
    {
        var state = u.Launch;
        if (Check(u.Build, order) is { } problem) return problem;
        if (order.Launch == LaunchAction.Cancel)
        {
            if (state.Order == null) return "Нет активного старта";
            state.Order = null;
            state.Outcome = "Старт отменён";
            return null;
        }
        if (state.Order != null || u.Flight?.Airborne == true || u.Flight?.Rolling == true ||
            u.Contact.Falling || u.Mechanics.RequiresStop)
            return "Аппарат уже в движении или занят";
        if (order.Launch == LaunchAction.Guide && state.Mount?.Guide == null ||
            order.Launch == LaunchAction.Release && state.Mount == null ||
            order.Launch is LaunchAction.Runway or LaunchAction.Vertical && state.Mount != null)
            return "Крепление несовместимо со способом старта";
        if (order.Launch == LaunchAction.Release && state.Mount?.Guide != null)
            return state.Outcome = "Аппарат отделяется на выходе из направляющей";
        if (order.Launch == LaunchAction.Release && state.Mount is { Cradle: { } id } mount &&
            !units.Single(c => c.Vehicle == mount.Carrier).CradleReady(id))
            return state.Outcome = "Узел отделения недоступен";
        if (order.Launch == LaunchAction.Vertical && state.Speed > 0 ||
            order.Launch == LaunchAction.Runway && (!Contacts.OnGround(u, terrain) || !Runway(u, terrain)))
            return "Недопустимые условия отрыва от опоры";

        if (u.Flight is { Suspended: true }) u.Flight = null;
        state.Order = order;
        state.Target = target;
        state.Outcome = null;
        return null;
    }

    private static bool Runway(BattleUnit u, Terrain terrain)
    {
        var p = u.Pose.Position;
        var ahead = new Point(p.X + 1e-6 * Math.Cos(u.Pose.Heading), p.Y + 1e-6 * Math.Sin(u.Pose.Heading));
        if (!terrain.Contains(ahead) || terrain.SurfaceAt(ahead) is not (SurfaceKind.Road or SurfaceKind.Soil))
            return false;
        var slope = terrain.SlopeAt(ahead);
        return double.Hypot(slope.X, slope.Y) <= u.Build.Flight!.MaxGrade;
    }

    public static long ProposeRiders(BattleUnit carrier, long intervalUs, HashSet<BattleUnit>? held = null)
    {
        long limit = intervalUs;
        foreach (var u in carrier.Riders)
        {
            var state = u.Launch;
            if (state.Mount is not { } mount) continue;
            if (held?.Contains(u) == true)
            {
                u.Path = new(u.Position, u.Position, default, default, intervalUs);
                u.LaunchStep = (state.Distance, 0);
                continue;
            }
            double available = state.Action == LaunchAction.Guide && carrier.Controlled(FunctionKind.Drive, carrier.Power)
                ? Math.Max(0, carrier.Power.DriveWatts - carrier.Watts) : 0;
            var (draw, acceleration) = mount.Guide?.Drive(state.Speed, available) ?? (0, 0);
            carrier.Watts = Math.Min(carrier.Power.DriveWatts, carrier.Watts + draw);
            var span = RunSpan.Advance(state.Speed, acceleration, Math.Min(intervalUs, carrier.Path.IntervalUs),
                mount.Guide?.Limit ?? 0,
                mount.LengthM - state.Distance);
            double distance = span.Distance == mount.LengthM - state.Distance
                ? mount.LengthM : state.Distance + span.Distance;
            double fraction = (double)span.IntervalUs / carrier.Path.IntervalUs;
            var end = carrier.Path.At(fraction);
            var position = end.Then(mount.Offset).Then(new(distance, 0, 0));
            u.Path = new(u.Position, position,
                Inherit(carrier.Path.Start, carrier.Path.Before, u.Position, state.Speed),
                Inherit(end, carrier.Path.Velocity(fraction), position, span.Speed), span.IntervalUs);
            u.LaunchStep = (distance, span.Speed);
            limit = Math.Min(limit, span.IntervalUs);
        }
        return limit;
    }

    public static void Propose(BattleUnit u, Terrain terrain, long intervalUs)
    {
        var state = u.Launch;
        u.Watts = 0;
        u.LaunchStep = (state.Distance, state.Speed);
        double watts = state.Order != null && u.Controlled(FunctionKind.Drive, u.Power) ? u.Power.DriveWatts : 0;
        if (state.Order != null && TryLift(u, terrain, state.Order, watts, intervalUs)) return;
        if (state.Runway)
        {
            var run = u.Build.Launch!.Runway!;
            var (draw, acceleration) = run.Drive(state.Speed, watts);
            double min = u.Build.Flight!.MinSpeed(AirMode.Wing, u.Load);
            double limit = acceleration > 0 && state.Speed < min ? Math.Min(min, run.Limit) : run.Limit;
            u.Path = SurfaceRun.Propose(terrain, u.Position, state.Speed, acceleration, intervalUs, limit);
            double speed = double.Hypot(u.Path.After.X, u.Path.After.Y);
            u.LaunchStep = (0, Math.Abs(speed - limit) < 1e-10 ? limit : speed);
            u.Watts = draw;
        }
        else
        {
            // A stalled vertical request still pays for the available support power.
            u.Watts = Math.Min(watts, u.Build.Flight!.Hover!.Reference.Watts.At(u.Load));
            u.Path = new(u.Position, u.Position, default, default, intervalUs);
        }
    }

    private static bool TryLift(BattleUnit u, Terrain terrain, FlightOrder order, double watts, long intervalUs)
    {
        var start = u.Position;
        double ceiling = u.Build.Flight!.CeilingM;
        if (start.Z >= ceiling || !Flight.CanEnter(u, order.Mode, u.Velocity)) return false;
        double speed = u.Launch.Speed;
        var lift = Flight.Ascend(u, order.Mode, speed, order.Climb, watts);
        if (lift.Climb <= 0) return false;
        var (sin, cos) = Math.SinCos(start.Yaw);
        Transform3 velocity = new(speed * cos, speed * sin, lift.Climb);

        // Split at the first model microsecond clear of support. A later collision
        // must see the same flight state regardless of unrelated clock events.
        var slope = terrain.SlopeAt(u.Pose.Position);
        double rise = velocity.Z - slope.X * velocity.X - slope.Y * velocity.Y;
        if (rise <= 0) return false;
        double gap = Contacts.OnGround(u, terrain) ? start.Z - terrain.HeightAt(u.Pose.Position) : 0;
        double firstUs = Math.Floor((Contacts.Precision - gap) * 1e6 / rise) + 1;
        u.LiftUs = (long)Math.Clamp(firstUs, 1, intervalUs);
        double seconds = Math.Min(intervalUs / 1e6, (ceiling - start.Z) / lift.Climb);
        Transform3 end = new(start.X + velocity.X * seconds, start.Y + velocity.Y * seconds,
            Math.Min(ceiling, start.Z + lift.Climb * seconds), start.Yaw);
        u.Path = new(start, end, velocity, velocity, Math.Max(1, (long)Math.Ceiling(seconds * 1e6 - 1e-6)));
        u.Watts = lift.Draw;
        return true;
    }

    // Contact can shorten the displacement inside the final model microsecond.
    public static long SettleLift(BattleUnit u, long elapsed)
    {
        double climb = (u.Path.End.Z - u.Path.Start.Z) * 1e6 / elapsed;
        u.Watts = Flight.Ascend(u, u.Launch.Order!.Mode, u.Launch.Speed, climb, u.Watts).Draw;
        // Held contact cancels the departure boundary, not the hover demand.
        return climb > 0 ? u.LiftUs : elapsed;
    }

    private static Transform3 Inherit(Transform3 carrier, Transform3 motion, Transform3 at, double speed) =>
        new(motion.X - motion.Yaw * (at.Y - carrier.Y) + speed * Math.Cos(at.Yaw),
            motion.Y + motion.Yaw * (at.X - carrier.X) + speed * Math.Sin(at.Yaw), motion.Z, motion.Yaw);

    public static void Commit(BattleUnit u, Journal journal, long nowUs)
    {
        var state = u.Launch;
        (state.Distance, state.Speed) = u.LaunchStep;
        if (state.Mount is { Guide: not null } mount && state.Distance >= mount.LengthM)
            Release(u, journal, nowUs);
    }

    private static void Release(BattleUnit u, Journal journal, long nowUs)
    {
        var state = u.Launch;
        journal.Add(nowUs, "release", u.Vehicle, $"Снято крепление на {state.Mount!.Carrier}");
        state.Mount = null;
        state.Speed = 0;
    }

    public static void Resolve(BattleUnit u, BattleUnit[] units, Terrain terrain,
        IReadOnlyList<Obstacle> obstacles, Journal journal, long nowUs)
    {
        var state = u.Launch;
        var order = state.Order;
        if (state.Action == LaunchAction.Release) Release(u, journal, nowUs);
        // A cancelled run can still cross the rail end. Keep the travelled
        // distance until this post-contact decision even without a live order.
        if (state.Mount != null || order == null && state.Distance == 0) return;
        bool supported = Contacts.Supported(u, units, terrain, obstacles);
        bool takeoff = state.Action is LaunchAction.Vertical or LaunchAction.Runway;
        if (takeoff && supported && (!state.Runway || Runway(u, terrain))) return;
        var mode = order?.Mode ?? AirMode.Wing;
        var power = u.Allocate();
        double watts = order != null && u.Controlled(FunctionKind.Drive, power) ? power.DriveWatts : 0;
        bool allowed = !supported && (!takeoff || u.LiftUs > 0 && u.Path.End.Z > u.Path.Start.Z) &&
            Flight.CanEnter(u, mode, u.Velocity);

        if (allowed)
        {
            Flight.Enter(u, mode, u.Velocity, state.Target, order?.Climb ?? 0, passive: order == null);
            state.Outcome = watts >= u.Build.Flight!.Band(mode).Reference.Watts.At(u.Load)
                ? "Вход в полёт" : mode == AirMode.Wing ? "Планирование без поддержания высоты"
                : "Вынужденное снижение из-за нехватки мощности";
        }
        else
        {
            state.Outcome = supported ? "Аппарат на опоре" : "Условия входа в полёт не выполнены";
        }
        state.Order = null;
        state.Speed = state.Distance = 0;
        journal.Add(nowUs, "launch", u.Vehicle, state.Outcome);
    }
}
