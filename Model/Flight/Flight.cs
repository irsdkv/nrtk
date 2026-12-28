namespace Nrtk;

internal static partial class Flight
{
    private static double Lift(BattleUnit u) => (u.Mass + u.MountedKg) * 9.81 / u.Build.Flight!.UpEfficiency;

    public static (double Climb, double Draw) Ascend(BattleUnit u, AirMode mode, double speed, double climb, double watts)
    {
        var actual = u.Build.Flight!.Band(mode).Limit(u.Load, speed, climb, watts, Lift(u));
        return (actual.Climb, actual.Draw);
    }

    // A limit on an established flight must never manufacture missing launch velocity.
    public static bool CanEnter(BattleUnit u, AirMode mode, Transform3 velocity)
    {
        if (u.Build.Flight is not { } profile || !profile.Supports(mode) || !velocity.Finite() ||
            !u.Payload.Operational(u.Design.Root.Id) || u.Z > profile.CeilingM)
            return false;
        var band = profile.Band(mode);
        double q = u.Load, speed = Speed(velocity);
        if (speed < band.Min(q) - 1e-9 || speed > band.Fast.Speed.At(q) + 1e-9 ||
            velocity.Z < -band.DownMps || velocity.Z > band.UpMps)
            return false;
        if (mode == AirMode.Wing)
        {
            var (sin, cos) = Math.SinCos(u.Position.Yaw);
            if (velocity.X * cos + velocity.Y * sin <= 0 || Math.Abs(velocity.X * sin - velocity.Y * cos) > 1e-8)
                return false;
        }
        return true;
    }

    public static void Enter(BattleUnit u, AirMode mode, Transform3 velocity, Point target, double climb, bool passive = false)
    {
        u.Interrupted = null;
        u.Flight = new(mode, target, new(mode, Speed(velocity), climb), passive);
    }

    public static (Trajectory Path, double Watts) Propose(BattleUnit u, Terrain terrain, long elapsedUs)
    {
        var state = u.Flight!;
        var profile = u.Build.Flight!;
        double q = u.Load;
        if (state.Rolling)
            return (SurfaceRun.Propose(terrain, u.Position, Speed(u.Velocity), -profile.RollMps2.At(q), elapsedUs), 0);

        bool controlled = !state.Passive && u.Controlled(FunctionKind.Drive, u.Power);
        double watts = controlled ? u.Power.DriveWatts : 0;
        if (state.Progress is double progress)
            return Transition(u, state, progress, watts, elapsedUs);

        var band = profile.Band(state.Mode);
        var start = u.Position;
        var target = state.Target;
        double remaining = u.Pose.Position.DistanceTo(target);
        bool hover = state.Mode == AirMode.Hover;
        double request = hover && remaining < 1e-8 ? 0 : state.Order.Speed;
        double climb = start.Z >= profile.CeilingM ? Math.Min(0, state.Order.Climb) : state.Order.Climb;
        var (speed, vertical, draw) = band.Limit(q, request, climb, watts, Lift(u));
        if (hover && speed > 0) elapsedUs = Until(elapsedUs, remaining / speed);
        if (vertical > 0) elapsedUs = Until(elapsedUs, (profile.CeilingM - start.Z) / vertical);
        double seconds = elapsedUs / 1e6;
        double bearing = remaining < 1e-8 ? start.Yaw : Math.Atan2(target.Y - start.Y, target.X - start.X);
        bool forced = watts < band.Reference.Watts.At(q);
        double turn = !controlled ? 0 : forced ? band.GlideRadPerSec : band.TurnRadPerSec;
        if (!hover && band.MinRadiusM > 0) turn = Math.Min(turn, speed / band.MinRadiusM);
        double angle = Math.Clamp(Math.IEEERemainder(bearing - start.Yaw, Math.Tau), -turn * seconds, turn * seconds);

        // The wing follows a circular arc. A hover craft can translate independently of yaw.
        double distance = hover ? Math.Min(remaining, speed * seconds) :
            speed * seconds * (angle == 0 ? 1 : Math.Sin(angle / 2) / (angle / 2));
        var (sin, cos) = Math.SinCos(hover ? bearing : start.Yaw + angle / 2);
        double z = start.Z + vertical * seconds;
        if (vertical > 0) z = Math.Min(z, profile.CeilingM);
        Transform3 end = new(start.X + distance * cos, start.Y + distance * sin, z, start.Yaw + angle);
        Transform3 Velocity(double heading) => new(speed * Math.Cos(heading), speed * Math.Sin(heading), vertical, angle / seconds);
        return (new(start, end, Velocity(hover ? bearing : start.Yaw), Velocity(hover ? bearing : end.Yaw), elapsedUs), draw);
    }

    private static long Until(long intervalUs, double seconds) => seconds >= intervalUs / 1e6 ? intervalUs :
        Math.Max(1, (long)Math.Ceiling(seconds * 1e6 - 1e-6));

    private static (Trajectory Path, double Watts) Transition(BattleUnit u, FlightState state, double progress,
        double watts, long elapsedUs)
    {
        var profile = u.Build.Flight!;
        var change = profile.ChangeTo(state.Order.Mode)!;
        double q = u.Load, hold = change.SupportWatts.At(q), energy = change.Joules.At(q);
        double rate = Math.Min(1 / change.Seconds.At(q), Math.Max(0, watts - hold) / energy);
        double vertical = -change.SinkMps.At(q) * Math.Max(0, 1 - watts / hold);
        if (rate > 0) elapsedUs = Until(elapsedUs, (1 - progress) / rate);
        double seconds = elapsedUs / 1e6;
        u.NextProgress = Math.Min(1, progress + rate * seconds);
        if (1 - u.NextProgress < 1e-12) u.NextProgress = 1;
        double targetSpeed = profile.Band(state.Order.Mode).Reference.Speed.At(q);
        var start = u.Position;
        var (sin, cos) = Math.SinCos(start.Yaw);
        Transform3 Velocity(double x)
        {
            double speed = state.StartSpeed + x * (targetSpeed - state.StartSpeed);
            return new(speed * cos, speed * sin, vertical);
        }
        var before = Velocity(progress);
        var after = Velocity(u.NextProgress);
        Transform3 end = new(start.X + (before.X + after.X) * seconds / 2,
            start.Y + (before.Y + after.Y) * seconds / 2, start.Z + vertical * seconds, start.Yaw);
        return (new(start, end, before, after, elapsedUs), Math.Min(watts, hold + energy * rate));
    }

    // Only called for a committed, uninterrupted span after joint contact resolution.
    public static string? Advance(BattleUnit u, Terrain terrain)
    {
        if (u.Flight is { Rolling: true } roll && Speed(u.Velocity) == 0)
        {
            var p = u.Pose.Position;
            var slope = terrain.SlopeAt(p);
            if (terrain.SurfaceAt(p) is not (SurfaceKind.Road or SurfaceKind.Soil) ||
                double.Hypot(slope.X, slope.Y) > u.Build.Flight!.MaxGrade)
            {
                u.Flight = null;
                return "Пробег завершён на непригодной поверхности";
            }
            u.Flight = roll with { Rolling = false, Landed = true };
            return "Посадочный пробег завершён";
        }
        if (u.Flight is not { Progress: not null } state) return null;
        if (u.NextProgress < 1)
        {
            u.Flight = state with { Progress = u.NextProgress };
            return null;
        }
        u.Flight = new(state.Order.Mode, state.Target, state.Order);
        return state.Order.Mode == AirMode.Wing ? "Самолётный режим" : "Режим с зависанием";
    }

    public static bool CanLand(BattleUnit u, Transform3 velocity, double slope, bool suitableSupport)
    {
        if (!suitableSupport || u.Flight is not { Airborne: true, Progress: null } state ||
            !u.Payload.Operational(u.Design.Root.Id) || slope > u.Build.Flight!.MaxGrade)
            return false;
        var band = u.Build.Flight.Band(state.Mode);
        double speed = Speed(velocity);
        return speed >= band.LandingMinMps && speed <= band.LandingMaxMps &&
            velocity.Z <= 0 && velocity.Z >= -band.LandingDownMps;
    }

    public static void Touchdown(BattleUnit u, Transform3 velocity)
    {
        bool roll = u.Flight!.Mode == AirMode.Wing && Speed(velocity) > 0;
        u.Flight = u.Flight with { Rolling = roll, Landed = !roll };
    }

    public static void Interrupt(BattleUnit u, double? progress = null)
    {
        if (u.Flight is { Progress: double completed } flight)
            u.Interrupted = new(flight.Mode, flight.Order.Mode, progress ?? completed);
        // Ordinary guidance survives a forced stop. A launch, landing roll or
        // unfinished conversion cannot supply a request to restart the aircraft.
        u.Flight = u.Flight is { Landed: false, Rolling: false, Passive: false, Progress: null } request
            ? request with { Suspended = true } : null;
    }

    internal static bool CanRecover(BattleUnit u, AirMode mode, PowerPlan power) =>
        CanEnter(u, mode, u.Velocity) && u.Controlled(FunctionKind.Drive, power) &&
        power.DriveWatts >= u.Build.Flight!.Band(mode).Reference.Watts.At(u.Load);

    // Only for a free, unsupported aircraft. Check the real velocity before
    // applying the flight band, which would otherwise manufacture wing speed.
    public static bool Recover(BattleUnit u)
    {
        if (u.Build.Flight == null || u.Interrupted != null) return false;
        if (u.Flight is { Suspended: true } request)
        {
            // A retained wing order can continue without thrust under the
            // forced-descent law. Hover must first be able to hold altitude.
            bool allowed = request.Mode == AirMode.Wing ? CanEnter(u, request.Mode, u.Velocity)
                : CanRecover(u, request.Mode, u.Allocate());
            if (!allowed) return false;
            u.Flight = request with { Suspended = false };
            return true;
        }
        if (!CanEnter(u, AirMode.Wing, u.Velocity)) return false;
        Enter(u, AirMode.Wing, u.Velocity, u.Pose.Position, 0, passive: true);
        return true;
    }
}
