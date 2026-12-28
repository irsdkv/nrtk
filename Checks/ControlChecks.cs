namespace Nrtk;

static class ControlChecks
{
    private const FunctionKind Drive = FunctionKind.Drive;
    private const string Vehicle = "Атлас", A = "Альфа", B = "Борис", Chief = "Старший";
    private static readonly PermissionKey Candidate = new(B, PermissionKind.Candidate, Vehicle, Drive);
    private static readonly PermissionKey Manager = new(Chief, PermissionKind.ManageFunction, Vehicle, Drive);

    private sealed class Orders(Func<string, long, ActorAction[]> actions) : IActorProgram
    {
        public ValueTask<ProgramReply> DecideAsync(ProgramCall call, CancellationToken token) =>
            ValueTask.FromResult(new ProgramReply(actions(call.Id.Actor, call.Id.Cycle), "Проверка смены"));
    }

    private static string Read(string name) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Scenario", name));

    private static Scenario Profile()
    {
        var s = Scenario.Read<Scenario>(Read("pass.json"));
        var a = s.Actors[0] with { Local = true, Program = new("control", "1", External: true) };
        var b = a with { Actor = B, CanDrive = false, CanUsePayload = false };
        return s with
        {
            DurationUs = 12_000_000,
            Actors = [a, b, b with { Actor = Chief }, s.Actors[1] with { Local = true, Program = a.Program }],
            Permissions = [new(Candidate), new(Manager)],
            PermissionAdmins = [new(Chief, Candidate), new(A, Manager)]
        };
    }

    private static Episode Start(Scenario s, Orders orders, string? save = null)
    {
        var e = save == null ? Episode.Load(Read("catalog.json"), Scenario.Write(s)) : Episode.Resume(save);
        foreach (var a in s.Actors) e.Bind(a.Actor, orders);
        return e;
    }

    private static ActorAction Transfer(long number, string? next) =>
        new() { Handover = new(Vehicle, Drive, number, next) };
    private static ActorAction Change(PermissionKey key, long revision, bool allow) =>
        new() { PermissionChange = new(key, revision, allow) };
    private static ActorAction Move() => new() { Command = new(Drive, new(61, 78)) };

    public static void Run()
    {
        var s = Profile().ExplicitControl();
        // A's old command and two competing requests arrive in the same group.
        // Only the first valid handover wins. A's prior accepted motion survives.
        using var local = Start(s, new((actor, cycle) => (actor, cycle) switch
        {
            (A, 1 or 2) => [Move()],
            (Chief, 2) => [Transfer(1, B), Transfer(1, null)],
            _ => []
        }));
        local.Advance(2);
        var position = local.Machines[0].Pose.Position;
        local.Advance(2);
        Check.That(local.AssignmentsFor(Vehicle) is { Drive: { Actor: B, Number: 2 }, Payload.Actor: A } &&
            local.Events.Count(e => e.Kind == "assignment") == 1 &&
            local.Events.Any(e => e.Kind == "control-refused") &&
            local.EventsFor(Chief).Any(e => e.Kind == "control-answer" && e.Detail.Contains("Номер назначения")) &&
            local.Events.Any(e => e.Kind == "refused" && e.Detail.Contains("Назначение")) &&
            local.Events.Count(e => e.Kind == "accepted") == 1 && local.Machines[0].Pose.Position != position,
            "Same-boundary orders use the new assignment, without cancelling the old accepted route.");

        MixedReply(s);
        FutureVersions(s);
        HumanShift(s, Candidate);
        HumanShift(s, Manager);
        InFlight(s);
        LostReply(s);
        RevokeFeed(s);
    }

    private static void MixedReply(Scenario profile)
    {
        var manager = new Permission(Manager with { Actor = A });
        using var started = Start(profile with { Permissions = [.. profile.Permissions, manager] },
            new((actor, cycle) => actor == A && cycle == 1 ? [Move(), Transfer(1, null)] : []));
        started.Advance(1);
        using var saved = Episode.Resume(started.Snapshot());
        var events = saved.Events;
        var decision = events.Single(e => e.Source == A && e.Kind == "decision");
        var request = events.Single(e => e.Kind == "control-request");
        var receipt = events.Single(e => e.Kind == "control-received");
        var release = events.Single(e => e.Kind == "assignment");
        var command = events.Single(e => e.Request != null);
        Check.That(decision.Order < request.Order && request.Order < receipt.Order && request.CommandId == receipt.CommandId &&
            receipt.Order < release.Order && release.Order < command.Order && command.Request!.Assignment == 1 &&
            command.Order < events.Single(e => e.Kind == "refused" && e.CommandId == command.CommandId).Order &&
            !events.Any(e => e.Kind == "accepted") && saved.AssignmentsFor(Vehicle).Drive is { Actor: null, Number: 2 },
            "A local release follows its decision and takes effect before the same reply's sole command.");
    }

    private static void FutureVersions(Scenario profile)
    {
        using var e = Start(profile, new((actor, cycle) => (actor, cycle) switch
        {
            (Chief, 1) => [Transfer(1, B), Transfer(2, A)],
            (Chief, 2) => [Transfer(2, A), Change(Candidate, 1, false), Change(Candidate, 2, true)],
            (Chief, 3) => [Change(Candidate, 2, true)],
            _ => []
        }));
        e.Advance(1);
        Check.That(e.AssignmentsFor(Vehicle).Drive is { Actor: B, Number: 2 } &&
            e.EventsFor(Chief).Count(x => x.Kind == "action-refused") == 1,
            "A second action cannot predict the next assignment before the manager learns it.");
        e.Advance(1);
        Check.That(e.AssignmentsFor(Vehicle).Drive is { Actor: A, Number: 3 } &&
            e.Permissions.Single(p => p.Key == Candidate) is { Allowed: false, Revision: 2 } &&
            e.EventsFor(Chief).Count(x => x.Kind == "action-refused") == 2,
            "The next decision knows assignment 2, but cannot use the revision created during its own actions.");
        e.Advance(1);
        Check.That(e.Permissions.Single(p => p.Key == Candidate) is { Allowed: true, Revision: 3 },
            "A manager may use the delivered revision on the next decision.");
    }

    private static void HumanShift(Scenario profile, PermissionKey withdraw)
    {
        var s = profile with
        {
            Actors = [.. profile.Actors.Select(a => a.Actor == B ? a with { Human = true } : a)],
            People = [new(B, profile.Actors[0].Side, true, true, .3, .1, Vehicle)],
            HandoverUs = 2_500_000
        };
        string admin = withdraw == Candidate ? Chief : A;
        var orders = new Orders((actor, cycle) =>
        {
            if (actor == admin && cycle == 2) return [Change(withdraw, 1, false)];
            if (actor == admin && cycle == 3) return [Change(withdraw, 1, true), Change(withdraw, 2, true)];
            if (actor != Chief) return [];
            return cycle switch
            {
                1 or 5 => [Transfer(1, B)],
                9 => [Change(Candidate, withdraw == Candidate ? 3 : 1, false)],
                10 => [Change(Candidate, withdraw == Candidate ? 4 : 2, true)],
                _ => []
            };
        });
        using var ineligible = Start(s with { People = [s.People[0] with { Operator = false }] }, orders);
        ineligible.Advance(1);
        Check.That(ineligible.Preparations.Count == 0 && ineligible.Events.Any(x =>
            x.Kind == "control-refused" && x.Detail.Contains("квалификац")),
            "Candidate permission alone does not qualify a technician for operator duty.");
        using var original = Start(s, orders);
        original.Advance(1);
        using var e = Start(s, orders, original.Snapshot());
        e.Advance(5);
        Check.That(e.AssignmentsFor(Vehicle).Drive is { Actor: A, Number: 1 } &&
            e.Preparations is [{ StartedUs: 5_000_000, DueUs: 7_500_000 }] &&
            e.Events.Any(x => x.Kind == "control-refused" && x.Detail.Contains("Редакция")),
            "Regrant cannot revive cancelled preparations or let a delayed grant overwrite a withdrawal.");
        using var resumed = Start(s, orders, e.Snapshot());
        resumed.RunToEnd();
        Check.That(resumed.People.Single() is { OnMapWorkUs: 5_000_000, WaitUs: 7_000_000, EffortUs: 3_875_000,
            Duty: Duty.Waiting, Fatigue: > .3, SleepDebt: > .1 },
            "Cancelled preparation, completed preparation and the held post all cost time without resetting fatigue.");
        Check.That(resumed.Events.Where(x => x.Kind == "assignment").Select(x => x.TimeUs)
            .SequenceEqual([7_500_000L, 9_000_000L]) && resumed.AssignmentsFor(Vehicle).Drive is { Actor: null, Number: 3 } &&
            resumed.Permissions.Single(p => p.Key == Candidate).Allowed,
            "Save preserves work progress. Withdrawing the holder releases once. Regrant alone cannot reassign.");
    }

    private static Scenario OneWay(Scenario s, string remote, long delay) => s with
    {
        Actors = [.. s.Actors.Select(a => a.Actor == remote ? a with { Local = false } : a)],
        Links = [new("up", remote, Vehicle, ["radio"], 512, delay)],
        Resources = [new("radio", 512)],
        Mail = new(MessageBytes: 64, LifetimeUs: 6_000_000, RetryUs: 1_000_000)
    };

    private static void InFlight(Scenario s)
    {
        using var e = Start(OneWay(s, A, 3_000_000), new((actor, cycle) => (actor, cycle) switch
        {
            (A, 1) => [Move()],
            (Chief, 2) => [Transfer(1, B)],
            (Chief, 3) => [Transfer(2, A)],
            _ => []
        }));
        e.RunToEnd();
        Check.That(e.AssignmentsFor(Vehicle).Drive is { Actor: A, Number: 3 } &&
            e.Events.Any(x => x.Kind == "refused" && x.TimeUs > 3_000_000 && x.Detail.Contains("Назначение")) &&
            e.View(A).Controls.Single(x => x.Function == Drive).Number == 1,
            "A → B → A cannot refresh A's in-flight command or reveal the new assignment over a broken return path.");
    }

    private static void RevokeFeed(Scenario profile)
    {
        var key = new PermissionKey(B, PermissionKind.Telemetry, B, Scope: Vehicle);
        var s = OneWay(profile, Chief, 500_000) with { PermissionAdmins = [new(Chief, key)] };
        var orders = new Orders((actor, cycle) => actor == Chief && cycle == 1 ? [Change(key, 1, false)] : []);
        using var started = Start(s, orders);
        started.Advance(1);
        var first = started.View(B);
        started.Advance(1);
        using var e = Start(s, orders, started.Snapshot());
        e.Advance(2);
        Check.That(first.Self != null && e.View(B).Self == first.Self && e.View(A).Self!.SampleUs > first.Self.SampleUs &&
            e.View(B).Permissions.Single(p => p.Key == key) is { Allowed: false, Revision: 2 } &&
            e.View(Chief).Permissions.Single(p => p.Key == key) is { Allowed: true, Revision: 1 } &&
            e.View(B).Permissions.Single(p => p.Key == Candidate).Allowed,
            "Revocation at the reader blocks new telemetry only. A disconnected administrator cannot read the new revision.");
    }

    private static void LostReply(Scenario profile)
    {
        var s = OneWay(profile, Chief, 50_000);
        var orders = new Orders((actor, cycle) => actor == Chief && cycle == 1
            ? [Transfer(1, B), Transfer(1, null)] : []);
        using var original = Start(s, orders);
        original.Advance(2);
        using var e = Start(s, orders, original.Snapshot());
        e.RunToEnd();
        Check.That(e.AssignmentsFor(Vehicle).Drive is { Actor: B, Number: 2 } &&
            e.View(Chief).Controls.Single().Number == 1 &&
            e.Events.Count(x => x.Kind == "assignment") == 1 && e.Events.Count(x => x.Kind == "control-refused") == 1 &&
            !e.EventsFor(Chief).Any(x => x.Kind == "control-answer") && e.EventsFor(Chief).Any(x => x.Kind == "unconfirmed"),
            "A lost acknowledgement and retries survive a save without repeating or undoing the transfer.");
    }
}
