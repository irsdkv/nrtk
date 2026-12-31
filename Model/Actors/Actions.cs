using static System.FormattableString;

namespace Nrtk;

public sealed record MailSend(string Address, string Text, Contact? Forwarded = null, bool Confirm = false);

public sealed partial record ActorAction
{
    public Request? Command { get; init; }
    public string? Vehicle { get; init; }
    public MailSend? Send { get; init; }
    public BoardEdit? Edit { get; init; }
    public string? Read { get; init; }

    internal bool Single()
    {
        int count = (Command != null ? 1 : 0) + (Send != null ? 1 : 0) + (Edit != null ? 1 : 0) +
            (Read != null ? 1 : 0) + (PermissionChange != null ? 1 : 0) + (Handover != null ? 1 : 0) +
            (Task != null ? 1 : 0) + (Stock != null ? 1 : 0) + (StockQuery != null ? 1 : 0) +
            (OperatorOrder != null ? 1 : 0) + (OperatorProgress != null ? 1 : 0) +
            (Reparent != null ? 1 : 0) + (TransferVehicle != null ? 1 : 0) +
            (ReserveRequest != null ? 1 : 0) + (ReserveDecision != null ? 1 : 0) +
            (PlayerAcknowledgment != null ? 1 : 0) + (CommandNotifications != null ? 1 : 0) +
            (CommandDecisionCompleted != null ? 1 : 0) + (CommandReportRequest != null ? 1 : 0) +
            (ReserveAllocationChange != null ? 1 : 0) + (CloseDetachment != null ? 1 : 0);
        return count == 1 && (Vehicle == null || Command != null) &&
            (OperatorExecution == null || Command != null || Stock != null);
    }
}

public sealed partial class Episode
{
    private readonly ReferenceProgram reference = new();
    private readonly Dictionary<string, IActorProgram> programs = [];
    public DecisionCycle Cycle { get; }

    public bool NeedsProgram => !Finished && !TechnicallyStopped &&
        actors.Values.Any(a => CommandActorActive(a.Actor) && a.Program.External && !programs.ContainsKey(a.Actor));

    public bool StopForProgramFailure()
    {
        if (Finished || !Cycle.StopRecovery(NeedsProgram)) return false;
        TechnicallyStopped = true;
        journal.Add(NowUs, "technical-end", "Сеанс", "Бой прерван из-за сбоя программы");
        return true;
    }

    public bool UnverifiedOpponent => actors.Values.Any(a => CommandActorActive(a.Actor) && a.Program.External && Opponent(a) &&
        (a.OpponentFileSha256 is not { Length: 64 } digest || !digest.All(char.IsAsciiHexDigit)));

    private bool Opponent(ActorProfile actor) => PlayerSide != null && PlayerSide != actor.Side;

    public bool CanBind(string actor)
    {
        var profile = Actor(actor);
        if (Finished || TechnicallyStopped || !CommandActorActive(actor) || !profile.Program.External) return false;
        if (Opponent(profile) && (programs.ContainsKey(actor) || UnverifiedOpponent)) return false;
        return !Cycle.Opened || Cycle.TechnicalPause && Cycle.Status.Any(s => s.Id.Actor == actor && !s.Ready);
    }

    // A player may reapprove the original opponent after loading, never replace it.
    public void Bind(string actor, IActorProgram program)
    {
        ArgumentNullException.ThrowIfNull(program);
        var profile = Actor(actor);
        if (!CanBind(actor) || Opponent(profile) && profile.OpponentFileSha256 != program.FileSha256)
            throw new InvalidOperationException("Подключение этой программы недоступно.");
        programs[actor] = program;
    }

    private IActorProgram ResolveProgram(string actor) => !Actor(actor).Program.External ? reference :
        programs.TryGetValue(actor, out var program) ? program :
        throw new InvalidOperationException("Подключите программу актора.");

    private bool Ready(ActorProfile actor)
    {
        if (!CommandActorActive(actor.Actor)) return false;
        if (actor.Human && !staff.CanAct(actor.Actor)) return false;
        if (!actor.Local) return true;
        var unit = Unit(actor.Vehicle);
        return unit.Unavailable(FunctionKind.Controller, unit.Allocate()) == null;
    }

    private void ProgramFailed(ProgramCall call, string reason) =>
        journal.Add(NowUs, "program-error", call.Id.Actor, reason, input: call.Input,
            decision: new(call.Id.Cycle, call.Id.Attempt, call.Memory, null));

    private void Apply(DecisionResult[] group)
    {
        // Instructions received during thought invalidate only unsent intentions.
        // Recheck at the committed boundary before even local rights can change.
        group = [.. group.Select(result =>
        {
            var completion = result.Reply?.Actions.Select(a => a.CommandDecisionCompleted).OfType<CommandDecisionCompletion>().LastOrDefault();
            if (completion == null ||
                (completion.PlayerRevision == null || completion.PlayerRevision == PlayerMessageRevision(result.Call.Id.Actor)) &&
                (completion.MandatoryRevision == null || completion.MandatoryRevision == CommandMandatoryRevision(result.Call.Id.Actor)))
                return result;
            CompleteCommandDecision(result.Call.Id.Actor, completion.Attempt, false);
            Cycle.RejectAppliedReply(result.Call);
            return result with { Reply = new([], "Получены новые обязательные сведения; требуется пересмотр", result.Call.Memory) };
        })];
        // Only changes applied on board can affect the admission of this
        // group's commands. Remote orders keep their original queue order.
        HashSet<string>? recorded = null;
        foreach (var (call, reply) in group)
        {
            if (reply == null) continue;
            if (reply.Actions.Length > 0) staff.Attend(call.Id.Actor, action: true);
            foreach (var action in reply.Actions)
            {
                if (!LocalChange(call.Id.Actor, action)) continue;
                if ((recorded ??= []).Add(call.Id.Actor)) RecordDecision(call, reply, null);
                Dispatch(call.Input, action, null);
            }
        }

        foreach (var (call, reply) in group)
        {
            string actor = call.Id.Actor;
            var input = call.Input;
            if (reply != null) feedback[actor].Commit();
            var actions = reply?.Actions ?? [];
            // Reserve a command number only at dispatch. A local change in a
            // mixed reply can consume a number before the first command.
            bool early = recorded?.Contains(actor) == true;
            var command = !early && actions.Length > 0 ? Prepare(input, actions[0]) : null;
            if (!early) RecordDecision(call, reply, command);
            for (int i = 0; i < actions.Length; i++)
            {
                var action = actions[i];
                if (LocalChange(actor, action)) continue;
                if (early || i > 0)
                {
                    command = Prepare(input, action);
                    if (command != null)
                        journal.Add(NowUs, "command", actor, $"Команда №{Message.Number(command.Id)}",
                            command.Id, actor, request: command);
                }
                Dispatch(input, action, command);
            }
        }
    }

    private void RecordDecision(ProgramCall call, ProgramReply? reply, Command? command)
    {
        var input = call.Input;
        string actor = call.Id.Actor;
        var machine = command == null ? input : input.ForVehicle(command.Vehicle);
        string source = machine.Self is { } self ? $"{self.Vehicle} · снимок №{self.Sequence}" : "без снимка";
        if (machine.Contact is { } mark) source += Invariant($" · отметка {mark.SampleUs / 1e6:0.###} с");
        string number = command == null ? "" : $"№{Message.Number(command.Id)} ";
        string reason = reply == null ? "Не успел" : reply.Actions.Length == 0 ? $"Нет действия · {reply.Reason}" : reply.Reason;
        journal.Add(NowUs, "decision", actor, $"{number}{reason} · {source}",
            command?.Id, actor, input, command, new(call.Id.Cycle, call.Id.Attempt, call.Memory, reply));
    }

    private bool LocalChange(string actor, ActorAction action) =>
        (action.Handover is { } h && Local(actor, h.Vehicle) ||
         action.PermissionChange?.Key is { } k && (actor == k.Endpoint || Local(actor, k.Endpoint) ||
            SameStation(actor, k.Endpoint) ||
            actors.TryGetValue(k.Endpoint, out var receiver) && receiver.Local && Local(actor, receiver.Vehicle))) && action.Single();

    private Command? Prepare(ActorView input, ActorAction action)
    {
        if (action.Command is not { } request || !action.Single()) return null;
        if (!CurrentOperatorExecution(input.Actor, action)) return null;
        var actor = Actor(input.Actor);
        var vehicle = action.Vehicle ?? actor.Vehicle;
        if (!input.Controls.Any(f => f.Vehicle == vehicle && f.Function == request.Function) ||
            !Terrain.Contains(request.Target) || request.TargetZ is double z && !double.IsFinite(z)) return null;
        return Issue(actor, input, request, vehicle) with { OperatorExecution = action.OperatorExecution };
    }

    private void Dispatch(ActorView input, ActorAction action, Command? command)
    {
        string actor = input.Actor;
        string? problem = "Проверьте вид, адресата и параметры запроса";
        if (!CurrentOperatorExecution(actor, action)) problem = "Поручение изменено или отменено до выдачи команды";
        else if (!Ready(Actor(actor))) problem = "Исполнитель занят, отдыхает или недоступен";
        else if (action.Single())
        {
            if (command != null)
            {
                if (SendCommand(Unit(command.Vehicle), command) != null) return;
            }
            else if (action.Command is { Function: FunctionKind.Drive, Target: var point } && !Terrain.Contains(point))
            {
                string vehicle = action.Vehicle ?? Actor(actor).Vehicle;
                if (input.Controls.Any(f => f.Vehicle == vehicle && f.Function == FunctionKind.Drive && f.Actor == actor) &&
                    input.Permissions.Any(p => p.Allowed && p.Key == new PermissionKey(actor, PermissionKind.Candidate,
                        vehicle, FunctionKind.Drive)))
                    problem = Invariant($"Точка ({point.X}, {point.Y}) вне карты · X 0…{Terrain.Width}, Y 0…{Terrain.Height} м");
            }
            else if (action.Handover != null || action.PermissionChange?.Key != null)
            {
                if (controls.Send(input, action) != null) return;
            }
            else if (action.Task is { } order &&
                     (order.Operation != TaskOperation.Complete || input.Brief.Active(order.Id)))
            {
                problem = SendTask(actor, order);
                if (problem == null) return;
            }
            else if (action.OperatorOrder is { } typedOrder)
            {
                problem = SendOperatorOrder(actor, typedOrder);
                if (problem == null) return;
            }
            else if (action.OperatorProgress is { } progress)
            {
                ApplyOperatorProgress(actor, progress);
                return;
            }
            else if (action.Reparent is { } reparent)
            {
                problem = SendReparent(actor, reparent);
                if (problem == null) return;
            }
            else if (action.TransferVehicle is { } transfer)
            {
                problem = SendCommandVehicleTransfer(actor, transfer);
                if (problem == null) return;
            }
            else if (action.ReserveRequest is { } reinforcement)
            {
                problem = SendReinforcementRequest(actor, reinforcement);
                if (problem == null) return;
            }
            else if (action.ReserveDecision is { } reinforcementDecision)
            {
                problem = SendReinforcementDecision(actor, reinforcementDecision);
                if (problem == null) return;
            }
            else if (action.ReserveAllocationChange is { } reserveAllocation)
            {
                problem = SendCommandReserveAllocationChange(actor, reserveAllocation);
                if (problem == null) return;
            }
            else if (action.CloseDetachment is { } close)
            {
                problem = SendCommandDetachmentClose(actor, close);
                if (problem == null) return;
            }
            else if (action.CommandNotifications is { } notifications)
            {
                problem = ApplyCommandNotifications(actor, notifications);
                if (problem == null) return;
            }
            else if (action.CommandReportRequest is { } reportRequest)
            {
                problem = SendCommandReportRequest(actor, reportRequest);
                if (problem == null) return;
            }
            else if (action.CommandDecisionCompleted is { } completed)
            {
                if (CompleteCommandDecision(actor, completed.Attempt, completed.Success, completed.WakePositions)) return;
                problem = "Попытка решения закрыта";
            }
            else if (action.PlayerAcknowledgment is { } acknowledgment)
            {
                try
                {
                    AcknowledgePlayerMessages(actor, acknowledgment.ThroughRevision, acknowledgment.Response, acknowledgment.Blocked);
                    return;
                }
                catch (ArgumentException ex) { problem = ex.Message; }
                catch (InvalidOperationException ex) { problem = ex.Message; }
            }
            else if (action.StockQuery is { Warehouse: not null, Scope: not null } query &&
                input.Permissions.Any(p => p.Allowed && p.Key == new PermissionKey(actor,
                    PermissionKind.IssueStock, query.Warehouse, Scope: query.Scope)))
            {
                problem = SubmitStock(actor, query.Warehouse, query.Scope,
                    Query(input.Stock, query.Warehouse, query.Scope));
                if (problem == null) return;
            }
            else if (action.Stock is { } request)
            {
                problem = SendStock(actor, request, action.OperatorExecution);
                if (problem == null) return;
            }
            else if (action.Send is { } send)
            {
                if ((send.Forwarded == null || input.Knows(send.Forwarded)) &&
                    delivery.SendMail(actor, send.Address, send.Text, send.Forwarded, send.Confirm) != null) return;
            }
            else if (action.Edit is { Scope: not null } edit && edit.ObservedUs <= input.NowUs &&
                board.Edit(actor, edit, NowUs)) return;
            else if (action.Read != null && board.Read(actor, action.Read)) return;
        }
        journal.Add(NowUs, "action-refused", actor, problem, command?.Id, actor, task: action.Task);
    }
}
