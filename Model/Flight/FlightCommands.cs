using System.Text.Json.Serialization;

namespace Nrtk;

public sealed record InterruptedTransition(AirMode From, AirMode To, double Progress);
public sealed record FlightStatus(AirMode? Mode, double Speed, double Climb, double? Progress,
    bool Rolling, bool Landed, LaunchAction Active, string? Carrier, string? Outcome,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] InterruptedTransition? Interrupted = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool Falling = false,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool Passive = false);

public sealed partial record ActorProfile
{
    public FlightOrder? Flight { get; init; }
    public double CruiseAltitudeM { get; init; } = 5;
}

public sealed partial record Command { public FlightOrder? Flight { get; init; } }
public sealed partial record Request { public FlightOrder? Flight { get; init; } }
public sealed partial record Telemetry { public FlightStatus? Flight { get; init; } }
public sealed partial record Machine { public FlightStatus? Flight { get; init; } }

internal sealed partial class BattleUnit
{
    public FlightState? Flight;
    public InterruptedTransition? Interrupted;
    // A proposal may be shortened by another vehicle, a contact or a shared supply boundary.
    public double NextProgress;
}

internal sealed record FlightState(AirMode Mode, Point Target, FlightOrder Order, bool Passive = false,
    double? Progress = null, double StartSpeed = 0, bool Rolling = false, bool Landed = false,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool Suspended = false)
{
    [JsonIgnore] public bool Airborne => !Rolling && !Landed && !Suspended;
}

internal static partial class Flight
{
    private static double Speed(Transform3 velocity) => double.Hypot(velocity.X, velocity.Y);

    public static FlightStatus? Inspect(BattleUnit u) => u.Build.Flight == null ? null :
        new(u.Flight?.Airborne == true ? u.Flight.Mode : null, Speed(u.Velocity), u.Velocity.Z,
            u.Flight?.Progress, u.Flight?.Rolling == true, u.Flight?.Landed == true,
            u.Launch.Action, u.Launch.Mount?.Carrier, u.Launch.Outcome, u.Interrupted,
            u.Contact.Falling, u.Flight is { Airborne: true, Passive: true });

    private static FlightOrder Start(FlightOrder plan) =>
        plan.Launch == LaunchAction.Vertical ? plan with { Mode = AirMode.Hover, Speed = 0 } : plan;

    private static bool Valid(FlightProfile profile, FlightOrder order) =>
        profile.Supports(order.Mode) && double.IsFinite(order.Speed) && order.Speed >= 0 && double.IsFinite(order.Climb) &&
        (order.ReceiveMount == null || order.Launch == LaunchAction.Receive);

    public static void Validate(ActorProfile actor, Build build)
    {
        if (actor.Flight is not { } plan) return;
        if (build.Flight is not { } profile || !Valid(profile, plan) ||
            !double.IsFinite(actor.CruiseAltitudeM) || actor.CruiseAltitudeM > profile.CeilingM ||
            plan is { Launch: LaunchAction.Vertical, Mode: AirMode.Wing } && (profile.ToWing == null || profile.ToHover == null))
            throw new InvalidDataException("Проверьте режим полёта, высоту, скорость и переходы задания.");
        if (plan.Launch != LaunchAction.None && Launches.Check(build, Start(plan)) is { } reason)
            throw new InvalidDataException(reason);
    }

    public static void Validate(BattleUnit u)
    {
        if (u.Interrupted is { } stop && (u.Flight != null || stop.From == stop.To ||
            stop.Progress is not (>= 0 and <= 1) || u.Build.Flight is not { } aircraft ||
            !aircraft.Supports(stop.From) || !aircraft.Supports(stop.To) || aircraft.ChangeTo(stop.To) == null))
            throw new InvalidDataException("Недопустимое состояние прерванного перехода.");
        if (u.Flight is not { } state) return;
        if (u.Build.Flight is not { } profile || !profile.Supports(state.Mode) || !Valid(profile, state.Order) ||
            state.Order.Launch != LaunchAction.None || !double.IsFinite(state.Target.X) || !double.IsFinite(state.Target.Y) ||
            state.Suspended && (state.Rolling || state.Landed || state.Passive) ||
            state.Rolling && (state.Mode != AirMode.Wing || state.Landed || Speed(u.Velocity) == 0) ||
            (state.Progress != null) != (state.Order.Mode != state.Mode) ||
            state.Progress is double x && (x is not (>= 0 and < 1) || !state.Airborne ||
                profile.ChangeTo(state.Order.Mode) == null || !double.IsFinite(state.StartSpeed) || state.StartSpeed < 0))
            throw new InvalidDataException("Недопустимое сохранённое состояние полёта.");
    }

    // Called only after identity and freshness checks. The operator has no terrain or world reference.
    public static Decision? Decide(ActorProfile actor, ActorView view, Decision? payload, bool survey = false)
    {
        var self = view.Self!;
        if (self.Flight is not { } status) return null;
        if (!actor.CanDrive || actor.Flight is not { } plan || status.Landed) return null;
        Decision Send(FlightOrder order, string reason) =>
            new(new Request(FunctionKind.Drive, actor.Destination) { Flight = order }, reason);
        if (plan.Launch == LaunchAction.Cancel)
            return status.Active != LaunchAction.None ? Send(plan, "Отмена старта") : new(null, "Нет активного старта");
        if (status.Active != LaunchAction.None || status.Rolling || status.Progress != null)
            return new(null, "Ожидание завершения манёвра");
        if (status.Mode == null)
        {
            if (plan.Launch == LaunchAction.None || status.Outcome != null)
                return new(null, "Нет задания на новый старт");
            return Send(Start(plan), "Запрос старта");
        }
        if (!self.NavigationAvailable || self.AltitudeM is not double altitude)
            return new(null, "Нет свежей оценки положения для полёта");

        double remaining = self.Pose.Position.DistanceTo(actor.Destination);
        bool vertical = plan.Launch == LaunchAction.Vertical;
        var mode = vertical && remaining <= 4 * plan.Speed ? AirMode.Hover : plan.Mode;
        double climb = Math.Clamp(actor.CruiseAltitudeM - altitude, -Math.Abs(plan.Climb), Math.Abs(plan.Climb));
        bool approach = mode == AirMode.Hover ? !survey && remaining <= 1 :
            !vertical && remaining <= plan.Speed * (Math.Max(0, altitude) + 2);
        double speed = mode == AirMode.Hover ? Math.Min(plan.Speed, remaining) : plan.Speed;
        // The accepted route keeps running while another function uses this decision.
        // The altitude controller requests one second of correction from the measured height.
        if (payload?.Request != null && !approach && mode == status.Mode && self.Guidance == actor.Destination &&
            Math.Abs(speed - status.Speed) < 1e-9 && Math.Abs(climb - status.Climb) <= self.ErrorM)
            return payload;
        return Send(new(mode, approach && mode == AirMode.Hover ? 0 : speed, approach ? -1 : climb),
            mode != status.Mode ? "Запрос смены режима полёта" : approach ? "Снижение к месту посадки" : "Полёт к цели");
    }

    public static ActionResult Admit(BattleUnit u, Command command, long nowUs)
    {
        ActionResult Reject(string reason) => new(command.Id, false, reason, nowUs);
        if (u.Build.Flight is not { } profile || command.Flight is not { Launch: LaunchAction.None } order ||
            !Valid(profile, order))
            return Reject("Нет допустимого полётного режима");
        var power = u.Allocate();
        if (u.Contact.Falling)
        {
            if (u.Interrupted != null || u.Flight is { } held && held.Mode != order.Mode ||
                !CanRecover(u, order.Mode, power))
                return Reject("Нет условий для восстановления полёта");
            u.Flight = new(order.Mode, command.Target, order);
            u.Contact = u.Contact with { Falling = false };
            return new(command.Id, true, "Управляемый полёт восстановлен", nowUs);
        }
        if (u.Flight is not { Airborne: true } flight) return Reject("Нет допустимого полётного режима");
        if (flight.Progress != null) return Reject("Переход уже выполняется");
        if (!u.Controlled(FunctionKind.Drive, power)) return Reject("Полётное управление недоступно");
        bool changing = order.Mode != flight.Mode;
        double speed = Speed(u.Velocity);
        if (changing)
        {
            if (profile.ChangeTo(order.Mode) is not { } change)
                return Reject("Переход не предусмотрен");
            if (power.DriveWatts <= change.SupportWatts.At(u.Load))
                return Reject("Недостаточно мощности для начала перехода");
            if (!CanEnter(u, flight.Mode, u.Velocity))
                return Reject("Скорость вне диапазона перехода");
        }
        u.Flight = new(flight.Mode, command.Target, order, Progress: changing ? 0 : null, StartSpeed: changing ? speed : 0);
        return new(command.Id, true, changing ? "Начат переход между режимами полёта" : "Полётная команда принята", nowUs);
    }
}
