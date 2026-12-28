namespace Nrtk;

static class ActorsChecks
{
    public static void Run()
    {
        var profile = new ActorProfile("A", "op", "car", new(50, 30), true, true, 3_000_000, false);
        var command = new Command(1, "op", "car", FunctionKind.Payload, new(80, 30), 10, 20);
        Check.That(Operators.Rejection(profile, command, 19) is null &&
            Operators.Rejection(profile, command, 20) is not null &&
            Operators.Rejection(profile, command with { Actor = "other" }, 19) is not null &&
            Operators.Rejection(profile, command with { Vehicle = "other" }, 19) is not null &&
            Operators.Rejection(profile, command with { Function = FunctionKind.Radio }, 19) is not null &&
            Operators.Rejection(profile with { CanUsePayload = false }, command, 19) is not null,
            "On arrival, reject expired, misaddressed and unauthorized commands.");

        var self = new Telemetry("car", 1, 1_000_000, new(profile.Destination, 0), 100, 2, true, true, true, null);
        var contact = new Contact("car", 1_000_000, new(81, 32), 1);
        var view = new ActorView("op", 2_000_000, self, 1_700_000, contact, 1_700_000);
        var action = new Request(FunctionKind.Payload, contact.Estimate);
        Check.That(Operators.Decide(profile, view).Request == action &&
            Operators.Decide(profile, view with { ContactReceivedUs = null }).Request is null &&
            Operators.Decide(profile, view with { Contact = contact with { Environmental = true } }).Request is null &&
            Operators.Decide(profile, view with { Actor = "other" }).Request is null &&
            Operators.Decide(profile, view with { Self = null }).Request is null,
            "Only a personal, delivered observation can supply an action point.");

        var moving = view with { Self = self with { Pose = new(new(10, 30), 0) } };
        Check.That(Operators.Decide(profile, moving).Request == new Request(FunctionKind.Drive, profile.Destination) &&
            Operators.Decide(profile, moving with { NowUs = 4_000_000 }).Request is null &&
            Operators.Decide(profile, view with { NowUs = 4_000_000, Self = self with { SampleUs = 3_000_000 },
                SelfReceivedUs = 3_700_000 }).Request is null,
            "Stale telemetry stops new orders. New telemetry cannot refresh an old contact.");

        var damaged = view with { Self = self with { Payload = false } };
        var depleted = view with { Self = self with { Payload = false, Charges = 0 } };
        Check.That(Operators.Decide(profile, damaged) == new Decision(null, "Нагрузка недоступна") &&
            Operators.Decide(profile, depleted) == new Decision(null, "Заряды закончились") &&
            Operators.Decide(profile, view).Request == action,
            "Distinguish delivered depletion from other failures without changing a frozen earlier view.");
        Reference(profile, moving);
        Secondary(profile, moving);
        Reports();
    }

    private static void Reference(ActorProfile profile, ActorView view)
    {
        Check.That(ReferenceProgram.Preview("Займи позицию, без воздействия.\nБЕЗ воздействия; К точке X Y") is
            [(_, ReferenceSyntax.Text), (_, ReferenceSyntax.Command), (_, ReferenceSyntax.Invalid)],
            "The built-in program recognizes whole instructions, keeps free text and flags an invalid route.");

        const string route = "К точке 200 80; Задним ходом к точке 160 0; К точке X Y; заметка";
        Check.That(ReferenceProgram.Preview(route, new Terrain(Terrain.City)) is
            [(_, ReferenceSyntax.OutsideMap), (_, ReferenceSyntax.Command), (_, ReferenceSyntax.Invalid), (_, ReferenceSyntax.Text)] &&
            ReferenceProgram.Preview(route)[0].Syntax == ReferenceSyntax.Command,
            "An out-of-map waypoint is recognized separately from malformed coordinates and free text.");

        var program = new ReferenceProgram();
        ProgramReply Run(ActorView input, string? previous = "{}") =>
            program.DecideAsync(new(default, input, previous), default).Result;

        var pilot = profile with
        {
            Role = ActorRole.Onboard, Local = true, Charter = "Жди задачи",
            Flight = new(AirMode.Hover, 4, 1, LaunchAction.Vertical), CruiseAltitudeM = 5,
            InitialTasks = [new("route", "Занять точку", profile.Destination)]
        };
        var brief = Organization.Initial(pilot);
        var first = brief.Tasks[0];
        var other = first with { Id = "other", Destination = new(45, 82) };
        var both = brief with { Tasks = [first, other] };
        var amended = first with { Revision = 2, ChangedUs = 1 };
        Check.That(ReferenceProgram.SelectTask(both) == other &&
            ReferenceProgram.SelectTask(both with { Tasks = [amended, other] }) == amended &&
            ReferenceProgram.SelectTask(both with { Directive = new("Действуй", first.Id, TextAuthor.Player, 2) }) == first &&
            ReferenceProgram.SelectTask(both with { Tasks = [first, other with { State = TaskState.Cancelled }] }) == first,
            "The reference task follows a binding or the latest active change, with the last entry winning ties.");
        var self = view.Self! with
        {
            Flight = new(AirMode.Hover, 4, 0, null, false, false, LaunchAction.None, null, null),
            AltitudeM = 5, Guidance = pilot.Destination
        };
        var flight = view with
        {
            Brief = brief, Self = self, Assignment = new(pilot.Side, pilot.Vehicle, default, true, pilot.MaxAgeUs),
            Settings = new(pilot.Flight, pilot.CruiseAltitudeM, null, null),
            Controls = [new("car", FunctionKind.Drive, "op", 1), new("car", FunctionKind.Payload, "op", 2)],
            Permissions = [new(new("op", PermissionKind.Candidate, "car", FunctionKind.Drive)),
                new(new("op", PermissionKind.Candidate, "car", FunctionKind.Payload))]
        };
        var redirect = flight with { Brief = brief with { Directive = new("К точке 45 82", "route", TextAuthor.Player, 1) } };
        var reply = Run(redirect);
        ReferenceProgram.Validate(ProgramSpec.Reference, reply.Memory);
        Check.That(Run(flight).Actions is [{ Command.Function: FunctionKind.Payload }] &&
            reply.Actions is [{ Command: { Flight: not null, Target: { X: 45, Y: 82 } } }] &&
            Run(redirect, reply.Memory).Actions.Length == 0 &&
            Run(redirect with { Controls = [new("car", FunctionKind.Drive, "op", 3)] }, reply.Memory).Actions.Length == 1,
            "A new destination changes an active flight before optional payload use. Suppression remembers the assignment.");
        Check.That(Run(redirect with { Controls = [] }).Actions.Length == 0 &&
            Run(redirect with { Permissions = [] }).Actions.Length == 0 &&
            Run(redirect with { Brief = brief with { Tasks = [] } }).Actions.Length == 0 &&
            Run(flight with { NowUs = 4_000_000 }).Actions.Length == 0,
            "A task cannot replace delivered telemetry, permission or assignment. The personal charter can require a task.");

        var mixed = redirect with { Brief = brief with
            { Directive = new("К точке 45 82; Доложи Штаб", "route", TextAuthor.Player, 1) } };
        var blocked = Run(mixed);
        var reporting = mixed with { Addresses = [new("Штаб")] };
        var requested = Run(reporting);
        Check.That(blocked.Actions.SequenceEqual(reply.Actions) && blocked.Memory == reply.Memory &&
            blocked.Reason == $"{reply.Reason} · Недоступен адрес доклада" &&
            requested.Actions is [{ Command.Function: FunctionKind.Drive }, { Send.Address: "Штаб" }] &&
            requested.Reason == $"{reply.Reason} · Доклад · Штаб" &&
            Run(reporting with { ContactReceivedUs = null }).Reason == reply.Reason &&
            Run(mixed with { Self = null }) is { Actions: [], Reason: "Нет телеметрии назначенной машины · Недоступен адрес доклада" },
            "An independent observation report must not hide the operator's command or the reason for its absence.");
    }

    private static void Secondary(ActorProfile profile, ActorView view)
    {
        const string other = "Другая машина";
        var agent = new ReferenceProgram();
        var load = new DeviceStatus("tool", FunctionKind.Payload, "Свет", 2, 0, null);
        var state = view.Self! with { Vehicle = other, Devices = [load] };
        var mark = view.Contact! with { Source = other, Estimate = new(31, 35) };
        var input = view with
        {
            Assignment = new(profile.Side, profile.Vehicle, profile.Destination, true, profile.MaxAgeUs),
            Settings = new(null, 5, new(49, 61, 0), null),
            Peers = [new(state, 1_900_000)],
            Controls = [new("car", FunctionKind.Drive, "op", 1), new(other, FunctionKind.Drive, "op", 1),
                new(other, FunctionKind.Payload, "op", 1)],
            Permissions = [new(new("op", PermissionKind.Candidate, "car", FunctionKind.Drive)),
                new(new("op", PermissionKind.Candidate, other, FunctionKind.Drive)),
                new(new("op", PermissionKind.Candidate, other, FunctionKind.Payload))]
        };
        ProgramReply Run(ActorView v, string text, string? memory = "{}") =>
            agent.DecideAsync(new(default, v with { Brief = Organization.Initial(profile with { Charter = text }) },
                memory), default).Result;

        string select = $"Машина {other}";
        string route = select + "; К точке 50 30";
        var first = Run(input, "");
        var next = Run(input, route, first.Memory);
        Check.That(first.Actions is [{ Vehicle: "car" }] && next.Actions is [{ Vehicle: other }] &&
            next.Actions[0].Command == first.Actions[0].Command && Run(input, "", next.Memory).Actions.Length == 0 &&
            Run(input, route, next.Memory).Actions.Length == 0 && Run(input, select).Actions.Length == 0 &&
            Run(input, "Машина Нет; К точке 22 44").Actions.Length == 0 &&
            Run(input with { Peers = [] }, route).Actions.Length == 0 &&
            Run(input with { Controls = [input.Controls[0]] }, route).Actions.Length == 0 &&
            Run(input with { Permissions = [input.Permissions[0]] }, route).Actions.Length == 0,
            "Commands, retries and grants belong to a vehicle. A selector alone never copies the primary route or site.");
        var stream = new ReceivedSlice(new(other, 1, mark.SampleUs, []), 1_900_000, mark, 1_900_000);
        var live = input with { Streams = [stream] };
        var use = Run(live, select);
        Check.That(use.Actions is [{ Vehicle: other, Command.Function: FunctionKind.Payload } action] &&
            action.Command.Target == mark.Estimate &&
            Run(live with { NowUs = 4_000_000, Peers = [new(state with { SampleUs = 3_000_000 }, 3_900_000)] },
                select).Actions.Length == 0 && Run(live with { NowUs = 4_000_000 }, route).Actions.Length == 0,
            "A peer uses only its own fresh delivered measurement and telemetry.");
        var moved = live with
        {
            NowUs = 3_000_000, Peers = [new(state with { SampleUs = 2_000_000 }, 2_900_000)],
            Streams = [stream with { LastContact = mark with { Estimate = new(33, 36) } }]
        };
        Check.That(Run(moved, select, use.Memory).Actions.Length == 0 &&
            Run(moved with { Peers = [new(state with { Devices = [load with { BusyUntilUs = 4_000_000 }] }, 2_900_000)] },
                select).Actions.Length == 0 && Run(moved, select).Actions.Length == 1,
            "A new estimate cannot bypass a pending receipt or known recovery on the selected device.");

        var pair = state with { Devices = [load, load with { Part = "spare" }] };
        var one = Run(live with { Peers = [new(pair, 1_900_000)] }, select);
        var updated = moved with { Peers = [new(pair with { SampleUs = 2_000_000 }, 2_900_000)] };
        var two = Run(updated, select, one.Memory);
        Check.That(one.Actions is [{ Command.Part: "tool" }] && two.Actions is [{ Command.Part: "spare" }] &&
            Run(updated with { NowUs = 3_500_000 }, select, two.Memory).Actions.Length == 0,
            "Using the spare must not forget the primary device's outstanding command on a second vehicle.");
    }

    private static void Reports()
    {
        var program = new ReferenceProgram();
        ProgramReply Run(ActorView view, string? memory = "{}") =>
            program.DecideAsync(new(default, view, memory), default).Result;

        ActorView Person(string id, ActorRole role, string charter = "") =>
            new(id, 2_000_000, null, null, null, null)
            {
                Assignment = new("side", "", new(11, 8), false, 3_000_000),
                Brief = Organization.Initial(new ActorProfile("side", id, "", default, false, false, 3_000_000, false)
                    { Role = role, Charter = charter })
            };

        var mark = new Contact("Глаз", 1_000_000, new(41, 9), 2);
        var observer = Person("Дозор", ActorRole.Observer, "Доложи Штаб") with
        {
            Addresses = [new("Штаб")], Streams = [new(new("Глаз", 1, 1_000_000, []), 1_300_000, mark, 1_300_000)]
        };
        var report = Run(observer);
        var other = observer with { Contact = mark with { Source = "Другой", SampleUs = 1_800_000 },
            ContactReceivedUs = 1_900_000 };
        Check.That(Run(other with { Brief = other.Brief with
            { Directive = new("Машина Глаз", null, TextAuthor.Player, 1) } })
            .Actions.Single().Send!.Forwarded == mark && Run(other).Actions.Single().Send!.Forwarded == other.Contact,
            "A report can select its source, while an unqualified report still compares all feeds.");
        var command = Person("Штаб", ActorRole.Commander, "К отметке") with
        {
            Addresses = [new("Группа")],
            Permissions = [new(new("Штаб", PermissionKind.AssignTask, "Группа"))]
        };
        var received = command with
        {
            Inbox = [new(1, "Дозор", 1_500_000, 2_000_000, "Отметка", report.Actions.Single().Send!.Forwarded)]
        };
        var reply = Run(received);
        var wall = mark with { Environmental = true, SampleUs = 1_500_000, Estimate = new(33, 7) };
        var notice = new InboxItem(2, "Дозор", 1_700_000, 2_000_000, "Завал", wall);
        Check.That(Run(observer with { Streams = [observer.Streams[0] with { LastContact = wall }] }).Actions.Length == 0 &&
            Run(command with { Inbox = [notice] }).Actions.Length == 0 &&
            Run(received with { Inbox = received.Inbox.Add(notice) }).Actions.Single().Task?.Destination == mark.Estimate,
            "Environmental reports cannot supply a target or redirect a task following a contact.");
        Check.That(report.Actions.Single().Send!.Forwarded == mark &&
            Run(observer, report.Memory).Actions.Length == 0 && Run(command).Actions.Length == 0 &&
            Run(received with { NowUs = 4_000_000 }).Actions.Length == 0 &&
            Run(received with { Permissions = [] }).Actions.Length == 0 &&
            reply.Actions.Single().Task?.Destination == mark.Estimate && Run(received, reply.Memory).Actions.Length == 0,
            "Delegation needs a delivered fresh estimate and a known grant. Re-reading does not issue duplicate work.");
    }
}
