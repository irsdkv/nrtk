namespace Nrtk;

static class NetworkSetupChecks
{
    public static void Run()
    {
        string Read(string name) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Scenario", name + ".json"));
        var catalog = Scenario.Read<Catalog>(Read("catalog"));
        foreach (string preset in new[] { "pass", "mixed", "command", "communications", "campaign", "service" })
        {
            var plan = Scenario.Read<Scenario>(Read(preset)).ExplicitControl();
            var edited = plan.ExplicitNetwork(catalog.Builds);
            if (plan.Terminals.Length != 0)
            {
                Check.That(ReferenceEquals(edited, plan), $"Do not replace an explicit network · {preset}");
                continue;
            }
            var json = Scenario.Write(catalog.ForScenario(plan));
            using var source = Episode.Load(json, Scenario.Write(plan));
            using var saved = Episode.Load(json, Scenario.Write(edited));
            Check.That(plan.Terminals.Length == 0 && edited.Links.Length == 4 && edited.Resources.Length == 4 &&
                edited.Links.Select(l => l.Id).SequenceEqual(["канал 1", "канал 2", "канал 3", "канал 4"]) &&
                edited.Links.All(l => l.Resources.SequenceEqual([l.Id])) &&
                edited.Terminals.Count(t => t.Station != null) == 2,
                $"Freeze the original channel IDs, independent resources and both stations · {preset}");
            foreach (var a in plan.Actors.Where(a => !a.Local))
                Check.That(saved.Connection(a.Actor, a.Vehicle) && saved.Connection(a.Vehicle, a.Actor),
                    $"Keep both directions for {a.Actor}");
            source.Advance(2);
            saved.Advance(2);
            Check.That(source.Machines.SequenceEqual(saved.Machines) &&
                plan.Actors.All(a => source.View(a.Actor).Equals(saved.View(a.Actor))),
                $"The converted plan preserves the initial exchange · {preset}");
        }

        var pass = Scenario.Read<Scenario>(Read("pass"));
        var network = pass.ExplicitNetwork(catalog.Builds);
        TerminalsAndStock(network, catalog);
        Channels(network, catalog);
        Interruptions(network, catalog);
        var kit = catalog.Builds[0].StandaloneRelay(kit: true);
        var remote = pass with { Vehicles = [pass.Vehicles[0] with { BuildId = kit.Id, Version = kit.Version }, pass.Vehicles[1]] };
        var expanded = remote.ExplicitNetwork([kit, .. catalog.Builds]);
        var target = pass.Vehicles[0].Vehicle;
        var ready = new[] { kit }.Concat(catalog.Builds).ToArray();
        var wire = expanded.Links.First(l => l.Line != null);
        var oneWay = expanded.RemoveLink(wire);
        Reject(() => oneWay.PutLink(null, wire with { Line = null }, ready), "No controller radio bypass.");
        Reject(() => oneWay.PutLink(null, wire with { Line = "node-2" }, ready), "No imaginary wire.");
        var repaired = oneWay.PutLink(null, wire, ready);
        using var restored = Episode.Load(Scenario.Write(new Catalog(2, ready).ForScenario(repaired)), Scenario.Write(repaired));
        Check.That(restored.Connection(pass.Actors[0].Actor, target) && restored.Connection(target, pass.Actors[0].Actor),
            "Reinstall the actual controller cable, including its direction.");
        foreach (var part in kit.RemoteNodes!.Parts)
        {
            string node = $"{target}/{part}";
            Check.That(expanded.Terminals.Any(t => t.Id == node && t.Relay) &&
                expanded.Links.Any(l => l.From == target && l.To == node && l.Line == part && l.LatencyUs == 0) &&
                expanded.Links.Any(l => l.From == node && l.To == target && l.Line == part) &&
                expanded.Links.Any(l => l.From == node && l.To == pass.Actors[0].Actor && l.Line == null),
                $"Keep cable directions and remote radio · {part}");
        }
    }

    private static void TerminalsAndStock(Scenario plan, Catalog catalog)
    {
        var a = plan.Actors[0];
        var desk = plan.Terminals.Single(t => t.Id == a.Actor);
        var relay = new TerminalProfile("Реле", "", "", 2048, true, Station: new(new(25, 85, 1), a.Side, new()));
        Reject(() => plan.PutTerminal(null, desk), "Duplicate terminal name.");
        Reject(() => plan.PutTerminal(null, relay with { QueueBytes = 0 }), "Empty queue.");
        Reject(() => plan.RemoveTerminal(desk), "Linked station.");
        var first = (plan with { Terminals = [], Links = [], Resources = [] }).PutTerminal(null, relay);
        Reject(() => first.RemoveTerminal(relay), "Deleting the last terminal would restore implicit routes.");
        var board = new BoardProfile(a.Side, "Склад", [], []);
        var service = desk with { Addresses = [a.Actor, board.Address] };
        var item = new StockItem("Бак", board.Address, "Топливо", StockKind.Fuel, 42);
        var stock = plan.PutTerminal(desk, service).PutTerminal(null, relay) with
        {
            Boards = [board], Stock = [item],
            Permissions = [new(new(a.Actor, PermissionKind.IssueStock, board.Address, Scope: item.Scope))]
        };
        Reject(() => (stock with { Links = [] }).RemoveTerminal(service), "Do not orphan a service.");
        using var loaded = Episode.Load(Scenario.Write(catalog.ForScenario(stock)), Scenario.Write(stock));
        Check.That(loaded.View(a.Actor).Stock.Balances.Single().Free == 42 &&
            loaded.View(plan.Actors[1].Actor).Stock.Balances.Length == 0, "Only the authorized local actor learns the stock.");

        var local = a with { Actor = "Борт", Local = true };
        var test = stock with { Actors = [.. stock.Actors, local] };
        var controller = new TerminalProfile("Контроллер", a.Vehicle, "controller", 2048);
        var moved = test.PutTerminal(null, controller, true);
        Check.That(moved.Terminals.Single(t => t.Id == controller.Id).Addresses!.SequenceEqual([a.Vehicle, local.Actor]) &&
            moved.Terminals.Count(t => t.Addresses?.Contains(a.Vehicle) == true) == 1 &&
            moved.Terminals.Contains(service) && moved.Terminals.Contains(relay) &&
            test.Terminals.Single(t => t.Id == a.Vehicle).Addresses!.Contains(a.Vehicle),
            "Move the machine and onboard actor without changing the original, service, operator or relay.");
    }

    private static void Reject(Action action, string reason)
    {
        try { action(); }
        catch (InvalidDataException) { return; }
        throw new Exception(reason);
    }

    private static void Channels(Scenario plan, Catalog catalog)
    {
        var a = plan.Actors[0];
        var ready = catalog.Builds;
        var json = Scenario.Write(catalog.ForScenario(plan));
        var direct = plan.Links.Single(l => l.From == a.Actor);
        var down = plan.RemoveLink(direct);
        using var asymmetric = Episode.Load(json, Scenario.Write(down));
        Check.That(!asymmetric.Connection(a.Actor, a.Vehicle) && asymmetric.Connection(a.Vehicle, a.Actor),
            "Removing a command channel leaves telemetry in place.");
        var relay = new TerminalProfile("Реле", "", "", 2048, true, Station: new(new(25, 85, 1), a.Side, new()));
        var resource = new TransportResource("Общий", 123);
        var start = down.PutTerminal(null, relay).PutResource(null, resource);
        var up = direct with { To = relay.Id, Resources = [resource.Id, .. direct.Resources] };
        var last = direct with { Id = "второй", From = relay.Id, Resources = [resource.Id] };
        var via = start.PutLink(null, up, ready).PutLink(null, last, ready);
        Reject(() => via.RemoveResource(resource), "Preserve a resource referenced by two links.");
        Reject(() => via.PutLink(last, last with { Resources = [] }, ready), "Missing resource.");
        Reject(() => via.PutLink(last, last with { To = plan.Actors[1].Actor }, ready), "Cross-side link.");
        Reject(() => via.PutLink(last, last with { Success = 1.1 }, ready), "Invalid probability.");
        Reject(() => (via with { Networks = [new(last.Id, 0, 10)] }).RemoveLink(last), "Protect network window.");
        Reject(() => (via with { Outages = [new(last.Id, 1, 10)] }).RemoveLink(last), "Protect outage.");
        using var routed = Episode.Load(json, Scenario.Write(via));
        var silent = via.PutTerminal(relay, relay with { Relay = false });
        using var stopped = Episode.Load(json, Scenario.Write(silent));
        Check.That(routed.Connection(a.Actor, a.Vehicle) && !stopped.Connection(a.Actor, a.Vehicle) &&
            ReferenceEquals(plan.Permissions, via.Permissions) && ReferenceEquals(plan.Functions, via.Functions),
            "Only a relay completes the route. Routing grants no permissions.");
        Check.That(!via.RemoveLink(up).RemoveLink(last).RemoveResource(resource).Resources.Contains(resource),
            "Free the shared channel after the final user detaches.");
    }

    private static void Interruptions(Scenario plan, Catalog catalog)
    {
        var a = plan.Actors[0];
        var link = plan.Links.Single(l => l.From == a.Actor);
        var timed = plan with
        {
            Networks = [new(link.Id, 0, 5_000_000)],
            Outages = [new(link.Id, 1_000_000, 2_000_000), new(link.Id, 3_000_000, 4_000_000)]
        };
        using var episode = Episode.Load(Scenario.Write(catalog.ForScenario(timed)), Scenario.Write(timed));
        for (int second = 0; second <= 5; second++)
        {
            if (second > 0) episode.Advance(1);
            Check.That(episode.NowUs == second * 1_000_000L && episode.Connection(a.Vehicle, a.Actor) &&
                episode.Connection(a.Actor, a.Vehicle) == (second is 0 or 2 or 4),
                $"Only the command channel follows its outages and final window closure at {second}s.");
        }
    }
}
