namespace Nrtk;

static class StockDeliveryChecks
{
    private sealed class Orders(PermissionKey key) : IActorProgram
    {
        public ValueTask<ProgramReply> DecideAsync(ProgramCall call, CancellationToken token)
        {
            var order = new StockOrder("А", key.Endpoint, "Комплект", "Атлас");
            ActorAction[] actions = (call.Input.Actor == key.Actor, call.Input.NowUs / 1_000_000) switch
            {
                (true, 0) => [new() { Stock = order with { Warehouse = "Чужой" } }, new() { Stock = order }],
                (true, 8) => [new() { Stock = order with { Id = "Б" } }],
                (false, 9) => [new() { PermissionChange = new(key, 1, false) }],
                _ => []
            };
            return new(new ProgramReply(actions, "Проверка склада", call.Memory));
        }
    }

    public static void Run()
    {
        string Read(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Scenario", file));
        const string manager = "Старший", depot = "Склад";
        var source = Scenario.Read<Scenario>(Read("pass.json"));
        var sender = source.Actors[0] with { Program = new("stock", "1", External: true) };
        string actor = sender.Actor;
        var admin = new ActorProfile(sender.Side, manager, "", default, false, false, 1, false)
            { Role = ActorRole.Supply, Program = sender.Program };
        var key = new PermissionKey(actor, PermissionKind.IssueStock, depot, Scope: "склад");
        var setup = source with
        {
            Actors = [sender, source.Actors[1], admin],
            Boards = [new(sender.Side, depot, [], [])],
            Permissions = [new(key), new(key with { Actor = manager })],
            PermissionAdmins = [new(manager, key)],
            Stock = [new("Комплект", depot, "склад", StockKind.Consumable, 2)],
            SupplyRoutes = [new(depot, "Атлас", true, 1, 1_000_000, 2_000_000)],
            Terminals = [new(actor, "", "", 8192, Addresses: [actor], Station: new(new(30, 80, 1), sender.Side, new())),
                new(depot, "", "", 8192, Addresses: [depot, manager], Station: new(new(35, 80, 1), sender.Side, new()))],
            Resources = [new("send", 512), new("back", 512)],
            Links = [new("in", actor, depot, ["send"], 512, 500_000),
                new("out", depot, actor, ["back"], 512, 500_000)]
        };
        void Bind(Episode e)
        {
            e.Bind(actor, new Orders(key));
            e.Bind(manager, new Orders(key));
        }

        using var battle = Episode.Load(Read("catalog.json"), Scenario.Write(setup));
        Bind(battle);
        battle.Advance(3);
        Check.That(battle.Inventory.Requests.IsEmpty && battle.View(actor).Stock.Balances.IsEmpty &&
            battle.View(manager).Stock.Balances.Single().Free == 2 &&
            battle.EventsFor(actor).Any(e => e.Kind == "action-refused" && e.Detail.Contains("адрес склада")),
            "A remote agent cannot use a hidden service or read the local warehouse in flight.");
        battle.Advance(1);
        Check.That(battle.View(manager).Stock.Balances.Single().Free == 1 && battle.View(actor).Stock.Balances.IsEmpty,
            "Only the authorised local ledger has the new balance before the report arrives.");
        using var resumed = Episode.Resume(battle.Snapshot());
        Bind(resumed);
        resumed.Advance(12);
        battle.Advance(12);
        Check.That(resumed.Inventory.Requests is [{ Order.Id: "А" }] &&
            resumed.View(actor).Stock.Balances.Single().Free == 1 && resumed.View("Бета").Stock.Balances.IsEmpty &&
            resumed.Events.Any(e => e.Kind == "stock-received" && e.Detail.Contains("Нет права")) &&
            resumed.Snapshot() == battle.Snapshot(),
            "Rechecking rights at the warehouse rejects a subsequent in-flight order without erasing an earlier report.");

        using var desk = Episode.Load(Read("catalog.json"), Scenario.Write(setup with
        {
            PlayerSide = sender.Side, Actors = [sender with { Program = ProgramSpec.Reference }, source.Actors[1], admin]
        }));
        desk.Bind(manager, new Orders(key));
        desk.Advance(.4);
        desk.Paused = true;
        var manual = new StockOrder("Р", depot, "Комплект", "Атлас");
        Check.That(desk.RequestStock("Бета", manual) != null && desk.ReadStock(actor, depot, "склад") == null &&
            desk.View(actor).Stock.Balances.IsEmpty, "Manual requests respect the selected side and report delay.");
        desk.Paused = false;
        desk.Advance(6);
        desk.Paused = true;
        Check.That(desk.View(actor).Stock.Balances.Single().Free == 2 && desk.RequestStock(manager, manual) == null &&
            desk.RequestStock(manager, manual) == null && desk.Inventory.Requests.Length == 1,
            "Requesting the ledger reveals stock on delivery. Repeated manual input holds it once.");
        desk.Paused = false;
        desk.Advance(1);
        Check.That(desk.EventsFor(manager).Last(e => e.Input != null).Input!.Stock.Balances.Single().Free == 2 &&
            desk.View(manager).Stock.Balances.Single().Free == 1 && desk.ReadStock(actor, depot, "склад") == null,
            "A paused intervention does not rewrite the decision already in flight.");
        desk.Advance(.6);
        using var pending = Episode.Resume(desk.Snapshot());
        pending.Bind(manager, new Orders(key));
        pending.Advance(6);
        Check.That(pending.Inventory.Requests.Length == 1 && pending.View(actor).Stock is
            { Last.Answer: null, Balances: [{ Free: 2 }] } && !pending.Allowed(key) &&
            pending.Events.Any(e => e.Kind == "stock-withheld"),
            "A saved in-flight report cannot disclose the changed count after revocation.");

        const string letter = "Заявка на снабжение";
        var remote = setup with
        {
            Actors = [source.Actors[0] with { Role = ActorRole.Supply, Addresses = [new(manager)] },
                source.Actors[1], admin with { Program = ProgramSpec.Reference, Addresses = [new(actor)] }],
            Outages = [new("in", 0, 26_000_000)]
        };
        using var disconnected = Episode.Load(Read("catalog.json"), Scenario.Write(remote));
        Check.That(disconnected.SendMail(manager, actor, letter) != null, "The supplier has a reachable inbox.");
        disconnected.Advance(6);
        Check.That(disconnected.EventsFor(actor).Count(e => e.Kind == "stock-request") == 1 &&
            disconnected.View(actor).Stock.Balances.IsEmpty, "The program requested its remote ledger once.");
        using var backup = Episode.Resume(disconnected.Snapshot());
        foreach (var run in new[] { disconnected, backup })
        {
            run.Advance(20);
            Check.That(run.Inventory.Requests.IsEmpty && run.View(actor).Stock.Balances.IsEmpty &&
                run.SendMail(manager, actor, letter) != null, "Lost queries confer no access and later letters still arrive.");
            run.Advance(23);
            Check.That(run.Inventory.Requests is [{ Author: "Альфа", Stage: StockStage.Ready }] &&
                run.EventsFor(actor).Count(e => e.Kind == "stock-request") == 3 &&
                run.View(actor).Stock.Balances.Single().Free == 1,
                "After reconnection a new query leads to one actual issue and report.");
        }
        Check.That(disconnected.Snapshot() == backup.Snapshot(), "Pending requests resume once.");

        // Each 1.25 s leg fits the 1.5 s lifetime. The request leaves at 3 s,
        // a whole decision interval after the supplier saw the letter.
        var fast = remote with
        {
            Outages = [],
            Mail = new(LifetimeUs: 1_500_000),
            Resources = [new("send", 1024), new("back", 1024)],
            Links = [new("in", actor, depot, ["send"], 1024, 250_000),
                new("out", depot, actor, ["back"], 1024, 250_000)]
        };
        using var timely = Episode.Load(Read("catalog.json"), Scenario.Write(fast));
        Check.That(timely.SendMail(manager, actor, letter) != null, "Send a request through the short-lived channel.");
        timely.Advance(5);
        using var inFlight = Episode.Resume(timely.Snapshot());
        foreach (var run in new[] { timely, inFlight })
        {
            run.Advance(8);
            Check.That(run.Inventory.Requests is [{ Author: "Альфа", Stage: StockStage.Ready }] &&
                run.EventsFor(actor).Count(e => e.Kind == "stock-request") == 2,
                "The supplier must allow both messages their lifetime from dispatch, including after resume.");
        }
        Check.That(timely.Snapshot() == inFlight.Snapshot(), "Both deliveries match across a save in the return leg.");

        // Both requests share the same warehouse, number and instant. Only the second reply answers Last.
        using var overlap = Episode.Load(Read("catalog.json"), Scenario.Write(fast with { Mail = new() }));
        Check.That(overlap.RequestStock(actor, manual) == null &&
            overlap.RequestStock(actor, manual with { Quantity = 2 }) == null &&
            overlap.SendMail(actor, manager, "Проверка связи") != null, "Send conflicting requests followed by unrelated mail.");
        overlap.Advance(3);
        Check.That(overlap.View(actor).Stock is { Last.ReceivedUs: null, Requests: [{ Order.Quantity: 1 }] },
            "The first approval updates the ledger while the second request remains unanswered.");
        using var resumedOverlap = Episode.Resume(overlap.Snapshot());
        resumedOverlap.Advance(3);
        Check.That(resumedOverlap.View(actor).Stock.Last?.Answer == "Этот номер занят другой заявкой" &&
            resumedOverlap.Inventory.Requests.Length == 1, "The later refusal must reach its own request after resume.");

        var narrow = remote with
        {
            Outages = [],
            Stock = [setup.Stock[0], setup.Stock[0] with { Id = "Запас" }],
            Terminals = [setup.Terminals[0], setup.Terminals[1] with { QueueBytes = setup.Mail.MessageBytes }]
        };
        using var queue = Episode.Load(Read("catalog.json"), Scenario.Write(narrow));
        Check.That(queue.ReadStock(actor, depot, "соседний") != null && queue.ReadStock(actor, depot, "склад") == null,
            "An explicit query requires a known permitted scope.");
        queue.Advance(12);
        Check.That(queue.View(actor).Stock.Balances is [{ Item.Id: "Комплект" }],
            "Only the first report fits. A lost row is not delivered for free.");
        using var retry = Episode.Resume(queue.Snapshot());
        foreach (var run in new[] { queue, retry })
        {
            Check.That(run.ReadStock(actor, depot, "склад") == null, "A second request should use the available link.");
            run.Advance(12);
            Check.That(run.View(actor).Stock.Balances is [{ Item.Id: "Комплект" }, { Item.Id: "Запас" }],
                "Repeated reads on a one-message queue can reach a previously dropped row.");
        }
        Check.That(queue.Snapshot() == retry.Snapshot(), "Only the actor's received rows advance its position.");
    }
}
