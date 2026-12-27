namespace Nrtk;

public sealed record AgentSettings(FlightOrder? Flight, double CruiseAltitudeM, Transform3? FieldTarget, Briefing? Briefing);
public sealed partial record ActorView { public AgentSettings? Settings { get; init; } }
public sealed partial class Knowledge { private readonly AgentSettings? settings; }
public sealed partial record Telemetry { public Point? Guidance { get; init; } }

// The same stateless program instance may serve several actors. All memory travels in the call.
public sealed class ReferenceProgram : IActorProgram
{
    private sealed record Attempt(Request Request, long Assignment, long SampleUs, long SentUs);
    private sealed record Memory(Attempt? Last = null);

    public static void Validate(ProgramSpec spec, string? memory)
    {
        if (spec != ProgramSpec.Reference || memory == null)
            throw new InvalidDataException("Неизвестная контрольная программа или отсутствует её память.");
        if (Scenario.Read<Memory>(memory).Last is { } last &&
            (last.Assignment <= 0 || last.SampleUs < 0 || last.SampleUs > last.SentUs))
            throw new InvalidDataException("Неверный номер назначения или время последней команды.");
    }

    public ValueTask<ProgramReply> DecideAsync(ProgramCall call, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var view = call.Input;
        var assignment = view.Assignment!;
        var intent = new ReferenceIntent(view.Brief, assignment.Destination);
        if (intent.Wait) return new(new ProgramReply([], "Ожидание по инструкции", call.Memory));

        var before = call.Memory == "{}" ? new Memory() : Scenario.Read<Memory>(call.Memory!);
        var memory = before;
        List<ActorAction> actions = [];
        string reason = view.Brief.Role is ActorRole.Operator or ActorRole.Onboard
            ? Operate(view, assignment, intent, actions, ref memory)
            : "Нет действия";
        return new(new ProgramReply([.. actions], reason, before == memory ? call.Memory : Scenario.Write(memory)));
    }

    private static string Operate(ActorView view, AssignedTask assignment, ReferenceIntent intent,
        List<ActorAction> actions, ref Memory memory)
    {
        string vehicle = assignment.Vehicle;
        FunctionAssignment? Control(FunctionKind kind) => view.Controls.FirstOrDefault(c =>
            c.Vehicle == vehicle && c.Function == kind && c.Actor == view.Actor &&
            view.Permissions.Any(p => p.Allowed && p.Key.Actor == view.Actor && p.Key.Kind == PermissionKind.Candidate &&
                p.Key.Endpoint == vehicle && p.Key.Function == kind));

        var settings = view.Settings!;
        var profile = new ActorProfile(assignment.Side, view.Actor, vehicle, intent.Destination,
            Control(FunctionKind.Drive) != null, intent.UsePayload && Control(FunctionKind.Payload) != null,
            assignment.MaxAgeUs, assignment.Local)
        {
            CanManageNodes = Control(FunctionKind.Controller) != null, Briefing = settings.Briefing,
            Flight = settings.Flight, CruiseAltitudeM = settings.CruiseAltitudeM,
            FieldTarget = settings.FieldTarget
        };
        var decision = Operators.Decide(profile, view);
        if (decision.Briefing is { } note)
        {
            actions.Add(new() { Send = new(note.Address, note.Text, Confirm: true) });
            if (note.Scope != null)
                actions.Add(new() { Edit = new(note.Scope, vehicle, 0, profile.Destination, note.Text, view.NowUs, 0) });
        }
        if (decision.Request is not { } request)
            return decision.Briefing == null ? decision.Reason : "Начальное донесение";
        long stamp = Control(request.Function)!.Number;
        var self = view.Self!;
        if (request.Flight is { Launch: LaunchAction.None } plan && self.Flight is { } status &&
            self.Guidance == request.Target && status.Mode == plan.Mode && status.Speed == plan.Speed &&
            status.Climb == plan.Climb)
            return "Полёт по принятому маршруту";
        // Do not keep reissuing an unchanged route while the outgoing command or telemetry is in transit.
        // A new assignment, destination, flight correction or observation can change the next action.
        bool adjust = request.Flight is { Launch: LaunchAction.None };
        bool observed = request.Function == FunctionKind.Payload && settings.FieldTarget == null;
        if (memory.Last is { } last && last.Assignment == stamp && last.Request == request &&
            (self.SampleUs == last.SampleUs || !adjust && !observed && view.NowUs - last.SentUs < assignment.MaxAgeUs))
            return "Ожидание результата команды";
        memory = memory with { Last = new(request, stamp, self.SampleUs, view.NowUs) };
        actions.Add(new() { Vehicle = vehicle, Command = request });
        return decision.Reason;
    }
}
