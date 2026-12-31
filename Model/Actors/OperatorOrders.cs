using System.Collections.Immutable;

namespace Nrtk;

public enum OperatorProgramKind
{
    Move, Patrol, HoldArea, Follow, Stop, TakeOff, Land, Observe, Configure, FireMode,
    UsePayload, CarryCargo, Tow, Mechanism, CarrierOperation, Relay, Service, Supply, DeliverFlag, EscortFlag
}
public enum OperatorOrderOperation { Issue, Cancel }
public enum OperatorOrderStage { Sent, Delivered, Accepted, Rejected, Running, Completed, Impossible, Cancelled, Superseded }
public enum EnemyReaction { Continue, Stop, Cover }
public enum ProgramFailureReaction { Wait, Stop, Fail }
public enum FireSelection { Forbidden, Visible, LargestKnown, MostDamagedKnown, Shared }

public sealed record OperatorReactions(EnemyReaction Enemy = EnemyReaction.Continue,
    double CoverSeconds = 10, EnemyReaction NoCover = EnemyReaction.Continue, bool Resume = true,
    ProgramFailureReaction Failure = ProgramFailureReaction.Wait);

// Parameters are data, never source code or free text interpreted as a program.
public sealed record OperatorProgram(OperatorProgramKind Kind, string Vehicle)
{
    public Point? Destination { get; init; }
    public Point[] Route { get; init; } = [];
    public Point[] ReturnRoute { get; init; } = [];
    public double RadiusM { get; init; } = 2;
    public bool Repeat { get; init; }
    public string? TargetVehicle { get; init; }
    public string? Part { get; init; }
    public string? Load { get; init; }
    public bool Enabled { get; init; } = true;
    public double? TargetZ { get; init; }
    public FlightOrder? Flight { get; init; }
    public double AltitudeM { get; init; } = 5;
    public MechanicalCommand? Mechanical { get; init; }
    public RemoteCommand? Remote { get; init; }
    public StockOrder? Stock { get; init; }
    public FireSelection Fire { get; init; } = FireSelection.Forbidden;
    public FireSelection SharedFallback { get; init; } = FireSelection.Forbidden;
    public OperatorReactions Reactions { get; init; } = new();
    public long? UntilUs { get; init; }

    public bool Equals(OperatorProgram? other) => other != null && Kind == other.Kind && Vehicle == other.Vehicle &&
        Destination == other.Destination && Route.SequenceEqual(other.Route) && ReturnRoute.SequenceEqual(other.ReturnRoute) &&
        RadiusM == other.RadiusM && Repeat == other.Repeat && TargetVehicle == other.TargetVehicle && Part == other.Part &&
        Load == other.Load && Enabled == other.Enabled && TargetZ == other.TargetZ && Flight == other.Flight &&
        AltitudeM == other.AltitudeM && Mechanical == other.Mechanical && Remote == other.Remote && Stock == other.Stock &&
        Fire == other.Fire && SharedFallback == other.SharedFallback && Reactions == other.Reactions && UntilUs == other.UntilUs;
    public override int GetHashCode() => HashCode.Combine(Kind,Vehicle,Destination,RadiusM,Part);
}

public sealed record OperatorOrder(string Recipient, string Id, long Revision,
    OperatorProgram? Program = null, OperatorOrderOperation Operation = OperatorOrderOperation.Issue, int Priority = 0);
public sealed record OperatorPacket(OperatorOrder Order, long Sequence, OperatorEscortFix? EscortFix = null);
public sealed record OperatorOrderError(string Code, string Field, string Message, string Suggestion, string Help);
public sealed record OperatorOrderRecord(string Sender, OperatorOrder Order, long Sequence,
    long DeliveredUs, OperatorOrderStage Stage, long UpdatedUs, string Reason, long MessageId)
{
    public long StatusVersion { get; init; } = 1;
}
public sealed record OperatorOrderReport(string Sender, string Recipient, string Id, long Revision,
    long Sequence, OperatorOrderStage Stage, long AtUs, long? DeliveredUs, string Reason, long? ReceivedUs = null)
{
    public long StatusVersion { get; init; } = 1;
}
public sealed record OperatorTransmission(string Sender, OperatorPacket Packet, long SentUs, long? MessageId);
public sealed record OperatorOrderState(OperatorTransmission[] Sent, OperatorOrderRecord[] Orders,
    OperatorOrderReport[] Reports, string[]? PreparedActors = null, OperatorControllerCursor[]? ControllerCursors = null, OperatorEscortKnowledge[]? Escorts = null);
public sealed record OperatorControllerCursor(string Vehicle, FunctionKind Function, string Actor,
    long Assignment, long Number, long IssuedUs);
public sealed record OperatorProgress(string Id, long Revision, OperatorOrderStage Stage, string Reason);
public sealed record OperatorExecutionRef(string Id, long Revision, long? Attempt = null);
public sealed record OperatorStockAuthority(string Commander,string Operator,string ProgramId,long ProgramRevision,StockOrder Request);
public sealed record OperatorProgramDescription(OperatorProgramKind Kind, string Name, string Parameters,
    FunctionKind[] Functions, string Starts, string Completes, string Failure);
public sealed record OperatorProgramCapability(OperatorProgramDescription Program, bool Installed,
    bool Available, string? Reason)
{
    public string[] BusyOrders { get; init; } = [];
}
public sealed record OperatorEquipment(string Vehicle,bool Mobile,FlightProfile? Flight,LaunchProfile? Launch,
    string[] Sensors,string[] Payloads,string[] Mechanisms,string[] Cargo,string[] Towed,string[] Nodes)
{
    public LaunchMount[] CarrierMounts { get; init; } = [];
    public bool Equals(OperatorEquipment? other) => other != null && Vehicle == other.Vehicle && Mobile == other.Mobile &&
        Flight == other.Flight && Launch == other.Launch && Sensors.SequenceEqual(other.Sensors) &&
        Payloads.SequenceEqual(other.Payloads) && Mechanisms.SequenceEqual(other.Mechanisms) && Cargo.SequenceEqual(other.Cargo) &&
        Towed.SequenceEqual(other.Towed) && Nodes.SequenceEqual(other.Nodes) && CarrierMounts.SequenceEqual(other.CarrierMounts);
    public override int GetHashCode() => HashCode.Combine(Vehicle,Mobile,Flight);
}

public sealed partial record ActorProfile { public bool TypedOrdersOnly { get; init; } }
public sealed partial record ActorView
{
    public bool TypedOrdersOnly { get; init; }
    public ImmutableArray<OperatorOrderRecord> OperatorOrders { get; init; } = [];
    public ImmutableArray<OperatorOrderReport> OperatorReports { get; init; } = [];
    public ImmutableArray<OperatorTransmission> SentOperatorOrders { get; init; } = [];
    public ImmutableArray<OperatorEquipment> OperatorEquipment { get; init; } = [];
    private bool OperatorViewEquals(ActorView other) => TypedOrdersOnly == other.TypedOrdersOnly &&
        OperatorOrders.SequenceEqual(other.OperatorOrders) && OperatorReports.SequenceEqual(other.OperatorReports) &&
        OperatorEscorts.SequenceEqual(other.OperatorEscorts) &&
        OperatorEquipment.SequenceEqual(other.OperatorEquipment) && SentOperatorOrders.SequenceEqual(other.SentOperatorOrders);
}
public sealed partial record ActorAction
{
    public OperatorOrder? OperatorOrder { get; init; }
    public OperatorProgress? OperatorProgress { get; init; }
    public OperatorExecutionRef? OperatorExecution { get; init; }
}
public sealed partial record Command { public OperatorExecutionRef? OperatorExecution { get; init; } }
public sealed partial record MessageContent
{
    public OperatorPacket? OperatorOrder { get; init; }
    public OperatorOrderReport? OperatorReport { get; init; }
    [System.Text.Json.Serialization.JsonInclude]
    internal OperatorStockAuthority? OperatorStockAuthority { get; init; }
}

public static class OperatorPrograms
{
    private static OperatorProgramDescription D(OperatorProgramKind kind, string name, string parameters,
        FunctionKind[] functions, string completes) => new(kind, name, parameters, functions,
            "Доставка, действующее право, назначение функций и проверка параметров.", completes,
            "Отказ допуска возвращается отправителю. При потере данных или функции выполняется Reactions.Failure; " +
            "Wait ждёт восстановления; подтверждённо просроченную и не выполненную команду можно выдать снова после срока свежести оператора. Физический отказ ждёт изменения готовности; неизвестный исход разового действия не повторяется. Stop запрашивает остановку занимаемой функции движения, Fail завершает поручение как невыполнимое. " +
            "Принятая бортом команда не отзывается отменой поручения.");

    public static IReadOnlyList<OperatorProgramDescription> Descriptions { get; } =
    [
        D(OperatorProgramKind.Move,"Двигаться в точку","Destination; RadiusM=2 м",[FunctionKind.Drive],"Свежая телеметрия подтверждает достижение точки."),
        D(OperatorProgramKind.Patrol,"Патрулировать","Route: не менее двух разных точек; Repeat=false; RadiusM; Reactions",[FunctionKind.Drive],"Последняя точка достигнута либо отмена при Repeat."),
        D(OperatorProgramKind.HoldArea,"Оставаться в области","Destination: центр; RadiusM; UntilUs необязателен",[FunctionKind.Drive],"Отмена или заданная модельная отметка UntilUs."),
        D(OperatorProgramKind.Follow,"Следовать за ориентиром","TargetVehicle: доступная своя машина; RadiusM",[FunctionKind.Drive],"Отмена или UntilUs; без свежего положения ориентира действует Failure."),
        D(OperatorProgramKind.Stop,"Остановиться","Наземная машина либо воздушный профиль зависания",[FunctionKind.Drive],"Телеметрия подтверждает остановку; самолёт не получает зависание."),
        D(OperatorProgramKind.TakeOff,"Начать полёт","Flight: поддерживаемый режим и способ старта; Destination; AltitudeM",[FunctionKind.Drive],"Телеметрия подтверждает воздушный режим и заданную высоту."),
        D(OperatorProgramKind.Land,"Вернуться или сесть","Destination; Flight: режим, скорость и снижение",[FunctionKind.Drive],"Телеметрия подтверждает посадку."),
        D(OperatorProgramKind.Observe,"Наблюдать область","Part; Destination/Route: области доклада; RadiusM; Enabled=true",[FunctionKind.Camera],"До отмены. Прибор измеряет по реальной геометрии; область фильтрует доклад, не создаёт отметки."),
        D(OperatorProgramKind.Configure,"Настроить устройство","Part; Enabled: поддерживаемое включение датчика",[FunctionKind.Camera],"Телеметрия подтверждает заданный режим."),
        D(OperatorProgramKind.FireMode,"Установить режим огня","Fire; SharedFallback; Part/Load необязательны",[FunctionKind.Payload],"До отмены. Только свежие доступные отметки; Forbidden не расходует нагрузку."),
        D(OperatorProgramKind.UsePayload,"Применить нагрузку","Part; Load; Destination; TargetZ для направленного воздействия; сброс без TargetZ",[FunctionKind.Payload],"Телеметрия подтверждает приём и завершение операции устройства."),
        D(OperatorProgramKind.CarryCargo,"Перевезти груз","Part: уже совместимо закреплённый груз; Destination; RadiusM",[FunctionKind.Drive],"Груз остался закреплён и машина достигла точки. Новое крепление не создаётся."),
        D(OperatorProgramKind.Tow,"Буксировать","Part: уже присоединённый буксируемый объект; Destination; RadiusM",[FunctionKind.Drive],"Объект остаётся присоединён и машина достигла точки."),
        D(OperatorProgramKind.Mechanism,"Операция механизма","Mechanical: часть, действие и положение",[FunctionKind.Mechanics],"Измерение механизма подтверждает положение/завершение; допуск сам по себе не завершение."),
        D(OperatorProgramKind.CarrierOperation,"Выпустить или принять носимый аппарат","Flight.Launch=Release/Guide/Receive; для Receive явный ReceiveMount из CarrierMounts, Speed=Climb=0; Vehicle: носимый аппарат под управлением адресата",[FunctionKind.Drive],"Выпуск: аппарат подтверждённо отделён. Приём: собственная телеметрия подтвердила Carrier. Перед приёмом командир явно возвращает аппарат к свободному совместимому креплению и останавливает оба объекта; приём не перемещает аппарат."),
        D(OperatorProgramKind.Relay,"Ретранслировать","Remote: разместить/выбрать реальный узел; канал берётся из комплекта",[FunctionKind.Controller],"Выбран подключённый узел с готовым каналом; далее работает реальная сеть."),
        D(OperatorProgramKind.Service,"Обслужить объект","Stock: разрешённая складская заявка с WorkId/Change",[],"Складской доклад подтверждает готовность обслуживания; выдача не означает ремонт."),
        D(OperatorProgramKind.Supply,"Снабжение по заявке","Stock: разрешённая заявка и реальный маршрут доставки",[],"Складской доклад подтверждает готовность получателя."),
        D(OperatorProgramKind.DeliverFlag,"Доставлять флаг","Route или Destination: подход; ReturnRoute: явный возврат; RadiusM",[FunctionKind.Drive],"Судья публично подтвердил доставку; возврат включается только своим сигналом подбора."),
        D(OperatorProgramKind.EscortFlag,"Сопровождать флаг","TargetVehicle: свой подтверждённый носитель; Route: упорядоченный подход, затем следование; RadiusM",[FunctionKind.Drive],"Публичное завершение либо отмена. Подбор и положение должны быть свежими доставленными сведениями этого поручения. При потере или устаревании запрос остановки и Failure; фактическая остановка требует доставки и допуска команды. Wait возобновляет работу по свежему подтверждению. Подтверждённая остановка не повторяется из-за погрешности положения; без свежего подтверждения запрос повторяется по сроку свежести оператора, при новом принятом движении — сразу. Нового носителя автомат не выбирает.")
    ];

    public static FunctionKind[] Functions(OperatorProgram program) => Descriptions.Single(d => d.Kind == program.Kind).Functions;
    public static bool Terminal(OperatorOrderStage stage) => stage is OperatorOrderStage.Rejected or
        OperatorOrderStage.Completed or OperatorOrderStage.Impossible or OperatorOrderStage.Cancelled or OperatorOrderStage.Superseded;
    public static Telemetry? State(ActorView view, string vehicle)
    {
        var direct = view.Self?.Vehicle == vehicle ? view.Self : view.Peers.FirstOrDefault(p => p.State.Vehicle == vehicle)?.State;
        var report = view.CommandReports.Where(r => r.Telemetry?.Vehicle == vehicle).MaxBy(r => r.Sequence);
        return report?.Telemetry is { } delivered && (direct == null || delivered.Sequence > direct.Sequence) ? delivered : direct;
    }
    public static long? Received(ActorView view, string vehicle)
    {
        var direct = view.Self?.Vehicle == vehicle ? view.Self : view.Peers.FirstOrDefault(p => p.State.Vehicle == vehicle)?.State;
        var report = view.CommandReports.Where(r => r.Telemetry?.Vehicle == vehicle).MaxBy(r => r.Sequence);
        return report?.Telemetry is { } delivered && (direct == null || delivered.Sequence > direct.Sequence)
            ? report.Receipts.LastOrDefault(r => r.Actor == view.Actor)?.ReceivedUs
            : view.Self?.Vehicle == vehicle ? view.SelfReceivedUs : view.Peers.FirstOrDefault(p => p.State.Vehicle == vehicle)?.ReceivedUs;
    }

    public static OperatorOrderError? Validate(OperatorOrder order)
    {
        static OperatorOrderError E(string code,string field,string message,string suggestion) =>
            new(code,field,message,suggestion,"help(operator_programs)");
        if (string.IsNullOrWhiteSpace(order.Recipient) || string.IsNullOrWhiteSpace(order.Id) || order.Revision < 1 || !Enum.IsDefined(order.Operation))
            return E("invalid_order","order","Нужны адресат, идентификатор и положительная редакция.","Укажите Recipient, Id и Revision >= 1.");
        if (order.Operation == OperatorOrderOperation.Cancel)
            return order.Program == null ? null : E("cancel_has_program","program","Отмена не запускает программу.","Передайте Program=null и новую редакцию.");
        if (order.Program is not { } p || !Enum.IsDefined(p.Kind) || string.IsNullOrWhiteSpace(p.Vehicle))
            return E("program_required","program","Нужны вид программы и машина.","Выберите программу из capabilities.");
        if (p.Route == null || p.ReturnRoute == null || p.Reactions == null || !double.IsFinite(p.RadiusM) || p.RadiusM <= 0 ||
            !double.IsFinite(p.AltitudeM) || p.TargetZ is double z && !double.IsFinite(z) || p.UntilUs < 0 ||
            !Enum.IsDefined(p.Fire) || !Enum.IsDefined(p.SharedFallback) || p.SharedFallback == FireSelection.Shared || !Enum.IsDefined(p.Reactions.Enemy) ||
            !Enum.IsDefined(p.Reactions.NoCover) || p.Reactions.NoCover == EnemyReaction.Cover ||
            !Enum.IsDefined(p.Reactions.Failure) || !double.IsFinite(p.Reactions.CoverSeconds) || p.Reactions.CoverSeconds < 0)
            return E("invalid_parameters","program","Проверьте допуски, время и реакции.","Используйте конечные координаты, RadiusM > 0 и опубликованные режимы.");
        bool Finite(Point point) => double.IsFinite(point.X) && double.IsFinite(point.Y);
        if (p.Destination is { } to && !Finite(to) || p.Route.Any(x => !Finite(x)) || p.ReturnRoute.Any(x => !Finite(x)))
            return E("invalid_point","route","Неконечные координаты.","Задайте координаты в метрах.");
        if (p.Kind == OperatorProgramKind.Patrol && p.Route.Distinct().Count() < 2)
            return E("route_too_short","route","Для патруля нужны две разные точки.","Добавьте точку либо выберите Move.");
        if (p.Kind is OperatorProgramKind.Move or OperatorProgramKind.HoldArea or OperatorProgramKind.Land or
            OperatorProgramKind.CarryCargo or OperatorProgramKind.Tow && p.Destination == null)
            return E("destination_required","destination","Не задана точка.","Укажите Destination.");
        if (p.Kind == OperatorProgramKind.DeliverFlag && (p.Destination == null && p.Route.Length == 0 || p.ReturnRoute.Length == 0))
            return E("flag_route_required","route","Для доставки нужны явные подход и возврат.","Задайте Route/Destination и ReturnRoute.");
        if (p.Kind is OperatorProgramKind.Follow or OperatorProgramKind.EscortFlag && string.IsNullOrWhiteSpace(p.TargetVehicle))
            return E("target_required","targetVehicle","Не задан доступный ориентир.","Укажите TargetVehicle из доступных сведений.");
        if (p.Kind is OperatorProgramKind.Observe or OperatorProgramKind.Configure or OperatorProgramKind.UsePayload or
            OperatorProgramKind.CarryCargo or OperatorProgramKind.Tow && string.IsNullOrWhiteSpace(p.Part))
            return E("part_required","part","Не выбран прибор или объект.","Укажите Part из состава сборки.");
        if (p.Kind == OperatorProgramKind.Mechanism && p.Mechanical == null || p.Kind == OperatorProgramKind.Relay && p.Remote == null ||
            p.Kind is OperatorProgramKind.Service or OperatorProgramKind.Supply && p.Stock == null ||
            p.Kind is OperatorProgramKind.TakeOff or OperatorProgramKind.Land or OperatorProgramKind.CarrierOperation && p.Flight == null)
            return E("operation_required","program","Не заданы параметры операции.","Смотрите параметры программы в help.");
        if (p.Flight is { } flight && (!Enum.IsDefined(flight.Mode) || !Enum.IsDefined(flight.Launch) ||
            !double.IsFinite(flight.Speed) || flight.Speed < 0 || !double.IsFinite(flight.Climb)) ||
            p.Mechanical is { } mechanical && (!Enum.IsDefined(mechanical.Action) || string.IsNullOrWhiteSpace(mechanical.PartId) ||
                !double.IsFinite(mechanical.Target)) || p.Remote is { } remote && string.IsNullOrWhiteSpace(remote.Part))
            return E("invalid_operation","program","Проверьте режим и параметры функции.","Используйте поддерживаемый режим, конечные значения и известный Part.");
        if (p.Kind == OperatorProgramKind.Land && p.Flight!.Climb >= 0)
            return E("descent_required","flight.climb","Посадка требует снижения.","Задайте отрицательную скорость снижения в м/с.");
        if (p.Flight is { Launch: LaunchAction.Receive } receive &&
            (p.Kind != OperatorProgramKind.CarrierOperation || receive.ReceiveMount is not { } mount ||
                string.IsNullOrWhiteSpace(mount.Carrier) || string.IsNullOrWhiteSpace(mount.Cradle) || !mount.Offset.Finite() ||
                !double.IsFinite(mount.MaxMassKg) || mount.MaxMassKg <= 0 || !double.IsFinite(mount.MaxSizeM) || mount.MaxSizeM <= 0 ||
                receive.Speed != 0 || receive.Climb != 0))
            return E("receive_mount_required","flight.receiveMount","Для приёма нужны точный дескриптор крепления и нулевые Speed/Climb.","Выберите неизменённый CarrierMounts из capabilities и физически верните аппарат до запроса приёма.");
        if (p.Flight?.ReceiveMount != null && p.Flight.Launch != LaunchAction.Receive)
            return E("unexpected_receive_mount","flight.receiveMount","Крепление приёма указано для другой операции.","Используйте CarrierOperation с Launch=Receive либо уберите ReceiveMount.");
        if (p.Kind == OperatorProgramKind.Land && p.Flight!.Launch != LaunchAction.None)
            return E("landing_launch_conflict","flight.launch","Снижение не является операцией выпуска или старта.","Для Land задайте Launch=None.");
        if (p.Stock is { } stock && (string.IsNullOrWhiteSpace(stock.Id) || string.IsNullOrWhiteSpace(stock.Warehouse) ||
            string.IsNullOrWhiteSpace(stock.Item) || string.IsNullOrWhiteSpace(stock.Recipient) || stock.Quantity <= 0))
            return E("invalid_stock_request","stock","Нужны номер заявки, склад, позиция, получатель и положительное количество.","Выберите разрешённую складскую позицию и реального получателя.");
        return null;
    }

    public static IReadOnlyList<OperatorProgramCapability> For(ActorView view, string vehicle)
    {
        var state = State(view, vehicle);
        var hardware = view.OperatorEquipment.FirstOrDefault(e => e.Vehicle == vehicle);
        bool Controlled(FunctionKind f) => view.Controls.Any(c => c.Vehicle == vehicle && c.Function == f && c.Actor != null &&
            view.Permissions.Any(p => p.Allowed && p.Key == new PermissionKey(c.Actor,PermissionKind.Candidate,vehicle,f)));
        return Descriptions.Select(d =>
        {
            var knownOrders = view.OperatorOrders.Concat(view.CommandReports.Select(r => r.Fact?.OperatorOrder).OfType<OperatorOrderRecord>())
                .GroupBy(o => (o.Order.Recipient,o.Order.Id)).Select(rows => rows.MaxBy(o => (o.Order.Revision,o.StatusVersion))!);
            var busy = knownOrders.Where(o => !Terminal(o.Stage) && o.Order.Program is { } p && p.Vehicle == vehicle &&
                Functions(p).Intersect(d.Functions).Any()).Select(o => o.Order.Id).ToList();
            foreach (var sent in view.SentOperatorOrders.Where(s => s.Packet.Order.Program is { } p && p.Vehicle == vehicle &&
                Functions(p).Intersect(d.Functions).Any()))
            {
                var last = view.OperatorReports.Where(r => r.Recipient == sent.Packet.Order.Recipient && r.Id == sent.Packet.Order.Id &&
                    r.Revision == sent.Packet.Order.Revision && r.Stage is not (OperatorOrderStage.Sent or OperatorOrderStage.Delivered))
                    .MaxBy(r => (r.StatusVersion,r.AtUs));
                if (last?.Stage is OperatorOrderStage.Accepted or OperatorOrderStage.Running) busy.Add(sent.Packet.Order.Id);
            }
            bool installed = d.Kind switch
            {
                OperatorProgramKind.TakeOff => hardware?.Flight != null && hardware.Launch != null,
                OperatorProgramKind.Land => hardware?.Flight != null,
                OperatorProgramKind.CarrierOperation => hardware?.Flight != null && hardware.Launch?.Release == true,
                OperatorProgramKind.Observe or OperatorProgramKind.Configure => hardware?.Sensors.Length > 0,
                OperatorProgramKind.FireMode or OperatorProgramKind.UsePayload => hardware?.Payloads.Length > 0,
                OperatorProgramKind.Mechanism => hardware?.Mechanisms.Length > 0,
                OperatorProgramKind.Relay => hardware?.Nodes.Length > 0,
                OperatorProgramKind.Service or OperatorProgramKind.Supply => view.Permissions.Any(p => p.Allowed && p.Key.Kind == PermissionKind.IssueStock),
                OperatorProgramKind.CarryCargo => hardware?.Cargo.Length > 0,
                OperatorProgramKind.Tow => hardware?.Towed.Length > 0,
                OperatorProgramKind.DeliverFlag or OperatorProgramKind.EscortFlag => hardware is { Mobile: true,Flight: null } && view.Objective?.Contest?.Kind == BattleKind.Flag,
                _ => hardware?.Mobile == true
            };
            string? reason = !installed ? hardware == null ? "Нет полученных сведений о комплектации" : "Нет совместимого оборудования или цели" :
                d.Kind == OperatorProgramKind.Stop && hardware?.Flight is { Hover: null } ? "Этот самолёт не поддерживает зависание; задайте полёт или посадку" :
                d.Functions.Any(f => !Controlled(f)) ? "Нет действующего назначения или допуска на функцию" :
                busy.Count > 0 ? "Функция занята известной программой; замена проверяется по приоритету при допуске" :
                state == null && d.Functions.Length > 0 ? "Комплектация известна; свежая готовность ещё не подтверждена" :
                d.Functions.Contains(FunctionKind.Drive) && state?.Drive != true ? "Движение временно недоступно" :
                d.Functions.Contains(FunctionKind.Payload) && state?.Payload != true ? "Нагрузка временно недоступна" : null;
            return new OperatorProgramCapability(d,installed,reason == null,reason) { BusyOrders = [.. busy.Distinct()] };
        }).ToArray();
    }
}
