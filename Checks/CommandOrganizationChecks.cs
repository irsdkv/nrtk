namespace Nrtk;

static class CommandOrganizationChecks
{
    static string Read(string name) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Scenario", name));
    static readonly ProgramSpec Fixed = new("command-organization-check", "1", External: true, InitialMemory: "{}");

    sealed class Script(Func<ProgramCall, ActorAction[]> decide) : IActorProgram
    {
        public ValueTask<ProgramReply> DecideAsync(ProgramCall call, CancellationToken token) =>
            new(new ProgramReply(decide(call), "Fixed organizational decision", call.Memory));
    }

    static Scenario Setup(bool separated = false, bool allocated = false)
    {
        var source = Scenario.Read<Scenario>(Read("pass.json"));
        string side = source.Actors[0].Side;
        var hq = new ActorProfile(side, "HQ", "", default, false, false, 10_000_000, false)
            { Role = ActorRole.Commander, Program = Fixed, InitialInfo = "Organize and reconcile requests." };
        var worker = source.Actors[0] with { Role = ActorRole.Operator, Program = ProgramSpec.Reference,
            CanDrive = false, CanUsePayload = false, Charter = "Жди", InitialTasks = [], Briefing = null };
        var enemy = source.Actors[1] with { CanDrive = false, CanUsePayload = false, Charter = "Жди", Briefing = null };
        var l1 = hq with { Actor = "Lt1", Role = ActorRole.Leader, Superior = "HQ", InitialInfo = "Maintain local observation." };
        var l2 = l1 with { Actor = "Lt2", InitialInfo = "Support the first detachment independently." };
        TerminalProfile Station(string id, string[] addresses, int x) => new(id, "", "", 100_000, Addresses: addresses,
            Station: new(new(x, 80, 1), side, new()));
        var setup = source with
        {
            CommandModel = true, DurationUs = 8_000_000, IntervalUs = 1_000_000,
            Actors = [worker, enemy, hq], Permissions = [], PermissionAdmins = [], Deliveries = [],
            Boards = [new(side, "Warehouse", [], [])], Stock = [new("Last", "Warehouse", "reserve", StockKind.Consumable)],
            SupplyRoutes = [new("Warehouse", "Lt1", false, 1, 500_000, 2_000_000),
                new("Warehouse", "Lt2", false, 1, 500_000, 2_000_000), new("Warehouse", "HQ", false, 1, 500_000, 2_000_000)],
            Terminals = separated
                ? [Station("hq", ["HQ", "Warehouse"], 30), Station("worker", [worker.Actor], 35)]
                : [Station("hq", ["HQ", "Warehouse", worker.Actor], 30)],
            Links = separated ? [new("out", "hq", "worker", ["out"], 100_000, 500_000),
                new("back", "worker", "hq", ["back"], 100_000, 500_000)] : [],
            Resources = separated ? [new("out", 100_000), new("back", 100_000)] : []
        };
        return CommandPreparation.Organize(setup, "HQ", [
            new(l1, [worker.Actor], [worker.Vehicle], allocated ? [new("Last", "Lt1", 1)] : []),
            new(l2, [], [], [])]);
    }

    static void Bind(Episode episode, Script program)
    {
        foreach (var actor in episode.Scenario.Actors.Where(a => a.Program == Fixed)) episode.Bind(actor.Actor, program);
    }

    static void AdvanceTo(Episode episode, long timeUs, bool boundary = true)
    {
        int steps = 0;
        while ((episode.NowUs < timeUs || boundary && !episode.CanSave) && !episode.Finished && steps++ < 1000)
            episode.Advance(.1);
        Check.That(episode.NowUs >= timeUs && (!boundary || episode.CanSave), "The fixture reaches the requested model boundary.");
    }

    public static void Run()
    {
        PreparationIsAtomic();
        DeliveredAuthority();
        CompetingRequests();
        AllocatedReserve();
        LiveReserveAndClose();
        CommittedShipment();
    }

    static void PreparationIsAtomic()
    {
        var setup = Setup();
        string original = Scenario.Write(setup);
        var leader = setup.Actors.Single(a => a.Actor == "Lt1");
        try
        {
            CommandPreparation.Organize(setup, "HQ", [new(leader, [setup.Actors[0].Actor], [], []),
                new(leader with { Actor = "Other" }, [setup.Actors[0].Actor], [], [])]);
            throw new Exception("An operator cannot join two detachments.");
        }
        catch (ArgumentException) { }
        Check.That(Scenario.Write(setup) == original && setup.Actors.Single(a => a.Actor == "Lt1").InitialInfo !=
            setup.Actors.Single(a => a.Actor == "Lt2").InitialInfo,
            "Rejected composition leaves the original draft intact and each lieutenant has personal instructions.");
        Check.That(setup.CommandVehicles.Select(v => v.Vehicle).Distinct().Count() == setup.Vehicles.Count(v => setup.SideOf(v.Vehicle) == setup.Actors[0].Side),
            "Every own machine has exactly one organizational owner.");
        using var initial = Episode.Load(Read("catalog.json"), original);
        using var frozen = initial.PreparedCommandOrganization(setup);
        Check.That(frozen.Scenario.CommandOrganizationPrepared && frozen.NowUs == 0 && frozen.Inventory.Requests.IsEmpty,
            "Freezing preparation consumes no model time or inventory.");
        try { using var again = frozen.PreparedCommandOrganization(setup); throw new Exception("Preparation cannot freeze twice."); }
        catch (InvalidOperationException) { }
    }

    static void DeliveredAuthority()
    {
        var setup = Setup(separated: true);
        string worker = setup.Actors[0].Actor;
        var program = new Script(call => (call.Input.Actor, call.Input.NowUs) switch
        {
            ("Lt1", 0) => [new() { Task = new(worker, "accepted", "Observe without movement") }],
            ("HQ", 1_000_000) => [new() { Reparent = new(worker, 1, "HQ") },
                new() { Reparent = new("Lt2", 1, "Lt1") }],
            ("Lt1", 2_000_000) => [new() { Task = new(worker, "late", "Old commander must be rejected") }],
            _ => []
        });
        using var battle = Episode.Load(Read("catalog.json"), Scenario.Write(setup));
        Bind(battle, program);
        AdvanceTo(battle, 2_000_000);
        Check.That(battle.CommandParent(worker) == "Lt1", "A sent change has no authority before delivery.");
        AdvanceTo(battle, 2_700_000, boundary: false);
        Check.That(battle.CommandParent(worker) == "HQ" &&
            battle.View("HQ").CommandOrganization.Members.Single(m => m.Actor == worker).Superior == "Lt1",
            "Receiver authority changes at admission, but a remote HQ retains its earlier roster until the return notice arrives.");
        AdvanceTo(battle, 4_000_000);
        Check.That(battle.CommandParent(worker) == "HQ" && battle.View(worker).Brief.Tasks is [{ Id: "accepted", State: TaskState.Active }] &&
            battle.EventsFor(worker).Any(e => e.Kind == "task" && e.Detail.Contains("Нет права ставить задачи")) &&
            battle.CommandParent("Lt2") == "HQ",
            "Delivered reparent revokes old commands, preserves accepted work and rejects a lieutenant-under-lieutenant hierarchy.");
        using var resumed = Episode.Resume(battle.Snapshot());
        Bind(resumed, program);
        Check.That(resumed.CommandParent(worker) == "HQ" && resumed.View(worker).Brief.CommandRevision == 2,
            "Delivered authority and its revision survive restoration without rerunning preparation.");
    }

    static void CompetingRequests()
    {
        var program = new Script(call =>
        {
            if (call.Input.Actor is "Lt1" or "Lt2" && call.Input.NowUs == 0)
                return [new() { ReserveRequest = new("need", "Warehouse", "Last", call.Input.Actor, 1, "Restore observation") }];
            if (call.Input.Actor == "HQ") return [.. call.Input.CommandOrganization.Requests
                .Where(r => r.Stage == ReinforcementStage.Pending)
                .Select(r => new ActorAction { ReserveDecision = new(r.Requester, r.Request.Id, r.Revision, 1, "Approved") })];
            return [];
        });
        using var battle = Episode.Load(Read("catalog.json"), Scenario.Write(Setup()));
        Bind(battle, program);
        AdvanceTo(battle, 3_000_000);
        Check.That(battle.Inventory.Requests is [{ Stage: StockStage.Transit }] && battle.Inventory.Balances.Single().Free == 0 &&
            battle.View("HQ").CommandOrganization.Requests.Count(r => r.Stage == ReinforcementStage.Reserved) == 1 &&
            battle.View("HQ").CommandOrganization.Requests.Count(r => r.Stage == ReinforcementStage.Refused &&
                r.Reason == "Недостаточно свободного запаса") == 1,
            "Two approvals reaching the warehouse reserve the last item once, with actual shortage reported to the second applicant.");
        using var resumed = Episode.Resume(battle.Snapshot());
        Bind(resumed, program);
        battle.RunToEnd();
        resumed.RunToEnd();
        Check.That(battle.Inventory.Requests is [{ Stage: StockStage.Ready, ChangedUs: >= 4_500_000 }] &&
            battle.Inventory == resumed.Inventory && battle.Events.SequenceEqual(resumed.Events),
            "Preparation and transport take model time; restoring an in-flight issue neither repeats the request nor creates resources.");
    }

    static void AllocatedReserve()
    {
        var program = new Script(call => call.Input.NowUs == 0 && call.Input.Actor is "HQ" or "Lt1"
            ? [new() { Stock = new(call.Input.Actor, "Warehouse", "Last", call.Input.Actor) }] : []);
        using var battle = Episode.Load(Read("catalog.json"), Scenario.Write(Setup(allocated: true)));
        Bind(battle, program);
        AdvanceTo(battle, 1_000_000);
        Check.That(battle.Inventory.Requests is [{ Author: "Lt1" }] &&
            battle.Events.Any(e => e.Kind == "stock-received" && e.Detail.Contains("закреплён за другим отрядом")),
            "An allocated item is excluded from common stock while its lieutenant may issue it without HQ approval.");
    }

    static void LiveReserveAndClose()
    {
        var release = new CommandReserveAllocationChange("release", "Warehouse", "Last", "Lt1", 0, 1);
        var program = new Script(call => (call.Input.Actor, call.Input.NowUs) switch
        {
            ("HQ", 0) => [new() { ReserveAllocationChange = release }, new() { ReserveAllocationChange = release },
                new() { ReserveAllocationChange = new("grant", "Warehouse", "Last", "Lt2", 1, 1) },
                new() { CloseDetachment = new("Lt2", 1) }],
            ("HQ", 1_000_000) => [new() { ReserveAllocationChange = new("clear", "Warehouse", "Last", "Lt2", 0, 2) },
                new() { CloseDetachment = new("Lt2", 1) }],
            ("HQ", 2_000_000) => [new() { Stock = new("issued", "Warehouse", "Last", "HQ") }],
            _ => []
        });
        using var battle = Episode.Load(Read("catalog.json"), Scenario.Write(Setup(allocated: true)));
        Bind(battle, program);
        AdvanceTo(battle, 2_000_000);
        Check.That(!battle.CommandActorActive("Lt2") && !battle.CanBind("Lt2") &&
            battle.View("HQ").CommandOrganization.Members.Single(m => m.Actor == "Lt2") is { Active: false, Revision: 2 } &&
            battle.Permissions.Where(p => p.Key.Actor == "Lt2").All(p => !p.Allowed) &&
            battle.Events.Count(e => e.Kind == "command-reserve") == 3 &&
            battle.EventsFor("HQ").Any(e => e.Kind == "mail" && e.Detail.Contains("Расформирование не завершено")),
            "A repeated stock allocation ID acts once; close rejects a retained reserve, then disables only the actually empty lieutenant and reports the partial failure.");
        using var resumed = Episode.Resume(battle.Snapshot());
        foreach (var actor in resumed.Scenario.Actors.Where(a => a.Program == Fixed && resumed.CommandActorActive(a.Actor)))
            resumed.Bind(actor.Actor, program);
        Check.That(!resumed.NeedsProgram && !resumed.CommandActorActive("Lt2"),
            "A restored retired lieutenant needs no external session and cannot retain a live call slot.");
        battle.RunToEnd();
        resumed.RunToEnd();
        Check.That(battle.Inventory.Requests is [{ Author: "HQ", Stage: StockStage.Ready }] &&
            battle.Events.Where(e => e.Kind == "decision" && e.Source == "Lt2").All(e => e.TimeUs <= 2_000_000) &&
            battle.Inventory == resumed.Inventory && battle.Events.SequenceEqual(resumed.Events),
            "Released stock can actually be issued once; an empty retired lieutenant receives no later decisions, including after resume.");
    }

    static void CommittedShipment()
    {
        var program = new Script(call => (call.Input.Actor, call.Input.NowUs) switch
        {
            ("Lt1", 0) => [new() { Stock = new("moving", "Warehouse", "Last", "Lt1") }],
            ("HQ", 1_000_000) => [new() { ReserveAllocationChange = new("take", "Warehouse", "Last", "Lt2", 1, 1) },
                new() { ReserveAllocationChange = new("release-free-only", "Warehouse", "Last", "Lt1", 0, 1) }],
            _ => []
        });
        using var battle = Episode.Load(Read("catalog.json"), Scenario.Write(Setup(allocated: true)));
        Bind(battle, program);
        AdvanceTo(battle, 3_000_000);
        Check.That(battle.Inventory.Requests is [{ Author: "Lt1", Order.Recipient: "Lt1", Stage: StockStage.Transit }] &&
            battle.EventsFor("HQ").Any(e => e.Kind == "command-reserve-result" && e.Detail.Contains("Недостаточно свободного")),
            "An allocation change cannot transfer an already committed shipment or promise its physical item to another detachment.");
        using var resumed = Episode.Resume(battle.Snapshot());
        Check.That(resumed.Inventory == battle.Inventory, "Committed shipment ownership and finite reserve accounting survive restoration.");
    }
}
