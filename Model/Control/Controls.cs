namespace Nrtk;

internal sealed partial class Controls
{
    private readonly Scenario scenario;
    private readonly Staff staff;
    private readonly Dictionary<string, ActorProfile> actors;
    private readonly Func<string, BattleUnit> unit;
    private readonly Func<string, string, bool> local;
    private readonly Delivery delivery;
    private readonly Action<Permission> applyData;
    private readonly Func<PermissionKey, bool> readData;
    private readonly Journal journal;
    private readonly Func<long> now;
    private readonly Dictionary<PermissionKey, Permission> rights;
    private readonly FunctionProfile[] initial;
    private readonly List<Preparation> work = [];

    public Controls(Scenario scenario, Func<string, BattleUnit> unit, Func<string, string, bool> local,
        Delivery delivery, Journal journal, Func<long> now, Action<Permission> applyData, Func<PermissionKey, bool> readData, Staff staff)
    {
        this.scenario = scenario;
        this.staff = staff;
        this.unit = unit;
        this.local = local;
        this.delivery = delivery;
        this.journal = journal;
        this.readData = readData;
        this.applyData = applyData;
        this.now = now;
        actors = scenario.Actors.ToDictionary(a => a.Actor);
        (rights, initial) = Resolve(scenario);
        foreach (var f in initial)
        {
            var u = unit(f.Vehicle);
            u.Control = u.Control.With(f.Function, new(1, f.Actor != null, f.Actor));
            staff.Assigned(f.Actor, 1, initial: true);
        }
        foreach (var actor in actors.Keys) known.Add(actor, InitialKnowledge(actor));
    }

    public IEnumerable<Permission> Permissions => rights.Values;
    public IReadOnlyList<Preparation> Preparations => work.AsReadOnly();
    public bool Allowed(PermissionKey key) => rights.GetValueOrDefault(key)?.Allowed == true;
    public long NextUs => work.Count == 0 ? long.MaxValue : work[0].DueUs;

    public string? Rejection(BattleUnit u, Command command)
    {
        if (!actors.TryGetValue(command.Actor, out var author) || command.Vehicle != u.Vehicle ||
            !FunctionProfile.Kinds.Contains(command.Function))
            return "Неизвестный автор, машина или функция";
        var grant = u.Control.For(command.Function);
        if (grant.Actor != command.Actor || grant.Number != command.Assignment ||
            !Allowed(new(command.Actor, PermissionKind.Candidate, command.Vehicle, command.Function)))
            return "Назначение управления недействительно";
        return Operators.Rejection(author with
        {
            Vehicle = u.Vehicle, CanDrive = command.Function == FunctionKind.Drive,
            CanUsePayload = command.Function == FunctionKind.Payload, CanManageNodes = command.Function == FunctionKind.Controller
        }, command, now());
    }

    public void EnsureUnmanaged(string actor, string scope, params PermissionKind[] kinds)
    {
        if (rights.Keys.Any(k => k.Actor == actor && k.Scope == scope && kinds.Contains(k.Kind)))
            throw new InvalidOperationException("Это разрешение меняет назначенный распорядитель.");
    }

    public long? Send(ActorView input, ActorAction action)
    {
        string actor = input.Actor;
        string to;
        // The same reply cannot use a version produced by its earlier actions.
        // Older versions still travel and are checked at the endpoint.
        if (action.Handover is { } h && action.PermissionChange == null &&
            input.Controls.Any(a => a.Vehicle == h.Vehicle && a.Function == h.Function && h.ExpectedNumber <= a.Number))
            to = h.Vehicle;
        else if (action.PermissionChange is { } change && action.Handover == null &&
            input.Administered.Contains(change.Key) &&
            input.Permissions.Any(p => p.Key == change.Key && change.ExpectedRevision <= p.Revision))
            to = change.Key.Endpoint;
        else return null;

        var mail = scenario.Mail;
        return delivery.Send(actor, to, new() { Handover = action.Handover, PermissionChange = action.PermissionChange },
            mail.MessageBytes, mail.LifetimeUs, confirm: true, local: actor == to || local(actor, to));
    }

    public DeliveryResult? Apply(Message message, string recipient)
    {
        if (message.Body.ControlNotice is { } notice)
        {
            Inform(message.Sender, recipient, notice);
            return null;
        }
        string? problem;
        if (message.Body.PermissionChange is { } change && change.Key.Endpoint == recipient)
            problem = Change(message.Sender, change);
        else if (message.Body.Handover is { } request && request.Vehicle == recipient)
            problem = Begin(message.Sender, request, Message.Number(message.Id));
        else return null;

        string reason = problem ?? "Распоряжение принято";
        journal.Add(now(), problem == null ? "control" : "control-refused", recipient,
            $"{message.Sender} · №{Message.Number(message.Id)} · {reason}", message.Id);
        if (problem != null) Refuse(recipient, message.Sender, Message.Number(message.Id), problem);
        return new(new(message.Id, problem == null, reason, now()));
    }

    private static bool IsData(PermissionKey key) => key.Kind is PermissionKind.Telemetry or PermissionKind.Live or
        PermissionKind.BoardRead or PermissionKind.BoardPublish or PermissionKind.BoardEdit;

    private string? Change(string sender, PermissionChange change)
    {
        var key = change.Key;
        if (!scenario.PermissionAdmins.Contains(new(sender, key))) return "Недостаточно полномочий для изменения разрешения";
        var current = rights[key];
        if (current.Revision != change.ExpectedRevision) return "Редакция разрешения изменилась";
        if (key.Function != null && Offline(key.Endpoint)) return "Контроллер недоступен";
        var next = current with { Allowed = change.Allow, Revision = checked(current.Revision + 1) };
        if (IsData(key)) applyData(next);
        rights[key] = next;
        journal.Add(now(), "permission", key.Endpoint, Describe(next));
        Notify(next);
        if (key.Function is { } kind)
        {
            if (!next.Allowed)
            {
                Cancel(p => p.Request.Vehicle == key.Endpoint && p.Request.Function == kind &&
                    (key.Kind == PermissionKind.ManageFunction ? p.Manager : p.Request.Candidate) == key.Actor,
                    "Отозвано полномочие");
                if (key.Kind == PermissionKind.Candidate && unit(key.Endpoint).Control.For(kind).Actor == key.Actor)
                    Assign(key.Endpoint, kind, null);
            }
            else
            {
                SendNotice(key.Endpoint, key.Actor, new(Assignment(key.Endpoint, kind)));
                if (key.Kind == PermissionKind.ManageFunction)
                    foreach (var candidate in rights.Values.Where(p => p.Key.Kind == PermissionKind.Candidate &&
                        p.Key.Endpoint == key.Endpoint && p.Key.Function == kind))
                        SendNotice(key.Endpoint, key.Actor, new(Permission: candidate));
            }
        }
        return null;
    }

    private bool Offline(string vehicle)
    {
        var u = unit(vehicle);
        return u.Unavailable(FunctionKind.Controller, u.Allocate()) != null;
    }

    private string? Check(string sender, Handover h)
    {
        if (!Allowed(new(sender, PermissionKind.ManageFunction, h.Vehicle, h.Function)))
            return "Нет права менять назначение";
        var current = unit(h.Vehicle).Control.For(h.Function);
        if (current.Number != h.ExpectedNumber) return "Номер назначения изменился";
        if (current.Actor == h.Candidate) return "Назначение уже действует";
        if (h.Candidate != null && !Allowed(new(h.Candidate, PermissionKind.Candidate, h.Vehicle, h.Function)))
            return "Нет допуска кандидата";
        if (Offline(h.Vehicle)) return "Контроллер недоступен";
        return null;
    }

    private bool Human(string? actor) => actor != null && actors[actor].Human;

    private string? Begin(string sender, Handover h, long number)
    {
        if (Check(sender, h) is { } error) return error;
        if (Human(h.Candidate) && staff.Prepare(h.Candidate!, scenario.HandoverUs) is { } problem)
            return problem;
        if (Human(h.Candidate) || Human(unit(h.Vehicle).Control.For(h.Function).Actor))
        {
            var p = new Preparation(sender, h, now(), checked(now() + scenario.HandoverUs), number);
            work.Add(p);
            journal.Add(now(), "preparation", h.Vehicle,
                $"{Describe(p)} · подготовка до {p.DueUs / 1e6:0.######} с");
        }
        else Assign(h.Vehicle, h.Function, h.Candidate);
        return null;
    }

    // Simultaneous completions follow receipt order. Finishing the first valid
    // handover invalidates all other requests referring to that assignment.
    public void Advance()
    {
        while (work.Count != 0 && work[0].DueUs <= now())
        {
            var p = work[0];
            work.RemoveAt(0);
            if (Check(p.Manager, p.Request) is { } error)
                Cancelled(p, error);
            else if (Human(p.Request.Candidate) && !staff.Prepared(p.Request.Candidate!))
                Cancelled(p, "Кандидат недоступен");
            else Assign(p.Request.Vehicle, p.Request.Function, p.Request.Candidate);
        }
    }

    private void Cancel(Predicate<Preparation> matches, string cause)
    {
        foreach (var p in work.FindAll(matches))
            Cancelled(p, cause);
        work.RemoveAll(matches);
    }

    private void Cancelled(Preparation p, string cause)
    {
        if (Human(p.Request.Candidate)) staff.Release(p.Request.Candidate!);
        journal.Add(now(), "handover-refused", p.Request.Vehicle, $"{Describe(p)} · {cause}");
        Refuse(p.Request.Vehicle, p.Manager, p.RequestNumber, cause);
    }

    public void SetControl(string vehicle, FunctionKind kind, bool active)
    {
        var original = initial.Single(f => f.Vehicle == vehicle && f.Function == kind);
        if (unit(vehicle).Control.For(kind).Active == active) return;
        if (active && (original.Actor == null || !Allowed(new(original.Actor, PermissionKind.Candidate, vehicle, kind))))
            throw new InvalidOperationException("Нет допуска исходного управляющего.");
        if (active && Human(original.Actor) && !staff.CanAct(original.Actor!))
            throw new InvalidOperationException("Исходный управляющий недоступен.");
        Assign(vehicle, kind, active ? original.Actor : null, intervention: true);
    }

    // Changing the source only affects *new* admissions. Accepted motion and
    // flight modes, pending effects and node work continue on their own clocks.
    private void Assign(string vehicle, FunctionKind kind, string? actor, bool intervention = false)
    {
        var u = unit(vehicle);
        var old = u.Control.For(kind);
        u.Control = u.Control.With(kind, new(checked(old.Number + 1), actor != null, actor));
        staff.Assigned(old.Actor, -1);
        staff.Assigned(actor, 1);
        if (Human(actor)) staff.Release(actor!);
        var assignment = Assignment(vehicle, kind);
        journal.Add(now(), intervention ? "intervention" : "assignment", vehicle, Describe(assignment));
        Cancel(p => p.Request.Vehicle == vehicle && p.Request.Function == kind, "Номер назначения изменился");
        if (!intervention) Notify(assignment);
    }

    private FunctionAssignment Assignment(string vehicle, FunctionKind kind)
    {
        var grant = unit(vehicle).Control.For(kind);
        return new(vehicle, kind, grant.Actor, grant.Number);
    }

    private static string Describe(Preparation p) => $"{p.Manager} · {FunctionProfile.Label(p.Request.Function)} " +
        $"№{p.Request.ExpectedNumber} → {p.Request.Candidate ?? "никто"}";

    private static string Describe(FunctionAssignment f) =>
        $"{FunctionProfile.Label(f.Function)} · назначение №{f.Number} · {f.Actor ?? "никто"}";

    private static string Describe(Permission p) =>
        $"{p.Key.Actor} · {Permission.Label(p.Key.Kind)} · " +
        $"{(p.Key.Function is { } kind ? FunctionProfile.Label(kind) : p.Key.Scope ?? p.Key.Endpoint)} · " +
        $"редакция {p.Revision} · {(p.Allowed ? "разрешено" : "отозвано")}";
}
