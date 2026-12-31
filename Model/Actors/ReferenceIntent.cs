using System.Globalization;

namespace Nrtk;

public enum ReferenceSyntax { Command, Text, Invalid, OutsideMap }
public enum ReferenceWait { None, Always, WithoutTask }

public sealed partial class ReferenceProgram
{
    // This is a syntax preview, independent of the actor's role, task and permissions.
    public static IReadOnlyList<(string Phrase, ReferenceSyntax Syntax)> Preview(string text) =>
        ReferenceIntent.Preview(text, null, out _);

    public static IReadOnlyList<(string Phrase, ReferenceSyntax Syntax)> Preview(string text, Terrain terrain) =>
        ReferenceIntent.Preview(text, terrain, out _);

    // Only this text is parsed. None does not rule out an inherited wait,
    // and the preview cannot know which tasks will be active at decision time.
    public static IReadOnlyList<(string Phrase, ReferenceSyntax Syntax)> Preview(string text, Terrain terrain,
        out ReferenceWait wait) => ReferenceIntent.Preview(text, terrain, out wait);

    public static bool CanName(string name) =>
        name.Trim() == name && name.IndexOfAny([';', '\n', '\r']) < 0;

    // A trailing " /" also starts the separator if another field follows.
    public static string? PayloadName(string part, string? load, DeliveryMode mode, bool unique)
    {
        static bool Fits(string name, bool last) => CanName(name) && !name.Contains(" / ") &&
            (last || !name.EndsWith(" /", StringComparison.Ordinal));

        bool drop = mode == DeliveryMode.Drop;
        if (load != null && Fits(part, false) && Fits(load, drop)) return $"{part} / {load}";
        return unique && Fits(part, drop) ? part : null;
    }

    public static KnownTask? SelectTask(ActorBrief brief)
    {
        string? bound = brief.Directive?.TaskId;
        KnownTask? selected = null;
        foreach (var task in brief.Tasks)
            if (task.State == TaskState.Active && (bound == null || bound == task.Id) &&
                (selected == null || task.ChangedUs >= selected.ChangedUs))
                selected = task;
        return selected;
    }
}

// Only the program interprets the three sources. Free text remains part of the actor's input.
internal sealed class ReferenceIntent
{
    public PositionRole Position { get; private set; }
    public MissionRole Mission { get; private set; }
    private bool explicitRoute, explicitPayload, waypointActive;
    public List<Point> Approach { get; } = [];
    public List<Point> Return { get; } = [];
    public bool RepeatRoute { get; private set; }
    private string? waypointSource;
    public bool FollowWaypoints => (Approach.Count > 0 || Return.Count > 0) && !Wait && !explicitRoute &&
        (Task == null || waypointSource == $"task/{Task.Id}" || waypointSource == "directive") &&
        Vehicle == null && Device == null && Work == null && Change == null && DelegateTo == null && !Cancel;
    public bool PositionRoute => Position != PositionRole.None && !waypointActive && !Wait && !explicitRoute && Task == null &&
        Vehicle == null && Device == null && Work == null && Change == null && DelegateTo == null && !Cancel;
    public bool MissionRoute => Mission != MissionRole.None && !Wait && !explicitRoute && Task == null &&
        Vehicle == null && Device == null && Work == null && Change == null && DelegateTo == null && !Cancel;
    public void PositionDestination(Point point) => Destination = point;
    public void MissionDestination(Point point)
    {
        Destination = point;
        Ground = null;
    }
    public void WaypointDestination(Point point)
    {
        Destination = point;
        HasRoute = waypointActive = true;
        Ground = GroundOrder.Go;
    }
    public KnownTask? Task { get; }
    public string? Vehicle { get; private set; }
    public (string Slot, long Revision)? Order { get; private set; }
    public Request? Device { get; private set; }
    public Transform3? Work { get; private set; }
    public bool HasRoute { get; private set; } = true;
    public GroundOrder? Ground { get; private set; }
    public Point Destination { get; private set; }
    private ReferenceWait wait;
    public bool Wait => wait == ReferenceWait.Always || wait == ReferenceWait.WithoutTask && Task == null;
    public bool UsePayload { get; private set; } = true;
    public string? DelegateTo { get; private set; }
    public bool Cancel { get; private set; }
    public string? ReportTo { get; private set; }
    public string? Supply { get; private set; }
    public (FunctionKind Function, string Vehicle, string Candidate)? Change { get; private set; }
    private bool followReport;

    public ReferenceIntent(ActorView view, AssignedTask assignment)
    {
        var brief = view.Brief;
        // Only the carrier knows it should turn home. A dropped flag is public.
        // A route in the charter, task or player directive still takes precedence.
        Destination = view.Objective?.Contest switch
        {
            { Kind: BattleKind.Flag, Carrying: true, Home: { } home } => home,
            { Kind: BattleKind.Flag, Progress.DroppedAt: { } point }
                when brief.Role is ActorRole.Operator or ActorRole.Onboard &&
                    view.Objective.Vehicles.Contains(assignment.Vehicle) => point,
            _ => assignment.Destination
        };
        Task = ReferenceProgram.SelectTask(brief);

        Read(brief.Charter.Text, assignment.Vehicle, "charter", brief.Charter.Revision);
        if (Task != null)
        {
            Read(Task.Text, assignment.Vehicle, $"task/{Task.Id}", Task.Revision);
            if (Task.Destination is { } point)
            {
                Destination = point;
                HasRoute = true;
                explicitRoute = waypointSource != $"task/{Task.Id}";
            }
        }
        if (brief.Directive != null)
            Read(brief.Directive.Text, assignment.Vehicle, "directive", brief.DirectiveRevision);

        if (Position == PositionRole.Scout && !explicitPayload && Device?.Function != FunctionKind.Payload && Work == null)
            UsePayload = false;

        if (!followReport || Wait) return;
        // The recipient only knows the original estimate. Delivery never refreshes its age.
        Contact? latest = null;
        for (int i = view.Inbox.Count - 1; i >= 0; i--)
        {
            var note = view.Inbox[i];
            if (view.NowUs - note.ReceivedUs >= assignment.MaxAgeUs) break;
            if (note.Forwarded is { Environmental: false } mark && view.NowUs - mark.SampleUs < assignment.MaxAgeUs &&
                (latest == null || mark.SampleUs > latest.SampleUs)) latest = mark;
        }
        if (latest == null) wait = ReferenceWait.Always;
        else Destination = latest.Estimate;
    }

    private ReferenceIntent() { }

    internal static IReadOnlyList<(string, ReferenceSyntax)> Preview(string text, Terrain? terrain, out ReferenceWait wait)
    {
        List<(string, ReferenceSyntax)> phrases = [];
        var intent = new ReferenceIntent();
        intent.Read(text, "", "", 0, phrases, terrain);
        wait = intent.wait;
        return phrases;
    }

    private void Read(string text, string primary, string slot, long revision,
        List<(string, ReferenceSyntax)>? preview = null, Terrain? terrain = null)
    {
        void Route(GroundOrder mode, bool report = false)
        {
            explicitRoute = true;
            Ground = mode;
            HasRoute = true;
            followReport = report;
            Device = null;
            Work = null;
            Order = mode is GroundOrder.Stop or GroundOrder.Off ? (slot, revision) : null;
        }

        void Operate(MechanicalCommand command)
        {
            Work = null;
            Device = new(FunctionKind.Mechanics, default) { Mechanical = command };
            Order = (slot, revision);
        }

        if (text.Length == 0) return;
        var parts = text.Split([';', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (parts.Any(p => p.StartsWith("Через точку ", StringComparison.OrdinalIgnoreCase) ||
            p.StartsWith("Обратно через точку ", StringComparison.OrdinalIgnoreCase)))
        {
            Approach.Clear();
            Return.Clear();
            RepeatRoute = false;
            waypointSource = slot;
        }
        foreach (string phrase in parts)
        {
            var syntax = ReferenceSyntax.Command;
            switch (phrase.ToLowerInvariant())
            {
                case "жди": wait = ReferenceWait.Always; break;
                case "действуй": wait = ReferenceWait.None; break;
                case "жди задачи": wait = ReferenceWait.WithoutTask; break;
                case "без воздействия": UsePayload = false; explicitPayload = true; break;
                case "воздействуй": UsePayload = true; explicitPayload = true; break;
                case "оспаривай позицию": Position = PositionRole.Contest; break;
                case "разведывай позицию": Position = PositionRole.Scout; break;
                case "поддерживай позицию": Position = PositionRole.Support; break;
                case "доставляй флаг": Mission = MissionRole.Courier; break;
                case "сопровождай флаг": Mission = MissionRole.Escort; break;
                case "перехватывай флаг": Mission = MissionRole.Interceptor; break;
                case "ищи противника": Mission = MissionRole.Hunter; break;
                case "сохраняй машину": Mission = MissionRole.Survivor; break;
                case "повторяй маршрут": RepeatRoute = true; break;
                case "к отметке": Route(GroundOrder.Go, report: true); break;
                case "остановись": Route(GroundOrder.Stop); break;
                case "выключи привод": Route(GroundOrder.Off); break;
                case "отмени поручение": Cancel = true; break;
                default:
                    string? After(string prefix) => phrase.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
                        ? phrase[prefix.Length..].Trim() : null;
                    if (After("Машина ") is { } selected)
                    {
                        explicitRoute = true;
                        // Never redirect a different vehicle to the previous task's point.
                        if (selected != (Vehicle ?? primary))
                        {
                            HasRoute = followReport = false;
                            Ground = null;
                            Device = null;
                            Work = null;
                            Order = null;
                        }
                        Vehicle = selected;
                    }
                    else if ((After("Через точку ") ?? After("Обратно через точку ")) is { } waypoint)
                    {
                        if (waypoint.Split(' ', StringSplitOptions.RemoveEmptyEntries) is not [var x, var y] ||
                            !Number(x, out double a) || !Number(y, out double b))
                        {
                            wait = ReferenceWait.Always;
                            syntax = ReferenceSyntax.Invalid;
                            break;
                        }
                        var target = new Point(a, b);
                        (phrase.StartsWith("Обратно", StringComparison.OrdinalIgnoreCase) ? Return : Approach).Add(target);
                        if (terrain != null && !terrain.Contains(target)) syntax = ReferenceSyntax.OutsideMap;
                        Route(GroundOrder.Go);
                        explicitRoute = false;
                    }
                    else if ((After("К точке ") ?? After("Задним ходом к точке ")) is { } point)
                    {
                        if (point.Split(' ', StringSplitOptions.RemoveEmptyEntries) is not [var x, var y] ||
                            !Number(x, out double a) || !Number(y, out double b))
                        {
                            wait = ReferenceWait.Always;
                            syntax = ReferenceSyntax.Invalid;
                            break;
                        }
                        Destination = new(a, b);
                        if (terrain != null && !terrain.Contains(Destination)) syntax = ReferenceSyntax.OutsideMap;
                        Route(phrase.StartsWith("Задним", StringComparison.OrdinalIgnoreCase)
                            ? GroundOrder.Reverse : GroundOrder.Go);
                    }
                    else if ((After("Сбрось ") ?? After("Примени ")) is { } instruction)
                    {
                        bool drop = phrase.StartsWith("Сбрось", StringComparison.OrdinalIgnoreCase);
                        string[] fields = instruction.Split(" / ", StringSplitOptions.TrimEntries);
                        int names = fields.Length - (drop ? 0 : 1);
                        var request = new Request(FunctionKind.Payload, default);
                        if (!drop && fields[^1].Split(' ', StringSplitOptions.RemoveEmptyEntries) is [var ex, var ey, var ez] &&
                            Number(ex, out double tx) && Number(ey, out double ty) && Number(ez, out double tz))
                            request = request with { Target = new(tx, ty), TargetZ = tz };
                        if (names is < 1 or > 2 || fields.Any(string.IsNullOrEmpty) || !drop && request.TargetZ == null)
                        {
                            wait = ReferenceWait.Always;
                            syntax = ReferenceSyntax.Invalid;
                            break;
                        }
                        Work = null;
                        Device = request with { Part = fields[0], Load = names == 2 ? fields[1] : null };
                        Order = (slot, revision);
                    }
                    else if (After("Работай ")?.Split(' ', StringSplitOptions.RemoveEmptyEntries) is
                        [var east, var north, var height] && Number(east, out double px) &&
                        Number(north, out double py) && Number(height, out double pz))
                    {
                        Device = null;
                        Ground = null;
                        Work = new(px, py, pz);
                        Order = (slot, revision);
                        UsePayload = true;
                    }
                    else if ((After("Включи датчик ") ?? After("Выключи датчик ")) is { } part)
                    {
                        Work = null;
                        bool enable = phrase.StartsWith("Включи", StringComparison.OrdinalIgnoreCase);
                        Device = new(FunctionKind.Camera, default) { Sensor = new(part, enable) };
                        Order = (slot, revision);
                    }
                    else if (After("Перемести ") is { } move)
                    {
                        int last = move.LastIndexOf(' ');
                        if (last > 0 && Number(move[(last + 1)..], out double target))
                            Operate(new(move[..last].TrimEnd(), MechanicalAction.Move, target));
                        else
                        {
                            wait = ReferenceWait.Always;
                            syntax = ReferenceSyntax.Invalid;
                        }
                    }
                    else if (After("Освободи ") is { } release) Operate(new(release, MechanicalAction.Release));
                    else if (After("Установи ") is { } place) Operate(new(place, MechanicalAction.Place));
                    else if (After("Отмени операцию ") is { } stop) Operate(new(stop, MechanicalAction.Cancel));
                    else if (After("Поручи ") is { } recipient)
                    {
                        DelegateTo = recipient;
                        Cancel = false;
                    }
                    else if (After("Доложи ") is { } address) ReportTo = address;
                    else if (After("Запроси ") is { } supply) Supply = supply;
                    else if (After("Передай ")?.Split(' ', 2) is [var kind, var to] &&
                        to.Split('/', 2, StringSplitOptions.TrimEntries) is [var vehicle, var candidate])
                    {
                        FunctionKind? function = kind.ToLowerInvariant() switch
                        {
                            "движение" => FunctionKind.Drive,
                            "нагрузку" => FunctionKind.Payload,
                            "узлы" => FunctionKind.Controller,
                            "датчики" => FunctionKind.Camera,
                            "механизмы" => FunctionKind.Mechanics,
                            _ => null
                        };
                        if (function != null) Change = (function.Value, vehicle, candidate);
                        else syntax = ReferenceSyntax.Text;
                    }
                    else syntax = ReferenceSyntax.Text;
                    break;
            }
            preview?.Add((phrase, syntax));
        }
    }

    private static bool Number(string value, out double number) =>
        double.TryParse(value.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out number) &&
        double.IsFinite(number);
}
