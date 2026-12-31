using System.Text.Json.Serialization;

namespace Nrtk;

public sealed record AgentSettings(FlightOrder? Flight, double CruiseAltitudeM, Transform3? FieldTarget, Briefing? Briefing);
public sealed partial record ActorView
{
    public AgentSettings? Settings { get; init; }

    // A temporary view for the selected machine. The journal keeps the original frozen input.
    internal ActorView ForVehicle(string vehicle)
    {
        if (vehicle == Assignment?.Vehicle) return this;
        var peer = Peers.FirstOrDefault(p => p.State.Vehicle == vehicle);
        var stream = Streams.FirstOrDefault(s => s.Slice.Source == vehicle);
        return this with
        {
            Self = peer?.State, SelfReceivedUs = peer?.ReceivedUs,
            Contact = stream?.LastContact, ContactReceivedUs = stream?.ContactReceivedUs,
            Observations = stream == null ? [] : [.. stream.Slice.Observations]
        };
    }
}
public sealed partial class Knowledge { private readonly AgentSettings? settings; }
public sealed partial record Telemetry { public Point? Guidance { get; init; } }

// The same stateless program instance may serve several actors. All memory travels in the call.
public sealed partial class ReferenceProgram : IActorProgram
{
    private sealed record Attempt(Request Request, long Assignment, long SampleUs, long SentUs);
    private sealed record PayloadAttempt(string Vehicle, string Part, long Assignment, long SentUs, long? AcceptedUs = null)
    {
        public PayloadAttempt? Observe(ActorView view)
        {
            if (!view.Controls.Any(c => c.Vehicle == Vehicle && c.Function == FunctionKind.Payload &&
                c.Number == Assignment && c.Actor == view.Actor)) return null;
            var state = view.Self?.Vehicle == Vehicle ? view.Self :
                view.Peers.FirstOrDefault(p => p.State.Vehicle == Vehicle)?.State;
            // The command can leave only after the decision on this frozen input.
            if (AcceptedUs == null && state?.LastResult is { } result && result.Part == Part &&
                result.AtUs > SentUs && result.AtUs - SentUs >= view.DecisionIntervalUs)
                return result.Accepted ? this with { AcceptedUs = result.AtUs } : null;
            if (AcceptedUs != null)
                return state?.Devices.Any(d => d.Part == Part && d.BusyUntilUs > view.NowUs) == true ? this : null;
            return view.NowUs - SentUs < view.Assignment!.MaxAgeUs ? this : null;
        }
    }

    private sealed record Delegation(string Recipient, string Id, Point Destination, string? Origin);
    private sealed record Report(string Address, Contact Contact);
    private sealed record Memory(Attempt? Last = null, Delegation? Delegated = null, Handover? Change = null,
        Report? Sent = null, string? Requested = null, int Read = 0, long? QueryUs = null,
        Dictionary<string, Attempt>? Peers = null, Dictionary<string, long>? Issued = null,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] PayloadAttempt[]? Payloads = null,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] PositionMemory? Position = null,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] WaypointMemory? Waypoints = null,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] MissionMemory? Mission = null,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] OperatorMemory? Operator = null)
    {
        public Memory WithLast(string vehicle, bool primary, Attempt? attempt)
        {
            if (primary) return this with { Last = attempt };
            var peers = new Dictionary<string, Attempt>(Peers ?? []);
            if (attempt == null) peers.Remove(vehicle);
            else peers[vehicle] = attempt;
            return this with { Peers = peers };
        }
    }

    public static void Validate(ProgramSpec spec, string? memory)
    {
        if (spec != ProgramSpec.Reference || memory == null)
            throw new InvalidDataException("Неизвестная контрольная программа или отсутствует её память.");
        var state = Scenario.Read<Memory>(memory);
        static bool Invalid(Attempt a) => a.Assignment <= 0 || a.SampleUs < 0 || a.SampleUs > a.SentUs;
        if (state.Operator is { } operators && !operators.Valid || state.Mission is { } mission && !mission.Valid ||
            state.Waypoints is { } waypoints && !waypoints.Valid ||
            state.Position is { } position && !position.Valid ||
            state.Read < 0 || state.QueryUs < 0 || state.Last is { } last && Invalid(last) ||
            state.Payloads?.Any(p => p == null || string.IsNullOrWhiteSpace(p.Vehicle) || string.IsNullOrWhiteSpace(p.Part) ||
                p.Assignment <= 0 || p.SentUs < 0 || p.AcceptedUs <= p.SentUs) == true ||
            state.Issued?.Any(p => string.IsNullOrWhiteSpace(p.Key) || p.Value <= 0) == true ||
            state.Peers?.Any(p => string.IsNullOrWhiteSpace(p.Key) || p.Value == null || Invalid(p.Value)) == true)
            throw new InvalidDataException("Повреждена память о сообщениях или последней команде.");
    }

    public ValueTask<ProgramReply> DecideAsync(ProgramCall call, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var view = call.Input;
        if (view.TypedOrdersOnly) return new(DecideOperatorPrograms(call));
        var assignment = view.Assignment!;
        var intent = new ReferenceIntent(view, assignment);

        var before = call.Memory == "{}" ? new Memory() : Scenario.Read<Memory>(call.Memory!);
        var memory = before;
        // A receipt can be replaced by the next device's result, even during a route change.
        if (memory.Payloads is { } payloads)
        {
            var updated = payloads.Select(p => p.Observe(view)).OfType<PayloadAttempt>().ToArray();
            if (!updated.SequenceEqual(payloads))
                memory = memory with { Payloads = updated.Length == 0 ? null : updated };
        }
        if (intent.Change == null && memory.Change != null) memory = memory with { Change = null };
        if (intent.Supply == null && memory.Requested != null) memory = memory with { Requested = null };
        List<ActorAction> actions = [];
        string? operation = null, report = null, reason = null;
        if (!intent.Wait)
        {
            string? mission = PrepareMission(view, intent, ref memory);
            string? route = PrepareWaypoints(view, intent, ref memory);
            string? position = PrepareElimination(view, intent, ref memory) ?? route ?? mission ??
                PreparePosition(view, intent, ref memory);
            if (view.Brief.Role is ActorRole.Operator or ActorRole.Onboard)
            {
                operation = Operate(view, assignment, intent, actions, ref memory);
                if (position != null) operation = $"{position} · {operation}";
            }
            string? relay = RelayPosition(view, intent, actions, ref memory);
            if (relay != null) operation = operation == null ? relay : $"{operation} · {relay}";
            if (view.Brief.Role == ActorRole.Supply)
                reason = Respond(view, actions, ref memory);
            if (intent.Change != null)
                reason = Transfer(view, intent, actions, ref memory);
            if (intent.ReportTo != null || view.Brief.Role == ActorRole.Observer)
            {
                report = Observe(view, intent, actions, ref memory);
                if (operation == null) reason = report ?? reason;
            }
            if (intent.Supply is { } to && to != memory.Requested && CanSend(view, to))
            {
                actions.Add(new() { Send = new(to, SupplyRequest, Confirm: true) });
                memory = memory with { Requested = to };
                reason = "Запрос снабжения";
            }
        }
        if (view.Brief.Role is ActorRole.Commander or ActorRole.Leader || intent.DelegateTo != null ||
            memory.Delegated != null)
            reason = Delegate(view, intent, actions, ref memory) ?? reason;
        // A report can fail even while the same decision requests movement.
        if (operation != null && report != null)
            reason = $"{operation} · {report}" + (reason == null ? "" : $" · {reason}");
        reason ??= operation ?? (intent.Wait ? "Ожидание по инструкции" : "Ожидание новых сведений");
        return new(new ProgramReply([.. actions], reason, before == memory ? call.Memory : Scenario.Write(memory)));
    }

    private static string Operate(ActorView view, AssignedTask assignment, ReferenceIntent intent,
        List<ActorAction> actions, ref Memory memory)
    {
        string vehicle = intent.Vehicle ?? assignment.Vehicle;
        bool primary = vehicle == assignment.Vehicle;
        view = view.ForVehicle(vehicle);
        FunctionAssignment? Control(FunctionKind kind) => view.Controls.FirstOrDefault(c =>
            c.Vehicle == vehicle && c.Function == kind && c.Actor == view.Actor &&
            Allowed(view, new(view.Actor, PermissionKind.Candidate, vehicle, kind)));

        var previous = primary ? memory.Last : memory.Peers?.GetValueOrDefault(vehicle);
        var payload = intent.UsePayload ? Control(FunctionKind.Payload) : null;
        var settings = view.Settings!;
        var profile = new ActorProfile(assignment.Side, view.Actor, vehicle, intent.Destination,
            intent.HasRoute && Control(FunctionKind.Drive) != null, payload != null,
            assignment.MaxAgeUs, primary && assignment.Local)
        {
            CanManageNodes = Control(FunctionKind.Controller) != null, Briefing = settings.Briefing,
            Flight = primary ? settings.Flight : null, CruiseAltitudeM = settings.CruiseAltitudeM,
            FieldTarget = intent.Work ?? (primary ? settings.FieldTarget : null)
        };
        string? Part(Request request) => request.Part ??
            view.Self?.Devices.FirstOrDefault(d => d.Function == FunctionKind.Payload)?.Part;

        // Older saves kept just the last command, including an ordinary payload request.
        if (previous is { Request.Function: FunctionKind.Payload } && profile.FieldTarget == null &&
            Part(previous.Request) is { } oldPart)
        {
            var old = new PayloadAttempt(vehicle, oldPart, previous.Assignment, previous.SentUs).Observe(view);
            if (old != null) memory = memory with { Payloads = [.. memory.Payloads ?? [], old] };
            memory = memory.WithLast(vehicle, primary, null);
            previous = null;
        }
        var pending = memory.Payloads;
        bool Ready(DeviceStatus device)
        {
            var use = pending?.FirstOrDefault(p => p.Vehicle == vehicle && p.Part == device.Part);
            if (use == null) return device.BusyUntilUs <= view.NowUs;
            // Pace attempts by measured recovery, including when devices alternate.
            return use.AcceptedUs is long at && view.NowUs - use.SentUs >= device.BusyUntilUs - at;
        }
        var decision = Operators.Decide(profile, view, intent.UsePayload && intent.Work != null, intent.Device, intent.Ground,
            pending == null || profile.FieldTarget != null ? null : Ready,
            intent.PositionRoute && memory.Position?.Survey is { Returning: false });
        if (decision.Briefing is { } note)
        {
            actions.Add(new() { Send = new(note.Address, note.Text, Confirm: true) });
            if (note.Scope != null)
                actions.Add(new() { Edit = new(note.Scope, view.Actor, 0, profile.Destination, note.Text, view.NowUs, 0) });
        }
        if (decision.Request is not { } request)
            return decision.Briefing == null ? decision.Reason : "Начальное донесение";
        if (Control(request.Function) is not { } control) return "Нет назначения на эту функцию";
        long stamp = control.Number;
        var self = view.Self!;
        // A discrete instruction belongs to the revision that supplied it. Other edits and
        // later snapshots do not ask for another paid operation, even if a reply was lost.
        if (intent.Device != null || request.Ground is GroundOrder.Stop or GroundOrder.Off ||
            request.Function == FunctionKind.Payload && profile.FieldTarget != null && self.Devices.Any(d => d.WorkReachM > 0))
        {
            var (slot, revision) = intent.Order ?? ("site", 1L);
            if (memory.Issued?.GetValueOrDefault(slot) == revision) return "Запрос уже отправлен";
            memory = memory with { Issued = new(memory.Issued ?? []) { [slot] = revision } };
            // A stop breaks the previous route even if the next destination is identical.
            if (request.Ground != null) memory = memory.WithLast(vehicle, primary, null);
            actions.Add(new() { Vehicle = vehicle, Command = request });
            return decision.Reason;
        }
        if (request.Flight is { Launch: LaunchAction.None } plan && self.Flight is { } status &&
            self.Guidance == request.Target && status.Mode == plan.Mode && status.Speed == plan.Speed &&
            status.Climb == plan.Climb)
            return "Полёт по принятому маршруту";
        // Do not keep reissuing an unchanged route while the outgoing command or telemetry is in transit.
        // A new assignment, destination, flight correction or observation can change the next action.
        bool adjust = request.Flight is { Launch: LaunchAction.None };
        bool observed = request.Function == FunctionKind.Payload && profile.FieldTarget == null;
        if (previous is { } last && last.Assignment == stamp && last.Request == request &&
            (self.SampleUs == last.SampleUs || !adjust && !observed && view.NowUs - last.SentUs < assignment.MaxAgeUs))
            return "Ожидание результата команды";
        if (observed && Part(request) is { } part)
            memory = memory with { Payloads = [.. (pending ?? []).Where(p => p.Vehicle != vehicle || p.Part != part),
                new(vehicle, part, stamp, view.NowUs)] };
        else memory = memory.WithLast(vehicle, primary, new(request, stamp, self.SampleUs, view.NowUs));
        actions.Add(new() { Vehicle = vehicle, Command = request });
        return decision.Reason;
    }
}
