using System.Collections.Immutable;

namespace Nrtk;

public sealed partial class Episode
{
    private readonly List<OperatorTransmission> operatorSent = [];
    private readonly List<OperatorOrderRecord> operatorOrders = [];
    private readonly List<OperatorOrderReport> operatorReports = [];
    private readonly HashSet<string> preparedOperatorActors = [];
    // Bounded by the physical functions, independent of the order history.
    private readonly Dictionary<(string Vehicle,FunctionKind Function),OperatorControllerCursor> operatorControllerCursors = [];

    private void InitializeOperatorOrders(SavedBattle? saved)
    {
        if (saved?.OperatorOrders is not { } state) return;
        long restoredUs = saved.NowUs;
        foreach (var sent in state.Sent)
            if (!actors.ContainsKey(sent.Sender) || OperatorPrograms.Validate(sent.Packet.Order) != null ||
                !actors.ContainsKey(sent.Packet.Order.Recipient) || sent.Packet.Sequence < 1 || sent.SentUs > restoredUs)
                throw new InvalidDataException("Повреждена история отправки программ.");
        foreach (var order in state.Orders)
            if (!actors.ContainsKey(order.Sender) || !actors.ContainsKey(order.Order.Recipient) ||
                OperatorPrograms.Validate(order.Order) != null || order.Sequence < 1 || order.DeliveredUs > order.UpdatedUs ||
                order.UpdatedUs > restoredUs || order.StatusVersion < 1 || !Enum.IsDefined(order.Stage))
                throw new InvalidDataException("Повреждено состояние программ оператора.");
        foreach (var report in state.Reports)
            if (!actors.ContainsKey(report.Sender) || !actors.ContainsKey(report.Recipient) || report.Revision < 1 ||
                report.AtUs > restoredUs || report.ReceivedUs > restoredUs || report.StatusVersion < 1 || !Enum.IsDefined(report.Stage))
                throw new InvalidDataException("Повреждены подтверждения программ.");
        operatorSent.AddRange(state.Sent);
        operatorOrders.AddRange(state.Orders);
        operatorReports.AddRange(state.Reports);
        foreach (string actor in state.PreparedActors ?? [])
            if (!actors.ContainsKey(actor) || !preparedOperatorActors.Add(actor))
                throw new InvalidDataException("Повреждено состояние предстартовых поручений.");
        RestoreOperatorEscorts(state.Escorts,restoredUs);
        foreach (var cursor in state.ControllerCursors ?? [])
        {
            if (cursor == null) throw new InvalidDataException("Повреждён порядок принятых команд оператора.");
            int unitIndex = Array.FindIndex(roster,u => u.Vehicle == cursor.Vehicle);
            int slot = Array.FindIndex(Scenario.Actors,a => a.Actor == cursor.Actor)+1;
            if (unitIndex < 0 || saved.Units.Length != roster.Length || slot <= 0 ||
                !actors[cursor.Actor].TypedOrdersOnly || !FunctionProfile.Kinds.Contains(cursor.Function) ||
                cursor.Assignment < 1 || cursor.Assignment > saved.Units[unitIndex].Control.For(cursor.Function).Number ||
                cursor.Number < 1 || slot >= saved.Delivery.Sequences.Length || cursor.Number > saved.Delivery.Sequences[slot] ||
                cursor.IssuedUs < 0 || cursor.IssuedUs > restoredUs ||
                !operatorControllerCursors.TryAdd((cursor.Vehicle,cursor.Function),cursor))
                throw new InvalidDataException("Повреждён порядок принятых команд оператора.");
        }
    }

    private OperatorOrderState CaptureOperatorOrders() => new([.. operatorSent], [.. operatorOrders], [.. operatorReports], [.. preparedOperatorActors],
        operatorControllerCursors.Count == 0 ? null : [.. operatorControllerCursors.Values.OrderBy(c => c.Vehicle,StringComparer.Ordinal).ThenBy(c => c.Function)],
        operatorEscorts.Count == 0 ? null : [.. operatorEscorts.Values]);

    private string? OperatorControllerRejection(Command command)
    {
        if (command.OperatorExecution == null || !Actor(command.Actor).TypedOrdersOnly) return null;
        return operatorControllerCursors.TryGetValue((command.Vehicle,command.Function),out var previous) &&
            previous.Actor == command.Actor && previous.Assignment == command.Assignment &&
            Message.Number(command.Id) <= previous.Number
                ? "Команда заменена более поздней принятой командой этого назначения" : null;
    }

    private void RememberOperatorController(Command command)
    {
        if (command.OperatorExecution == null || !Actor(command.Actor).TypedOrdersOnly) return;
        operatorControllerCursors[(command.Vehicle,command.Function)] = new(command.Vehicle,command.Function,
            command.Actor,command.Assignment,Message.Number(command.Id),command.IssuedUs);
    }

    // Preparation stores intentions. Only the first model start sends them through the network.
    public void StartPreparedCommandActions(string actor,ActorAction[] actions)
    {
        if (!Scenario.CommandModel || !Scenario.CommandOrganizationPrepared || NowUs != 0 || Cycle.Opened || Finished || TechnicallyStopped)
            throw new InvalidOperationException("Предстартовые поручения выдаются только на первой границе запуска.");
        Actor(actor);
        if (!preparedOperatorActors.Add(actor)) return;
        var input = View(actor);
        journal.Add(NowUs,"command-prepared-start",actor,$"Предстартовых запросов: {actions.Length}",audience:actor);
        foreach (var action in actions) Dispatch(input,action,Prepare(input,action));
        SettleManualAction(actor,actions.Length > 0);
    }

    private ActorView ProjectOperatorOrders(ActorView view) => view with
    {
        TypedOrdersOnly = Actor(view.Actor).TypedOrdersOnly,
        OperatorEscorts = [.. operatorEscorts.Values.Where(k => k.Actor == view.Actor)],
        OperatorOrders = [.. operatorOrders.Where(o => o.Order.Recipient == view.Actor)
            .Select(o => o with { MessageId = Message.Number(o.MessageId) })],
        OperatorReports = [.. operatorReports.Where(o => o.Sender == view.Actor).Concat(delivery.OperatorConfirmations(view.Actor))
            .OrderBy(o => o.ReceivedUs).ThenBy(o => o.AtUs)],
        SentOperatorOrders = [.. operatorSent.Where(o => o.Sender == view.Actor)
            .Select(o => o with { MessageId = o.MessageId is long id ? Message.Number(id) : null })],
        OperatorEquipment = [.. view.TravelProfiles.Select(profile =>
        {
            var build = Unit(profile.Vehicle).Build;
            var design = build.Design;
            return new OperatorEquipment(profile.Vehicle,profile.Mobile,build.Flight,build.Launch,
                [.. build.Sensors.Select(s => build.SensorPart(s)!).Distinct()],
                [.. build.PayloadOptions().Select(p => p.Part).Distinct()],
                [.. design.Parts.Where(p => p.Profile.Joint != null || p.Parent != null && design.PortOf(p.Parent,p.Mount!).Releasable).Select(p => p.Id)],
                [.. design.Parts.Where(p => p.Cargo && design.OnBoard(p.Id)).Select(p => p.Id)],
                [.. design.Parts.Where(p => design.Towed(p.Id)).Select(p => p.Id)],build.RemoteNodes?.Parts ?? [])
                { CarrierMounts = [.. design.AirMounts(profile.Vehicle)] };
        })]
    };

    // Sender-side preview cannot inspect the recipient's terminal or the actual world.
    public OperatorOrderError? PreviewOperatorOrder(string sender, OperatorOrder order)
    {
        var problem = OperatorPrograms.Validate(order);
        if (problem != null) return problem;
        if (!actors.ContainsKey(sender)) return new("unknown_actor","sender","Неизвестный отправитель.","Используйте связанный сеанс.","help(issue)");
        var view = View(sender);
        if (!view.Addresses.Any(a => a.Address == order.Recipient && a.CanSend && !a.Group))
            return new("address_unavailable","recipient","Нет доступного личного адреса.","Проверьте communications.","help(issue)");
        if (!view.Permissions.Any(p => p.Allowed && p.Key == new PermissionKey(sender,PermissionKind.AssignTask,order.Recipient)))
            return new("authority_unknown","recipient","Нет известного права поручить работу.","Проверьте подчинение и доставку права.","help(issue)");
        if (order.Program is { } p && view.Map is { } map)
        {
            if (!view.OperatorEquipment.Any(e => e.Vehicle == p.Vehicle))
                return new("vehicle_unknown","program.vehicle","Нет разрешённых исходных сведений об этой машине.","Проверьте roster и capabilities.","help(capabilities)");
            var terrain = new Terrain(map.MapId);
            if (p.Destination is { } destination && !terrain.Contains(destination) ||
                p.Route.Any(point => !terrain.Contains(point)) || p.ReturnRoute.Any(point => !terrain.Contains(point)))
                return new("outside_map","route","Точка за границами известной карты.","Укажите точку внутри карты.","help(map)");
        }
        return null;
    }

    private string? SendOperatorOrder(string sender, OperatorOrder order)
    {
        if (PreviewOperatorOrder(sender,order) is { } error) return error.Message;
        var same = operatorSent.FirstOrDefault(s => s.Sender == sender && s.Packet.Order.Recipient == order.Recipient &&
            s.Packet.Order.Id == order.Id && s.Packet.Order.Revision == order.Revision);
        if (same != null && !SameOrder(same.Packet.Order,order)) return "Под тем же идентификатором и редакцией передано другое содержание";
        var packet = same?.Packet ?? new OperatorPacket(order,
            operatorSent.Where(s => s.Sender == sender).Select(s => s.Packet.Sequence).DefaultIfEmpty().Max() + 1,
            order.Program is { Kind: OperatorProgramKind.EscortFlag,TargetVehicle: { } target } ? KnownEscortFix(sender,target) : null);
        var sent = same ?? new OperatorTransmission(sender,packet,NowUs,null);
        // Install before Send: a local recipient may reply synchronously inside it.
        if (same == null)
            operatorSent.Add(sent);
        OperatorOrderReport? sending = operatorReports.Any(r => r.Sender == sender && r.Recipient == order.Recipient &&
            r.Id == order.Id && r.Revision == order.Revision && r.Stage == OperatorOrderStage.Sent) ? null :
            new(sender,order.Recipient,order.Id,order.Revision,packet.Sequence,
                OperatorOrderStage.Sent,NowUs,null,"Поручение отправлено",NowUs);
        if (sending != null) operatorReports.Add(sending);
        var mail = Scenario.Mail;
        long? id = delivery.Send(sender,order.Recipient,new() { OperatorOrder = packet },mail.MessageBytes,
            mail.LifetimeUs,confirm:true);
        if (id != null)
        {
            int at = operatorSent.IndexOf(sent);
            operatorSent[at] = sent with { MessageId = id };
        }
        else if (sending != null) operatorReports.Remove(sending);
        journal.Add(NowUs,"operator-order-sent",sender,
            $"{order.Id} · редакция {order.Revision} → {order.Recipient} · {(id == null ? "не отправлено" : "отправлено")}",id,sender);
        return id == null ? "Поручение не отправлено; результат у получателя неизвестен" : null;
    }

    private bool CurrentOperatorExecution(string actor,ActorAction action)
    {
        if (action.OperatorExecution is not { } execution) return true;
        var record = operatorOrders.FirstOrDefault(o => o.Order.Recipient == actor && o.Order.Id == execution.Id &&
            o.Order.Revision == execution.Revision && !OperatorPrograms.Terminal(o.Stage));
        if (record?.Order.Program is not { } program) return false;
        if (action.Command is { } command)
            return program.Vehicle == (action.Vehicle ?? Actor(actor).Vehicle) && OperatorPrograms.Functions(program).Contains(command.Function);
        return action.Stock != null && program.Stock == action.Stock;
    }

    private static bool SameOrder(OperatorOrder a, OperatorOrder b) => Scenario.Write(a) == Scenario.Write(b);

    private DeliveryResult ReceiveOperatorOrder(Message message,string recipient)
    {
        var packet = message.Body.OperatorOrder!;
        var order = packet.Order;
        if (order.Recipient != recipient || packet.Sequence < 1) return new();
        var same = operatorOrders.FirstOrDefault(o => o.Sender == message.Sender && o.Order.Recipient == recipient &&
            o.Order.Id == order.Id && o.Order.Revision == order.Revision);
        if (same != null)
        {
            if (!SameOrder(same.Order,order) || same.Sequence != packet.Sequence) SendOperatorReport(new(message.Sender,recipient,order.Id,order.Revision,packet.Sequence,
                OperatorOrderStage.Rejected,NowUs,NowUs,"Другое содержание под тем же идентификатором и редакцией"));
            return new();
        }
        journal.Add(NowUs,"operator-order-received",message.Sender,
            $"{order.Id} · редакция {order.Revision} → {recipient} · доставлено",message.Id,recipient);
        var previous = operatorOrders.Where(o => o.Order.Recipient == recipient && o.Order.Id == order.Id &&
            o.Stage != OperatorOrderStage.Rejected).MaxBy(o => o.Order.Revision);
        string? reason = OperatorPrograms.Validate(order)?.Message;
        reason ??= !Allowed(new(message.Sender,PermissionKind.AssignTask,recipient)) ? "Нет действующего права ставить задачи" :
            staff.Absent(recipient) ? "Исполнитель в резерве или в пути" :
            previous != null && previous.Sender != message.Sender && !Allowed(new(message.Sender,PermissionKind.AmendOthers,recipient))
                ? "Нет права менять чужое поручение" :
            previous != null && previous.Order.Revision >= order.Revision ? "Опоздавшая редакция поручения" :
            order.Operation == OperatorOrderOperation.Cancel && previous == null ? "Нет поручения для отмены" : null;
        if (reason == null && order.Program is { } program) reason = AdmitOperatorProgram(recipient,program,message.Sender);
        if (reason == null && order.Program is { Kind: OperatorProgramKind.EscortFlag,TargetVehicle: { } target } &&
            (target == order.Program.Vehicle || !ValidEscortFix(packet.EscortFix,message.Sender,target,message.CreatedUs) ||
                packet.EscortFix?.Carrying != true)) reason = "Нет полученного своего подтверждения выбранного носителя";
        var conflicts = reason == null && order.Program is { } candidate
            ? operatorOrders.Where(o => o.Order.Recipient == recipient && !OperatorPrograms.Terminal(o.Stage) &&
                o.Order.Program is { } active && active.Vehicle == candidate.Vehicle &&
                OperatorPrograms.Functions(active).Intersect(OperatorPrograms.Functions(candidate)).Any()).ToArray() : [];
        if (reason == null)
            foreach (var conflict in conflicts)
                if (conflict.Order.Id != order.Id && (conflict.Order.Priority > order.Priority ||
                    conflict.Order.Priority == order.Priority && conflict.Sender == message.Sender && conflict.Sequence > packet.Sequence))
                { reason = "Функция занята более приоритетным или более поздним поручением"; break; }
        var record = new OperatorOrderRecord(message.Sender,order,packet.Sequence,NowUs,
            reason != null ? OperatorOrderStage.Rejected : order.Operation == OperatorOrderOperation.Cancel
                ? OperatorOrderStage.Cancelled : OperatorOrderStage.Accepted,NowUs,reason ??
                    (order.Operation == OperatorOrderOperation.Cancel ? "Отмена поручения принята" : "Программа принята"),message.Id);
        if (reason == null)
        {
            foreach (var conflict in conflicts.Where(c => c != previous)) FinishOperatorOrder(conflict,OperatorOrderStage.Superseded,"Функция передана новому поручению");
            if (previous != null && !OperatorPrograms.Terminal(previous.Stage))
                FinishOperatorOrder(previous,order.Operation == OperatorOrderOperation.Cancel ? OperatorOrderStage.Cancelled :
                    OperatorOrderStage.Superseded,"Принята новая редакция поручения");
        }
        operatorOrders.Add(record);
        if (reason == null && order.Program?.Kind == OperatorProgramKind.EscortFlag && packet.EscortFix is { } fix)
            AcceptEscortFix(record,fix);
        JournalOperatorOrder(record);
        return new();
    }

    private string? AdmitOperatorProgram(string recipient,OperatorProgram program,string commander)
    {
        if (program.UntilUs is long until && NowUs >= until) return "Срок программы уже истёк";
        if (!machines.TryGetValue(program.Vehicle,out var unit) || unit.Side != Actor(recipient).Side)
            return "Машина недоступна адресату";
        foreach (var function in OperatorPrograms.Functions(program))
        {
            var grant = unit.Control.For(function);
            if (!grant.Active || grant.Actor != recipient || !Allowed(new(recipient,PermissionKind.Candidate,program.Vehicle,function)))
                return "Нет действующего назначения или допуска на функцию";
            if (!(program.Kind == OperatorProgramKind.FireMode && program.Fire == FireSelection.Forbidden) &&
                unit.Unavailable(function,unit.Allocate()) is { } problem) return problem;
        }
        if (program.Kind is OperatorProgramKind.Move or OperatorProgramKind.Patrol or OperatorProgramKind.HoldArea or
            OperatorProgramKind.Follow or OperatorProgramKind.CarryCargo or OperatorProgramKind.Tow or
            OperatorProgramKind.DeliverFlag or OperatorProgramKind.EscortFlag && unit.Build.Flight != null && program.Flight == null)
            return "Для воздушной платформы нужен явный профиль полёта";
        if (program.Kind == OperatorProgramKind.Stop && unit.Build.Flight is { Hover: null }) return "Этот самолёт не умеет зависать; задайте полёт или посадку";
        if (program.Kind is OperatorProgramKind.TakeOff or OperatorProgramKind.CarrierOperation &&
            Launches.Check(unit.Build,program.Flight!) is { } launchProblem) return launchProblem;
        if (program.Kind == OperatorProgramKind.CarrierOperation && program.Flight?.Launch is not (LaunchAction.Release or LaunchAction.Guide or LaunchAction.Receive))
            return "Нет совместимого профиля выпуска носимого аппарата";
        if (program.Flight is { } flight && (unit.Build.Flight is not { } aircraft || !aircraft.Supports(flight.Mode) ||
            program.AltitudeM > aircraft.CeilingM)) return "Нет совместимого режима или высоты полёта";
        if (program.Flight is { Launch: LaunchAction.Receive,ReceiveMount: { } receive } &&
            !roster.Any(carrier => carrier.Vehicle == receive.Carrier && carrier.Side == unit.Side &&
                carrier.Build.Design.AirMounts(carrier.Vehicle).Contains(receive)))
            return "Нет указанного исходного крепления приёма на своей машине";
        if (program.Kind is OperatorProgramKind.Observe or OperatorProgramKind.Configure &&
            !unit.Equipment.Cameras.Contains(program.Part!)) return "Нет указанного датчика";
        if (program.Kind == OperatorProgramKind.FireMode && program.Fire != FireSelection.Forbidden &&
            !unit.Equipment.Options.Any(option => option.Effect.Delivery.Mode == DeliveryMode.Timed &&
                (program.Part == null || option.Part == program.Part) &&
                (program.Load == null || option.Effect.Load.Name == program.Load) && unit.Design.Installed(option.Part)))
            return "Нет совместимого устройства и нагрузки для режима огня";
        if (program.Kind == OperatorProgramKind.UsePayload)
        {
            var options = unit.Devices(unit.Allocate()).Where(p => p.Function == FunctionKind.Payload && p.Part == program.Part &&
                (program.Load == null || p.Load == program.Load)).ToArray();
            if (options is not [var device]) return "Уточните устройство и единственную нагрузку";
            if (device.Problem != null) return device.Problem;
            if (device.Charges <= 0) return "Заряды нагрузки закончились";
            if (device.BusyUntilUs > NowUs) return "Устройство нагрузки занято";
        }
        if (program.Kind is OperatorProgramKind.CarryCargo or OperatorProgramKind.Tow)
        {
            var part = unit.Design.Parts.FirstOrDefault(p => p.Id == program.Part);
            if (part == null || (program.Kind == OperatorProgramKind.CarryCargo ? !unit.Design.OnBoard(part.Id) || !part.Cargo : !unit.Design.Towed(part.Id)))
                return "Нет совместимо присоединённого объекта";
        }
        if (program.Kind == OperatorProgramKind.Mechanism)
        {
            var mechanical = program.Mechanical!;
            var mechanism = unit.Mechanisms().FirstOrDefault(m => m.Part == mechanical.PartId);
            if (mechanism == null) return "Нет указанного механизма";
            if (mechanism.Active != null && mechanical.Action != MechanicalAction.Cancel) return "Механизм занят принятой операцией";
            if (mechanical.Action == MechanicalAction.Move && (mechanism.Joint is not { } joint ||
                mechanical.Target < joint.Min || mechanical.Target > joint.Max)) return "Нет допустимого хода механизма";
            if (mechanical.Action == MechanicalAction.Release && !mechanism.Releasable ||
                mechanical.Action == MechanicalAction.Place && !mechanism.CanPlace) return "Нет совместимой операции с креплением";
        }
        if (program.Kind == OperatorProgramKind.Relay && unit.Build.RemoteNodes?.Parts.Contains(program.Remote!.Part) != true)
            return "Нет совместимого выносного узла";
        if (program.Kind is OperatorProgramKind.DeliverFlag or OperatorProgramKind.EscortFlag &&
            (Scenario.Contest?.Kind != BattleKind.Flag || unit.Build.Flight != null)) return "Нет совместимой операции с флагом";
        if (program.Stock is { } stockOrder)
        {
            var item = Scenario.Stock.FirstOrDefault(i => i.Id == stockOrder.Item && i.Warehouse == stockOrder.Warehouse);
            if (item == null || !controls.KnownPermissions(commander).Any(p => p.Allowed && p.Key.Actor == commander &&
                p.Key.Kind == PermissionKind.IssueStock && p.Key.Endpoint == stockOrder.Warehouse && p.Key.Scope == item.Scope) ||
                stockOrder.CommandOwner != null && stockOrder.CommandOwner != commander)
                return "У отправителя нет известного разрешения на эту складскую операцию";
        }
        return null;
    }

    private string? ValidateOperatorStockAuthority(string sender,StockOrder actual,OperatorStockAuthority authority,bool requireActive = true)
    {
        if (authority.Request == null || string.IsNullOrWhiteSpace(authority.Commander) ||
            string.IsNullOrWhiteSpace(authority.Operator) || string.IsNullOrWhiteSpace(authority.ProgramId) || authority.ProgramRevision < 1)
            return "Проверьте происхождение складского поручения";
        var record = operatorOrders.FirstOrDefault(o => o.Sender == authority.Commander && o.Order.Recipient == authority.Operator &&
            o.Order.Id == authority.ProgramId && o.Order.Revision == authority.ProgramRevision && o.Order.Program?.Stock == authority.Request &&
            o.Order.Program.Kind is OperatorProgramKind.Service or OperatorProgramKind.Supply &&
            o.Stage is not (OperatorOrderStage.Rejected or OperatorOrderStage.Sent or OperatorOrderStage.Delivered));
        if (sender != authority.Operator || record == null || actual != authority.Request with { CommandOwner = authority.Commander } ||
            requireActive && OperatorPrograms.Terminal(record.Stage))
            return "Нет действующего точного поручения для этой складской операции";
        return null;
    }

    private OperatorStockAuthority? OperatorStockAuthorityFor(string actor,StockOrder order,OperatorExecutionRef? execution)
    {
        if (execution == null) return null;
        var record = operatorOrders.FirstOrDefault(o => o.Order.Recipient == actor && o.Order.Id == execution.Id &&
            o.Order.Revision == execution.Revision && !OperatorPrograms.Terminal(o.Stage) && o.Order.Program?.Stock == order &&
            o.Order.Program.Kind is OperatorProgramKind.Service or OperatorProgramKind.Supply);
        return record == null ? null : new(record.Sender,actor,execution.Id,execution.Revision,order);
    }

    private void ApplyOperatorStockResult(string actor,StockReport report)
    {
        if (report.OperatorAuthority is not { } authority || report.Accepted != false || authority.Operator != actor ||
            ValidateOperatorStockAuthority(actor,authority.Request with { CommandOwner = authority.Commander },authority) != null)
            return;
        var record = operatorOrders.First(o => o.Sender == authority.Commander && o.Order.Recipient == actor &&
            o.Order.Id == authority.ProgramId && o.Order.Revision == authority.ProgramRevision && !OperatorPrograms.Terminal(o.Stage));
        FinishOperatorOrder(record,OperatorOrderStage.Impossible,$"Склад отклонил операцию: {report.Result}");
    }

    private void FinishOperatorOrder(OperatorOrderRecord record,OperatorOrderStage stage,string reason)
    {
        int at = operatorOrders.IndexOf(record);
        if (at < 0) return;
        var updated = record with { Stage = stage,UpdatedUs = NowUs,Reason = reason,StatusVersion = checked(record.StatusVersion+1) };
        operatorOrders[at] = updated;
        if (OperatorPrograms.Terminal(stage)) operatorEscorts.Remove((record.Order.Recipient,record.Order.Id,record.Order.Revision));
        ReplyOperatorOrder(updated);
    }

    private void ApplyOperatorProgress(string recipient,OperatorProgress progress)
    {
        var record = operatorOrders.FirstOrDefault(o => o.Order.Recipient == recipient && o.Order.Id == progress.Id &&
            o.Order.Revision == progress.Revision && !OperatorPrograms.Terminal(o.Stage));
        if (record == null || progress.Stage is not (OperatorOrderStage.Running or OperatorOrderStage.Completed or OperatorOrderStage.Impossible) ||
            string.IsNullOrWhiteSpace(progress.Reason)) return;
        if (record.Stage == progress.Stage && record.Reason == progress.Reason) return;
        FinishOperatorOrder(record,progress.Stage,progress.Reason);
    }

    private void ReplyOperatorOrder(OperatorOrderRecord record)
    {
        JournalOperatorOrder(record);
        SendOperatorReport(new(record.Sender,record.Order.Recipient,record.Order.Id,record.Order.Revision,record.Sequence,
            record.Stage,record.UpdatedUs,record.DeliveredUs,record.Reason) { StatusVersion = record.StatusVersion });
    }

    private void JournalOperatorOrder(OperatorOrderRecord record)
    {
        journal.Add(NowUs,"operator-order-status",record.Order.Recipient,
            $"{record.Order.Id} · редакция {record.Order.Revision} · {record.Stage} · {record.Reason}",record.MessageId,record.Order.Recipient);
        PublishCommandOperatorOrder(record);
    }

    private void ReplyOperatorOrderDelivery(Message message,string recipient)
    {
        if (message.Body.OperatorOrder is not { } packet) return;
        var record = operatorOrders.FirstOrDefault(o => o.Sender == message.Sender && o.Order.Recipient == recipient &&
            o.Order.Id == packet.Order.Id && o.Order.Revision == packet.Order.Revision && o.Sequence == packet.Sequence && SameOrder(o.Order,packet.Order));
        if (record != null) SendOperatorReport(new(record.Sender,recipient,record.Order.Id,record.Order.Revision,
            record.Sequence,record.Stage,record.UpdatedUs,record.DeliveredUs,record.Reason) { StatusVersion = record.StatusVersion });
    }

    private void SendOperatorReport(OperatorOrderReport report)
    {
        var mail = Scenario.Mail;
        delivery.Send(report.Recipient,report.Sender,new() { OperatorReport = report, CommandReport = OperatorReceipt(report) },
            mail.MessageBytes,mail.LifetimeUs,confirm:true);
    }

    private DeliveryResult ReceiveOperatorReport(Message message,string recipient)
    {
        var report = message.Body.OperatorReport!;
        if (recipient != report.Sender || message.Sender != report.Recipient ||
            !operatorSent.Any(s => s.Sender == recipient && s.Packet.Order.Recipient == message.Sender &&
                s.Packet.Order.Id == report.Id && s.Packet.Order.Revision == report.Revision && s.Packet.Sequence == report.Sequence)) return new();
        // Keep late facts as history without allowing an old report to replace a newer state.
        if (!operatorReports.Any(r => r with { ReceivedUs = null } == report with { ReceivedUs = null }))
        {
            operatorReports.Add(report with { ReceivedUs = NowUs });
            journal.Add(NowUs,"operator-order-report",message.Sender,
                $"{report.Id} · редакция {report.Revision} · {report.Stage} · {report.Reason}",message.Id,recipient);
            // Recheck current hierarchy on receipt. The issuer's own return
            // channel stays independent of any later change of command.
            if (message.Body.CommandReport == null || staff.Absent(recipient) || ReceiveCommandReport(message, recipient) == null)
                PublishCommandOperatorStatus(recipient,report with { ReceivedUs = NowUs });
            var sent = operatorSent.First(s => s.Sender == recipient && s.Packet.Order.Recipient == message.Sender &&
                s.Packet.Order.Id == report.Id && s.Packet.Order.Revision == report.Revision);
            if (report.Stage is OperatorOrderStage.Accepted or OperatorOrderStage.Running && sent.Packet.Order.Program is
                { Kind: OperatorProgramKind.EscortFlag,TargetVehicle: { } target } &&
                View(recipient).CommandReports.Where(r => r.Source == target && r.CarryingFlag != null && r.Telemetry != null)
                    .MaxBy(r => r.Sequence) is { } latest) ForwardOperatorEscortReport(recipient,latest);
        }
        return new();
    }
}
