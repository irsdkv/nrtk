using System.Text.Json.Serialization;

namespace Nrtk;

public sealed record AttachedObject(string Part, bool Cargo, bool Towed);
public sealed partial record Telemetry
{
    public System.Collections.Immutable.ImmutableArray<AttachedObject> AttachedObjects { get; init; } = [];
    public FunctionKind? LastResultFunction { get; init; }
    public OperatorExecutionRef? LastResultOperatorExecution { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] public bool LastResultExpired { get; init; }
}
public sealed partial record Contact
{
    public double? ObservedSizeM { get; init; }
    public double? ObservedDamageFraction { get; init; }
}
internal sealed partial class BattleUnit
{
    public AttachedObject[] OperatorAttachments() => [.. Design.Parts.Where(p => p.Parent != null &&
        (p.Cargo && Design.OnBoard(p.Id) || Design.Towed(p.Id))).Select(p => new AttachedObject(p.Id,p.Cargo,Design.Towed(p.Id)))];
}

public sealed partial class ReferenceProgram
{
    private sealed record OperatorRun(string Id,long Revision,int Index = 0,bool Returning = false,
        bool Sent = false,long SentUs = 0,Request? Last = null,int? InitialCharges = null,
        Point? Cover = null,Point[]? Path = null,int PathIndex = 0,bool Held = false,long LastReportUs = -1,
        string? BlockedSignature = null,string? BlockedReason = null,Point? BlockedPosition = null,double BlockedErrorM = 0,bool BlockedExpired = false,long Attempt = 0);
    private sealed record OperatorMemory(OperatorRun[] Runs)
    {
        [JsonIgnore] public bool Valid => Runs != null && Runs.All(r => r != null && !string.IsNullOrWhiteSpace(r.Id) &&
            r.Revision > 0 && r.Attempt >= 0 && r.Index >= 0 && r.PathIndex >= 0 && r.SentUs >= 0 && r.LastReportUs >= -1);
    }

    private static ProgramReply DecideOperatorPrograms(ProgramCall call)
    {
        var view = call.Input;
        var before = call.Memory == "{}" ? new Memory() : Scenario.Read<Memory>(call.Memory!);
        var active = view.OperatorOrders.Where(o => !OperatorPrograms.Terminal(o.Stage) && o.Order.Program != null)
            .OrderBy(o => o.Sequence).ThenBy(o => o.Order.Id,StringComparer.Ordinal).ToArray();
        var runs = new List<OperatorRun>();
        var actions = new List<ActorAction>();
        foreach (var record in active)
        {
            var run = before.Operator?.Runs.FirstOrDefault(r => r.Id == record.Order.Id && r.Revision == record.Order.Revision)
                ?? new OperatorRun(record.Order.Id,record.Order.Revision);
            ExecuteOperatorProgram(view,record,actions,ref run);
            runs.Add(run);
        }
        var memory = before with { Operator = runs.Count == 0 ? null : new([.. runs]) };
        string reason = active.Length == 0 ? "Нет явно принятых программ" : $"Явных программ: {active.Length}";
        return new([.. actions],reason,Scenario.Write(memory));
    }

    private static void ExecuteOperatorProgram(ActorView view,OperatorOrderRecord record,List<ActorAction> actions,ref OperatorRun state)
    {
        var order = record.Order;
        var p = order.Program!;
        var run = state;
        void Status(OperatorOrderStage stage,string reason)
        {
            // Keep one final state, replacing this step's provisional generic Running status.
            actions.RemoveAll(a => a.OperatorProgress is { } progress && progress.Id == order.Id && progress.Revision == order.Revision);
            if (record.Stage != stage || record.Reason != reason)
                actions.Add(new() { OperatorProgress = new(order.Id,order.Revision,stage,reason) });
        }
        void Failure(string reason)
        {
            if (p.Reactions.Failure == ProgramFailureReaction.Fail) Status(OperatorOrderStage.Impossible,reason);
            else
            {
                Status(OperatorOrderStage.Running,reason);
                if (p.Reactions.Failure == ProgramFailureReaction.Stop && OperatorPrograms.Functions(p).Contains(FunctionKind.Drive) &&
                    OperatorPrograms.State(view,p.Vehicle) is { } own &&
                    view.Controls.Any(c => c.Vehicle == p.Vehicle && c.Function == FunctionKind.Drive && c.Actor == view.Actor))
                    Send(StopRequest(own),true);
            }
        }
        bool Fresh(Telemetry self) => OperatorPrograms.Received(view,p.Vehicle) is long received && self.SampleUs <= received &&
            received <= view.NowUs && view.NowUs - self.SampleUs < (view.Assignment?.MaxAgeUs ?? 10_000_000);
        void Send(Request request,bool continuous = false)
        {
            if (p.Kind == OperatorProgramKind.EscortFlag && request.Ground == GroundOrder.Stop &&
                run.Sent && run.Last is { Ground: GroundOrder.Stop } previousStop)
            {
                var own = OperatorPrograms.State(view,p.Vehicle);
                bool known = own != null && Fresh(own);
                if (known && own!.SampleUs >= run.SentUs && own.Ground is GroundOrder.Stop or GroundOrder.Off) return;
                bool conflicting = known && own!.Ground is GroundOrder.Go or GroundOrder.Reverse &&
                    own.LastResult is { Accepted: true } applied && applied.AtUs > run.SentUs && own.LastResultFunction == FunctionKind.Drive;
                if (!conflicting && view.NowUs-run.SentUs < (view.Assignment?.MaxAgeUs ?? 10_000_000)) return;
                request = previousStop;
                run = run with { Sent = false };
            }
            bool same = run.Last == request;
            // Retry transport with the same message is Delivery's job. A discrete operation
            // is never repeated merely because its result disappeared from a later sample.
            if (run.Sent && (!continuous || same)) return;
            long attempt = checked(run.Attempt+1);
            actions.Add(new() { Vehicle = p.Vehicle,Command = request,OperatorExecution = new(order.Id,order.Revision,attempt) });
            run = run with { Sent = true,SentUs = view.NowUs,Last = request,Attempt = attempt };
        }
        void Drive(Telemetry self,Point target)
        {
            if (self.Pose.Position.DistanceTo(target) <= p.RadiusM) return;
            if (self.Flight != null)
            {
                var plan = p.Flight!;
                double altitude = self.AltitudeM ?? 0;
                Send(new(FunctionKind.Drive,target) { Flight = plan with { Launch = LaunchAction.None,
                    Climb = Math.Clamp(p.AltitudeM-altitude,-Math.Abs(plan.Climb),Math.Abs(plan.Climb)) } },true);
                return;
            }
            if (run.Path == null || run.Path.Length == 0 || run.Path[^1] != target)
            {
                var route = CommandMap.Route(view,p.Vehicle,self.Pose.Position,target);
                if (!route.Ok) { Failure(route.Reason ?? "Нет известного маршрута"); return; }
                run = run with { Path = route.Points,PathIndex = route.Points.Length > 1 ? 1 : 0 };
            }
            while (run.PathIndex < run.Path!.Length-1 && self.Pose.Position.DistanceTo(run.Path[run.PathIndex]) <= p.RadiusM)
                run = run with { PathIndex = run.PathIndex+1 };
            Point next = run.Path[run.PathIndex];
            Send(new(FunctionKind.Drive,next),true);
        }
        if (p.UntilUs is long until && view.NowUs >= until) { Status(OperatorOrderStage.Completed,"Достигнута заданная отметка завершения"); state = run; return; }
        foreach (var function in OperatorPrograms.Functions(p))
            if (!view.Controls.Any(c => c.Vehicle == p.Vehicle && c.Function == function && c.Actor == view.Actor) ||
                !Allowed(view,new(view.Actor,PermissionKind.Candidate,p.Vehicle,function)))
            { Failure("Назначение или право на функцию недоступно"); state = run; return; }
        if (p.Kind is OperatorProgramKind.Service or OperatorProgramKind.Supply)
        {
            var stockOrder = p.Stock!;
            static StockOrder Content(StockOrder value) => value with { Cancel = false,Change = null,WithdrawReturn = null,Disconnect = null };
            var expected = stockOrder with { CommandOwner = record.Sender };
            var request = view.Stock.Requests.FirstOrDefault(r => r.Author == view.Actor && r.Order.Key == stockOrder.Key &&
                Content(r.Order) == Content(expected));
            bool returning = stockOrder.Cancel || stockOrder.Disconnect != null;
            bool changed = stockOrder.Change == null || request?.Service is { } service &&
                service.Revision >= stockOrder.Change.Revision && service.WorkId == stockOrder.Change.WorkId;
            if (returning && request?.Stage is StockStage.Cancelled or StockStage.Returned)
                Status(OperatorOrderStage.Completed,"Склад подтвердил отмену или фактический возврат");
            else if (!returning && changed && p.Kind == OperatorProgramKind.Service &&
                request is { Exchange: not null,Stage: StockStage.Returning or StockStage.Returned })
                Status(OperatorOrderStage.Completed,"Подтверждена установка сменной детали; возврат снятой детали учитывается отдельно");
            else if (!returning && changed && request?.Stage is StockStage.Ready or StockStage.Used)
                Status(OperatorOrderStage.Completed,"Склад подтвердил готовность или завершение операции");
            else if (!returning && request?.Stage is StockStage.Cancelled or StockStage.Returned)
                Status(OperatorOrderStage.Impossible,request.Reason ?? "Складская операция прекращена");
            else if (request?.Reason is { } obstacle) Failure($"Склад: {obstacle}");
            else if (!run.Sent)
            {
                actions.Add(new() { Stock = stockOrder,OperatorExecution = new(order.Id,order.Revision) });
                run = run with { Sent = true,SentUs = view.NowUs };
                Status(OperatorOrderStage.Running,"Заявка передана складу; ожидается фактический результат");
            }
            else if (request == null && view.Stock.Last is { } reply && reply.Id == stockOrder.Id &&
                reply.Warehouse == stockOrder.Warehouse && reply.ReceivedUs >= run.SentUs && reply.Answer != null)
                Failure(reply.Answer);
            state = run;
            return;
        }
        var self = OperatorPrograms.State(view,p.Vehicle);
        void StopEscort()
        {
            var map = CommandMap.For(view);
            Point stop = self?.Pose.Position ?? new Point((map?.Width ?? 0)/2,(map?.Height ?? 0)/2);
            Send(new(FunctionKind.Drive,stop) { Ground = GroundOrder.Stop },true);
        }
        if (self == null || !Fresh(self))
        {
            if (p.Kind == OperatorProgramKind.EscortFlag) StopEscort();
            Failure(p.Kind == OperatorProgramKind.EscortFlag ? "Нет свежей телеметрии машины; запрошена остановка сопровождения" : "Нет свежей телеметрии машины"); state = run; return;
        }
        string ReadySignature() => Scenario.Write(new
        {
            self.Drive,self.Payload,self.Camera,self.Control,
            Devices = self.Devices.Select(d => new { d.Part,d.Load,d.Charges,d.Problem,d.Enabled,Busy = d.BusyUntilUs > view.NowUs }),
            self.Mechanisms,self.Nodes
        });
        if (run.BlockedSignature is { } blocked)
        {
            bool moved = run.BlockedPosition is { } stopped && self.Pose.Position.DistanceTo(stopped) >
                Math.Max(p.RadiusM,self.ErrorM+run.BlockedErrorM);
            bool retryExpired = run.BlockedExpired && p.Reactions.Failure == ProgramFailureReaction.Wait &&
                view.NowUs-run.SentUs >= (view.Assignment?.MaxAgeUs ?? 10_000_000);
            if (blocked == ReadySignature() && !moved && !retryExpired) { Failure(run.BlockedReason!); state = run; return; }
            run = run with { BlockedSignature = null,BlockedReason = null,BlockedExpired = false,Sent = false,Last = null };
        }
        if (OperatorPrograms.Functions(p).Contains(FunctionKind.Drive) && !self.NavigationAvailable)
        {
            if (p.Kind == OperatorProgramKind.EscortFlag) StopEscort();
            Failure("Нет текущей оценки положения"); state = run; return;
        }
        if (OperatorPrograms.Functions(p).Contains(FunctionKind.Drive) && !self.Drive && p.Kind != OperatorProgramKind.Stop)
        { Failure("Функция движения недоступна"); state = run; return; }
        if (OperatorPrograms.Functions(p).Contains(FunctionKind.Payload) && p.Fire != FireSelection.Forbidden && !self.Payload)
        { Failure("Нагрузка недоступна"); state = run; return; }
        if (run.Sent && self.LastResult is { Accepted: false } rejection && rejection.AtUs > run.SentUs &&
            self.LastResultFunction == run.Last?.Function && self.LastResultOperatorExecution is { } execution &&
            execution.Id == order.Id && execution.Revision == order.Revision && execution.Attempt == run.Attempt &&
            (rejection.Part == null || rejection.Part == p.Part || rejection.Part == p.Mechanical?.PartId))
        {
            string reason = $"Контроллер отклонил команду: {rejection.Reason}";
            run = run with { BlockedSignature = ReadySignature(),BlockedReason = reason,BlockedExpired = self.LastResultExpired,Sent = false,
                BlockedPosition = self.Pose.Position,BlockedErrorM = self.ErrorM };
            Failure(reason); state = run; return;
        }
        Status(OperatorOrderStage.Running,"Программа выполняется");
        var enemy = OperatorContacts(view,p.Vehicle,false).FirstOrDefault();
        bool movement = OperatorPrograms.Functions(p).Contains(FunctionKind.Drive) && p.Kind is not
            (OperatorProgramKind.Stop or OperatorProgramKind.TakeOff or OperatorProgramKind.Land or OperatorProgramKind.CarrierOperation);
        if (movement && (enemy != null && p.Reactions.Enemy != EnemyReaction.Continue || run.Held))
        {
            var reaction = p.Reactions.Enemy;
            if (enemy == null && p.Reactions.Resume) run = run with { Cover = null,Held = false,Path = null };
            else
            {
                if (reaction == EnemyReaction.Cover && run.Cover == null && enemy != null)
                {
                    var cover = CommandMap.Cover(view,p.Vehicle,self.Pose.Position,enemy.Estimate,p.Reactions.CoverSeconds);
                    if (cover != null) run = run with { Cover = cover.Destination,Path = cover.Route.Points,PathIndex = cover.Route.Points.Length > 1 ? 1 : 0 };
                    else reaction = p.Reactions.NoCover;
                }
                if (run.Cover is { } shelter)
                {
                    if (self.Pose.Position.DistanceTo(shelter) <= p.RadiusM) Send(StopRequest(self),true);
                    else Drive(self,shelter);
                    run = run with { Held = true };
                    state = run; return;
                }
                if (reaction == EnemyReaction.Stop || run.Held)
                {
                    Send(StopRequest(self),true);
                    run = run with { Held = true };
                    state = run; return;
                }
            }
        }
        switch (p.Kind)
        {
            case OperatorProgramKind.Move:
            case OperatorProgramKind.CarryCargo:
            case OperatorProgramKind.Tow:
                if (p.Kind is OperatorProgramKind.CarryCargo or OperatorProgramKind.Tow &&
                    !self.AttachedObjects.Any(a => a.Part == p.Part && (p.Kind == OperatorProgramKind.Tow ? a.Towed : a.Cargo)))
                    Failure("Подтверждено отсутствие присоединённого объекта");
                else if (self.Pose.Position.DistanceTo(p.Destination!.Value) <= p.RadiusM)
                    Status(OperatorOrderStage.Completed,"Свежая телеметрия подтверждает достижение точки");
                else Drive(self,p.Destination!.Value);
                break;
            case OperatorProgramKind.Patrol:
                int index = run.Index;
                if (self.Pose.Position.DistanceTo(p.Route[index]) <= p.RadiusM)
                {
                    index++;
                    if (index == p.Route.Length)
                    {
                        if (!p.Repeat) { Status(OperatorOrderStage.Completed,"Последняя точка маршрута достигнута"); break; }
                        index = 0;
                    }
                    run = run with { Index = index,Path = null };
                }
                Drive(self,p.Route[index]);
                break;
            case OperatorProgramKind.HoldArea:
                if (self.Pose.Position.DistanceTo(p.Destination!.Value) > p.RadiusM) Drive(self,p.Destination.Value);
                else Send(StopRequest(self),true);
                break;
            case OperatorProgramKind.EscortFlag:
                if (view.Objective?.Contest?.Progress.Flag == FlagState.Delivered)
                { Status(OperatorOrderStage.Completed,"Судья подтвердил доставку флага"); break; }
                var fix = view.OperatorEscorts.FirstOrDefault(k => k.Id == order.Id && k.Revision == order.Revision)?.Fix;
                long maxAge = view.Assignment?.MaxAgeUs ?? 10_000_000;
                string? unavailable = fix == null ? "Нет доставленного подтверждения выбранного носителя" :
                    !fix.Carrying ? "Своё донесение не подтверждает наличие флага у выбранной машины" :
                    fix.SampleUs > view.NowUs || view.NowUs-fix.SampleUs >= maxAge ? "Подтверждение носителя устарело" :
                    fix.PositionUs is not long positionUs || positionUs > view.NowUs || view.NowUs-positionUs >= maxAge
                        ? "Нет свежего известного положения носителя" : null;
                if (unavailable != null)
                {
                    Send(StopRequest(self),true);
                    Failure(unavailable);
                    break;
                }
                while (run.Index < p.Route.Length && self.Pose.Position.DistanceTo(p.Route[run.Index]) <= p.RadiusM)
                    run = run with { Index = run.Index+1,Path = null };
                if (run.Index < p.Route.Length) Drive(self,p.Route[run.Index]);
                else if (self.Pose.Position.DistanceTo(fix!.Position) <= p.RadiusM) Send(StopRequest(self),true);
                else Drive(self,fix!.Position);
                break;
            case OperatorProgramKind.Follow:
                var followed = OperatorPrograms.State(view,p.TargetVehicle!);
                long? followedReceived = OperatorPrograms.Received(view,p.TargetVehicle!);
                if (followed == null || followedReceived == null || view.NowUs-followed.SampleUs >= (view.Assignment?.MaxAgeUs ?? 10_000_000))
                    Failure("Нет свежего известного положения ориентира");
                else if (self.Pose.Position.DistanceTo(followed.Pose.Position) <= p.RadiusM) Send(StopRequest(self),true);
                else Drive(self,followed.Pose.Position);
                break;
            case OperatorProgramKind.Stop:
                if (self.Ground is GroundOrder.Stop or GroundOrder.Off || self.Flight is { Landed: true } or { Mode: AirMode.Hover,Speed: <= .01,Climb: <= .01 and >= -.01 })
                    Status(OperatorOrderStage.Completed,"Телеметрия подтвердила остановку");
                else Send(StopRequest(self,p.Destination));
                break;
            case OperatorProgramKind.TakeOff:
            case OperatorProgramKind.CarrierOperation:
                if (p.Kind == OperatorProgramKind.CarrierOperation && p.Flight?.Launch == LaunchAction.Receive)
                {
                    if (self.Flight?.Carrier == p.Flight.ReceiveMount!.Carrier)
                        Status(OperatorOrderStage.Completed,"Собственная телеметрия подтвердила приём на выбранный носитель");
                    else Send(new(FunctionKind.Drive,self.Pose.Position) { Flight = p.Flight });
                    break;
                }
                if (self.Flight is { Mode: not null,Carrier: null } && (p.Kind == OperatorProgramKind.CarrierOperation ||
                    self.AltitudeM >= p.AltitudeM-p.RadiusM))
                {
                    if (p.Kind == OperatorProgramKind.TakeOff)
                        Send(new(FunctionKind.Drive,p.Destination ?? self.Pose.Position) { Flight = p.Flight! with { Launch = LaunchAction.None,Climb = 0 } },true);
                    Status(OperatorOrderStage.Completed,"Телеметрия подтвердила отделение и воздушный режим");
                }
                else if (self.Flight?.Mode != null)
                    Send(new(FunctionKind.Drive,p.Destination ?? self.Pose.Position) { Flight = p.Flight! with { Launch = LaunchAction.None } },true);
                else Send(new(FunctionKind.Drive,p.Destination ?? self.Pose.Position) { Flight = p.Flight });
                break;
            case OperatorProgramKind.Land:
                if (self.Flight is { Landed: true }) Status(OperatorOrderStage.Completed,"Телеметрия подтвердила посадку");
                else Send(new(FunctionKind.Drive,p.Destination!.Value) { Flight = p.Flight! with { Launch = LaunchAction.None } },true);
                break;
            case OperatorProgramKind.Observe:
            case OperatorProgramKind.Configure:
                var sensor = self.Devices.FirstOrDefault(d => d.Function == FunctionKind.Camera && d.Part == p.Part);
                if (sensor == null) Failure("Нет сведений об указанном датчике");
                else if (sensor.Enabled != p.Enabled) Send(new(FunctionKind.Camera,default) { Sensor = new(p.Part!,p.Enabled) });
                else if (p.Kind == OperatorProgramKind.Configure) Status(OperatorOrderStage.Completed,"Прибор подтвердил заданный режим");
                else
                    foreach (var contact in OperatorContacts(view,p.Vehicle,false).Where(c => c.SampleUs > run.LastReportUs &&
                        (p.Destination == null && p.Route.Length == 0 || p.Destination is { } center && center.DistanceTo(c.Estimate) <= p.RadiusM ||
                            p.Route.Any(center => center.DistanceTo(c.Estimate) <= p.RadiusM))))
                    {
                        actions.Add(new() { Send = new(record.Sender,"Наблюдение в заданной области",contact) });
                        run = run with { LastReportUs = Math.Max(run.LastReportUs,contact.SampleUs) };
                    }
                break;
            case OperatorProgramKind.FireMode:
                var selection = p.Fire;
                var contacts = OperatorContacts(view,p.Vehicle,selection == FireSelection.Shared);
                if (selection == FireSelection.Shared && contacts.Length == 0)
                { selection = p.SharedFallback; contacts = OperatorContacts(view,p.Vehicle,false); }
                if (selection != FireSelection.Forbidden && contacts.Length > 0)
                {
                    var target = selection switch
                    {
                        FireSelection.LargestKnown => contacts.OrderByDescending(c => c.ObservedSizeM ?? double.NegativeInfinity).First(),
                        FireSelection.MostDamagedKnown => contacts.OrderByDescending(c => c.ObservedDamageFraction ?? double.NegativeInfinity).First(),
                        _ => contacts[0]
                    };
                    var device = self.Devices.FirstOrDefault(d => d.Function == FunctionKind.Payload && d.Use == null &&
                        (p.Part == null || d.Part == p.Part) && (p.Load == null || d.Load == p.Load) && d.Problem == null &&
                        d.Charges > 0 && d.BusyUntilUs <= view.NowUs);
                    if (device != null && (!run.Sent || self.SampleUs > run.SentUs && device.BusyUntilUs <= view.NowUs))
                    {
                        run = run with { Sent = false };
                        Send(new(FunctionKind.Payload,target.Estimate) { Part = device.Part,Load = device.Load,TargetZ = target.AltitudeM });
                    }
                }
                break;
            case OperatorProgramKind.UsePayload:
                var payload = self.Devices.FirstOrDefault(d => d.Function == FunctionKind.Payload && d.Part == p.Part &&
                    (p.Load == null || p.Load == d.Load));
                if (payload == null) Failure("Нет указанной нагрузки");
                else if (run.InitialCharges is int charges && payload.Charges < charges && payload.BusyUntilUs <= view.NowUs)
                    Status(OperatorOrderStage.Completed,"Телеметрия подтвердила расход и завершение операции устройства");
                else if (payload.Problem != null) Failure(payload.Problem);
                else
                {
                    run = run with { InitialCharges = run.InitialCharges ?? payload.Charges };
                    Point target = payload.Use?.Mode == DeliveryMode.Drop ? self.Pose.Position : p.Destination ?? self.Pose.Position;
                    Send(new(FunctionKind.Payload,target) { Part = p.Part,Load = p.Load,TargetZ = p.TargetZ });
                }
                break;
            case OperatorProgramKind.Mechanism:
                var mechanism = self.Mechanisms.FirstOrDefault(m => m.Part == p.Mechanical!.PartId);
                bool done = p.Mechanical!.Action switch
                {
                    MechanicalAction.Move => mechanism?.Active == null && mechanism != null && Math.Abs(mechanism.Offset-p.Mechanical.Target) < 1e-6,
                    MechanicalAction.Release => run.Sent && mechanism?.Releasable != true,
                    MechanicalAction.Place => run.Sent && mechanism?.CanPlace != true,
                    MechanicalAction.Cancel => mechanism?.Active == null,
                    _ => false
                };
                if (done) Status(OperatorOrderStage.Completed,"Измерение механизма подтверждает завершение");
                else Send(new(FunctionKind.Mechanics,default) { Mechanical = p.Mechanical });
                break;
            case OperatorProgramKind.Relay:
                var node = self.Nodes.FirstOrDefault(n => n.Part == p.Remote!.Part);
                if (node is { Selected: true,Connected: true,State: TerminalState.Ready,RemainingUs: 0 })
                    Status(OperatorOrderStage.Completed,"Выносной узел выбран, подключён и готов");
                else if (node == null) Failure("Нет указанного узла");
                else Send(new(FunctionKind.Controller,default) { Remote = p.Remote });
                break;
            case OperatorProgramKind.DeliverFlag:
                if (view.Objective?.Contest is not { Kind: BattleKind.Flag } flag) { Failure("Нет доступных вводных флага"); break; }
                if (flag.Progress.Flag == FlagState.Delivered) { Status(OperatorOrderStage.Completed,"Судья подтвердил доставку флага"); break; }
                if (self.CarryingFlag && !run.Returning)
                {
                    run = run with { Returning = true,Index = 0,Path = null };
                    Status(OperatorOrderStage.Running,"Собственная телеметрия подтвердила подбор; начат явный ReturnRoute");
                }
                if (run.Returning && !self.CarryingFlag) { Failure("Свой сигнал носителя флага потерян"); break; }
                var points = run.Returning ? p.ReturnRoute : p.Route.Length > 0 ? p.Route : [p.Destination!.Value];
                int current = Math.Min(run.Index,points.Length-1);
                if (self.Pose.Position.DistanceTo(points[current]) <= p.RadiusM && current < points.Length-1)
                    run = run with { Index = ++current,Path = null };
                Drive(self,points[current]);
                break;
        }
        state = run;
    }

    private static Request StopRequest(Telemetry self,Point? target = null) => self.Flight == null
        ? new(FunctionKind.Drive,self.Pose.Position) { Ground = GroundOrder.Stop }
        : new(FunctionKind.Drive,target ?? self.Guidance ?? self.Pose.Position) { Flight = new(AirMode.Hover,0,0) };

    private static Contact[] OperatorContacts(ActorView view,string vehicle,bool shared)
    {
        var result = new List<Contact>();
        long lifetime = view.Assignment?.MaxAgeUs ?? 10_000_000;
        void Add(Contact? c,long? received)
        {
            if (c is { Environmental: false } && c.SampleUs <= received && received <= view.NowUs &&
                view.NowUs-c.SampleUs < lifetime && (shared || c.Source == vehicle) && !result.Contains(c)) result.Add(c);
        }
        Add(view.Contact,view.ContactReceivedUs);
        foreach (var stream in view.Streams)
            foreach (var observation in stream.Slice.Observations) Add(observation.Area,stream.ReceivedUs);
        if (shared)
            foreach (var report in view.CommandReports.Where(r => r.Observation != null))
            {
                Add(report.LastContact,report.Receipts.LastOrDefault(r => r.Actor == view.Actor)?.ReceivedUs);
                foreach (var observation in report.Observation!.Observations)
                    Add(observation.Area,report.Receipts.LastOrDefault(r => r.Actor == view.Actor)?.ReceivedUs);
            }
        if (shared) foreach (var mail in view.Inbox) Add(mail.Forwarded,mail.ReceivedUs);
        return [.. result.OrderBy(c => c.Source,StringComparer.Ordinal).ThenByDescending(c => c.SampleUs)
            .ThenBy(c => c.Estimate.X).ThenBy(c => c.Estimate.Y)];
    }
}
