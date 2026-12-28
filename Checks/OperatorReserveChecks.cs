namespace Nrtk;

static class OperatorReserveChecks
{
    private const string Operator = "Смена", Issuer = "Тыл", Vehicle = "Атлас", Depot = "Склад";
    private const FunctionKind Drive = FunctionKind.Drive;

    private sealed class Orders : IActorProgram
    {
        public ValueTask<ProgramReply> DecideAsync(ProgramCall call, CancellationToken token)
        {
            ActorAction[] actions = (call.Id.Actor, call.Id.Cycle) switch
            {
                (Operator, 7) => [new() { Command = new(Drive, new(61, 78)) }],
                (Operator, _) => [],
                (_, 1 or 3 or 4) => [new() { Handover = new(Vehicle, Drive, 1, Operator) }],
                (_, 8) => [new() { Handover = new(Vehicle, Drive, 2) }],
                _ => []
            };
            return ValueTask.FromResult(new ProgramReply(actions, "Смена"));
        }
    }

    public static void Run()
    {
        static string Read(string name) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Scenario", name));
        var basis = Scenario.Read<Scenario>(Read("pass.json"));
        var manager = basis.Actors[0] with { Local = true, Program = new("shift", "1", External: true) };
        var candidate = manager with
        {
            Actor = Operator, Human = true, Local = false, CanDrive = false, CanUsePayload = false,
            Addresses = [new(Issuer)]
        };
        var issuer = new ActorProfile("Север", Issuer, "", default, false, false, 1, false)
            { Addresses = [new(Operator)], Charter = "Жди" };
        var setup = basis with
        {
            DurationUs = 16_000_000, HandoverUs = 1_000_000,
            Actors = [manager, candidate, issuer, basis.Actors[1] with { Charter = "Жди" }],
            People = [new(Operator, "Север", true, false, .2, .1) { Rest = [new(1_800_000, 3_500_000, false)] }],
            Permissions = [new(new(manager.Actor, PermissionKind.ManageFunction, Vehicle, Drive)),
                new(new(Operator, PermissionKind.Candidate, Vehicle, Drive)),
                new(new(Issuer, PermissionKind.IssueStock, Depot, Scope: "смена")),
                new(new(Operator, PermissionKind.IssueStock, Depot, Scope: "смена"))],
            Terminals = [new(Vehicle, Vehicle, "radio", 8192, Addresses: [Vehicle, manager.Actor]),
                new("стол", "", "", 8192, Addresses: [Depot, Issuer, Operator],
                    Station: new(new(25, 85, 1), "Север", new()))],
            Links = [new("вниз", Vehicle, "стол", ["эфир"], 4096, 0),
                new("вверх", "стол", Vehicle, ["эфир"], 4096, 0)],
            Resources = [new("эфир", 4096)],
            Boards = [new("Север", Depot, [new(Issuer, "ход", true, true, true),
                new(Operator, "ход", true, false, false)], [new(Operator, "ход", 500_000)])],
            Stock = [new(Operator, Depot, "смена", StockKind.Person)],
            SupplyRoutes = [new(Depot, Operator, true, 1, 500_000, 1_500_000),
                new(Depot, Vehicle, true, 1, 500_000, 1_500_000)]
        };
        void Bind(Episode e)
        {
            e.Bind(manager.Actor, new Orders());
            e.Bind(Operator, new Orders());
        }
        var order = new StockOrder("1", Depot, Operator, Operator);
        var unqualified = setup with { People = [setup.People[0] with { Operator = false, Technician = true }] };
        Check.That(!unqualified.ReservePersonnel("Север").Contains(Operator),
            "A technician with an actor cannot bypass operator qualification.");
        var denied = setup with
        {
            People = [], Permissions = [.. setup.Permissions.Where(p => p.Key.Kind != PermissionKind.Candidate)]
        };
        using var restricted = Episode.Load(Read("catalog.json"), Scenario.Write(denied));
        Bind(restricted);
        var cancelled = order with { Id = "0" };
        restricted.RequestStock(Issuer, cancelled);
        restricted.RequestStock(Issuer, cancelled with { Cancel = true });
        Check.That(restricted.People.Single() is { InStock: true, Reservation: null } &&
            restricted.Inventory.Requests.Single().Stage == StockStage.Cancelled,
            "A cancellation before departure releases the reservation without activating the operator.");
        restricted.RequestStock(Issuer, order);
        restricted.Advance(4);
        Check.That(restricted.People.Single() is { InStock: false, Job: null } &&
            restricted.Preparations.Count == 0 && restricted.AssignmentsFor(Vehicle).Drive.Actor == manager.Actor,
            "Calling an implicit human profile cannot create a candidate grant or a second person.");

        using var run = Episode.Load(Read("catalog.json"), Scenario.Write(setup));
        Bind(run);
        Check.That(run.Inventory.Destinations is [{ Recipient: Operator }] &&
            run.RequestStock(Issuer, order with { Recipient = Vehicle }) == null && run.Inventory.Requests.IsEmpty &&
            run.RequestStock(Issuer, order) == null && run.RequestStock(Issuer, order with { Id = "2" }) == null &&
            run.Inventory.Requests.Length == 1, "Only one operator can travel, to their own post only.");
        Check.That(run.EditMark(Issuer, new("ход", "1", 0, default, "Мост", 0, 0)) &&
            run.SendMail(Issuer, Operator, "Вам") != null && run.SendMail(Operator, Issuer, "Ответ") == null &&
            !run.ReadMarks(Operator, "ход") && run.ReadStock(Operator, Depot, "смена") != null,
            "The terminal can hold mail while its operator is absent but cannot act on their behalf.");
        run.Advance(1);
        Check.That(run.People.Single() is { Reservation: "1", InStock: true, OffMapWorkUs: 0 } &&
            run.View(Operator) is { Inbox.Count: 1, Self: null, Streams.IsEmpty: true, Marks.IsEmpty: true,
                Stock.Balances.IsEmpty: true } && run.Preparations.Count == 0,
            "A vacant post receives no readings, automatic publications or local ledger.");
        using var resumed = Episode.Resume(run.Snapshot());
        Bind(resumed);
        run.Advance(3);
        resumed.Advance(3);
        Check.That(run.Snapshot() == resumed.Snapshot() && run.Inventory.Requests.Single().Stage == StockStage.Ready &&
            run.Preparations is [{ StartedUs: 4_000_000, DueUs: 5_000_000 }] &&
            run.AssignmentsFor(Vehicle).Drive.Actor == manager.Actor &&
            !run.Events.Any(e => e.Kind == "decision" && e.Source == Operator),
            "Transit and a break both prevent handover. Arrival grants no control and preparation costs time.");
        using var preparing = Episode.Resume(run.Snapshot());
        Bind(preparing);
        preparing.Advance(4);
        run.Advance(4);
        Check.That(run.Snapshot() == preparing.Snapshot() && run.AssignmentsFor(Vehicle).Drive.Actor == Operator &&
            run.View(Operator) is { Self: not null, Streams.IsEmpty: false, Marks.Length: 1 } &&
            run.Events.Any(e => e.Kind == "accepted") &&
            run.RequestStock(Issuer, order with { Cancel = true }) == null &&
            run.Inventory.Requests.Single().Stage == StockStage.Ready,
            "The active operator receives data and drives. Recall cannot take away an occupied post.");
        run.Advance(2);
        var person = run.People.Single();
        Check.That(person is { Duty: Duty.Waiting, Vehicle: null, OffMapWorkUs: > 0 } &&
            run.RequestStock(Issuer, order with { Cancel = true }) == null &&
            run.SendMail(Operator, Issuer, "Ответ") == null, "A free operator stops dispatching on recall.");
        var last = run.View(Operator);
        run.Advance(2);
        Check.That(run.View(Operator).Streams.SequenceEqual(last.Streams) && run.View(Operator).Self == last.Self &&
            run.View(Operator).Stock == last.Stock &&
            !run.Events.Any(e => e.TimeUs > 10_000_000 && e.Kind == "decision" && e.Source == Operator) &&
            run.Inventory.Balances.Single().Free == 1 && run.RequestStock(Issuer, order with { Id = "2" }) == null,
            "Reissue requires the return trip.");
        run.Advance(2);
        Check.That(run.People.Single() is { Vehicle: null, InStock: false, Reservation: null } again &&
            again.OffMapWorkUs == person.OffMapWorkUs && again.Fatigue > 0 && run.View(Operator).Inbox.Count == 1 &&
            run.AssignmentsFor(Vehicle).Drive.Actor == null, "Reissue keeps one off-map employee and no post.");
    }
}
