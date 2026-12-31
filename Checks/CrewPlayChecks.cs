namespace Nrtk;

static class CrewPlayChecks
{
    public static void Run()
    {
        Run(BattleKind.Position);
        Run(BattleKind.Endurance);
    }

    private static void Run(BattleKind kind)
    {
        var program = new ReferenceProgram();
        var profile = new ActorProfile("side", "lead", "car", new(80, 80), true, true, 6_000_000, false)
            { Charter = "Оспаривай позицию" };
        ActorView View(ActorProfile person, Point position, long now = 2_000_000) =>
            new(person.Actor, now, new(person.Vehicle, now, now, new(position, 0), 100, 3, true, true, true, null)
                { Ground = GroundOrder.Stop }, now, null, null)
            {
                Brief = Organization.Initial(person),
                Assignment = new(person.Side, person.Vehicle, person.Destination, person.Local, person.MaxAgeUs),
                Settings = new(null, 5, null, null), DecisionIntervalUs = 1_000_000,
                Objective = new(person.Side, new(100, 80), 16, FunctionKind.Drive, [person.Vehicle], true)
                    { Contest = new(kind, true, 15, new(0)) },
                Controls = [new(person.Vehicle, FunctionKind.Drive, person.Actor, 1),
                    new(person.Vehicle, FunctionKind.Payload, person.Actor, 1)],
                Permissions = [new(new(person.Actor, PermissionKind.Candidate, person.Vehicle, FunctionKind.Drive)),
                    new(new(person.Actor, PermissionKind.Candidate, person.Vehicle, FunctionKind.Payload))]
            };
        ProgramReply Run(ActorView view, string? memory = "{}") =>
            program.DecideAsync(new(default, view, memory), default).Result;
        ReferenceProgram.Validate(ProgramSpec.Reference, "{}");
        Check.That(ReferenceProgram.Preview("Оспаривай позицию; Разведывай позицию; Поддерживай позицию").All(p =>
            p.Syntax == ReferenceSyntax.Command), "The role charters must be recognizable instructions.");

        var start = View(profile, new(20, 80));
        var entering = Run(start);
        var reached = Run(View(profile, profile.Destination, 3_000_000), entering.Memory);
        Check.That(entering.Actions.Single().Command?.Target == profile.Destination &&
            reached.Actions.Single().Command?.Target != profile.Destination &&
            reached.Actions.Single().Command!.Target.DistanceTo(start.Objective!.Center) < start.Objective.RadiusM,
            "A contest role first uses its assigned approach and then enters the public circle.");
        ReferenceProgram.Validate(ProgramSpec.Reference, reached.Memory);

        // Replaying the same frozen call and serialized memory must keep the same meaningful decision.
        var frozen = View(profile, profile.Destination, 3_000_000);
        Check.That(Scenario.Write(Run(frozen, entering.Memory)) == Scenario.Write(reached),
            "Role progress and decisions survive the program-memory save boundary.");

        var stop = start with { Brief = start.Brief with
            { Directive = new("Остановись; Без воздействия", null, TextAuthor.Player, 1), DirectiveRevision = 1 } };
        var route = start with { Brief = stop.Brief with
            { Directive = new("К точке 45 40", null, TextAuthor.Player, 1) } };
        var wait = start with { Brief = stop.Brief with { Directive = new("Жди", null, TextAuthor.Player, 1) } };
        var task = start with { Brief = start.Brief with
            { Tasks = [new("one", "Занять точку", new(44, 30), "chief", "chief", 1, 0, TaskState.Active)] } };
        Check.That(Run(stop).Actions.Single().Command?.Ground == GroundOrder.Stop &&
            Run(route).Actions.Single().Command?.Target == new Point(45, 40) && Run(wait).Actions.Length == 0 &&
            Run(task).Actions.Single().Command?.Target == new Point(44, 30) &&
            Run(start with { Permissions = [] }).Actions.Length == 0 && Run(start with { NowUs = 10_000_000 }).Actions.Length == 0,
            "Player stop, route, wait, assigned task, rights and stale telemetry precede autonomous movement.");

        var scoutProfile = profile with { Actor = "scout", Vehicle = "eye", Charter = "Разведывай позицию; Доложи lead" };
        var scout = View(scoutProfile, profile.Destination) with
            { Addresses = [new("lead")], Contact = new("eye", 2_000_000, new(103, 86), 1), ContactReceivedUs = 2_000_000 };
        var report = Run(scout);
        Check.That(report.Actions.Any(a => a.Send?.Forwarded == scout.Contact) &&
            report.Actions.All(a => a.Command?.Function != FunctionKind.Payload),
            "A scout moves and reports a real personal contact without implicit payload use.");
        var requestedScout = scout with { Brief = scout.Brief with
            { Directive = new("Воздействуй; К точке 80 80", null, TextAuthor.Player, 1) } };
        Check.That(Run(requestedScout).Actions.Any(a => a.Command?.Function == FunctionKind.Payload),
            "An explicit player instruction can authorize a scout's ordinary installed payload.");

        var supportProfile = profile with { Actor = "support", Vehicle = "helper", Charter = "Поддерживай позицию" };
        var reserve = View(supportProfile, supportProfile.Destination);
        var broken = reserve.Self! with { Vehicle = "broken", Drive = false };
        var informed = start with
        {
            Inbox = [new(1, "scout", 2_000_000, 2_000_000, "Отметка", report.Actions.Single(a => a.Send != null).Send!.Forwarded)],
            Peers = [new(broken, 2_000_000), new(reserve.Self!, 2_000_000)],
            Addresses = [new("unready"), new("support")],
            Controls = [.. start.Controls, new("broken", FunctionKind.Drive, "unready", 1),
                new("broken", FunctionKind.Payload, "unready", 1), new("helper", FunctionKind.Drive, "support", 1),
                new("helper", FunctionKind.Payload, "support", 1)]
        };
        var relayed = Run(informed);
        var message = relayed.Actions.Single(a => a.Send != null).Send!;
        var responding = reserve with { Inbox = [new(1, "lead", 2_000_000, 2_000_000, message.Text, message.Forwarded)] };
        var response = Run(responding);
        Check.That(message.Address == "support" && message.Forwarded == scout.Contact &&
            response.Actions.Single().Command is { Function: FunctionKind.Drive } movement &&
            movement.Target != scout.Contact!.Estimate && movement.Target != Run(reserve).Actions.Single().Command?.Target &&
            movement.Target.DistanceTo(reserve.Objective!.Center) < reserve.Objective.RadiusM &&
            response.Reason.Contains("своего сектора") &&
            Run(informed with { Inbox = [] }).Actions.All(a => a.Send == null),
            "A delivered scout report changes a capable teammate's local lane through the lead; it grants no firing contact.");
        var otherSector = supportProfile with { Actor = "other", Vehicle = "other-car", Destination = new(100, 60) };
        var separate = View(otherSector, otherSector.Destination) with { Inbox = responding.Inbox };
        Check.That(Run(separate).Actions.Single().Command!.Target.DistanceTo(response.Actions.Single().Command!.Target) > 10,
            "The same report preserves separate arrival room for differently assigned teammates.");
        var exhausted = responding with { Self = responding.Self! with { Charges = 0, Payload = false } };
        Check.That(Run(exhausted).Actions.Single().Command?.Target == Run(exhausted with { Inbox = [] }).Actions.Single().Command?.Target &&
            Run(exhausted).Reason.Contains("удерживаю свой сектор"),
            "An exhausted support holds its scoring sector instead of shuffling after reports it cannot act on.");
        var expired = View(supportProfile, new(90, 80), 9_000_000) with { Inbox = responding.Inbox };
        Check.That(Run(expired, response.Memory).Actions.All(a => a.Command?.Target != scout.Contact!.Estimate) &&
            Run(informed with { NowUs = 9_000_000 }).Actions.All(a => a.Send == null),
            "An old report cannot cause continuing hidden-enemy movement or another relay.");

        var blocked = entering;
        foreach (long now in new[] { 5_000_000L, 8_000_000L, 11_000_000L, 15_000_000L })
            blocked = Run(View(profile, new(20, 80), now), blocked.Memory);
        Check.That(blocked.Actions.Single().Command?.Target != profile.Destination && blocked.Reason.Contains("нет продвижения"),
            "Fresh unchanged positions cause a different public approach when the first route stalls.");
        var idle = profile with { Charter = "" };
        var legacy = Run(View(idle, new(20, 80)));
        Check.That(legacy.Memory?.Contains("Position") == false && legacy.Actions.Single().Command?.Target == idle.Destination,
            "Non-opted-in programs retain their legacy route and memory shape.");
    }
}
