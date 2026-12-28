namespace Nrtk;

static class CommunicationChecks
{
    public static void Run()
    {
        string Read(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Scenario", file));
        var battle = Episode.Load(Read("catalog.json"), Read("communications.json"));
        battle.Advance(2);
        var resumed = Episode.Resume(battle.Snapshot());
        battle.Advance(2);
        Check.That(battle.View("Кадр").Inbox.Count == 1 && battle.View("Эхо").Inbox.Count == 0 &&
            !battle.EventsFor("Альфа").Any(e => e.Kind == "ack") &&
            battle.Events.Any(e => e.Source == "Кадр" && e.Kind == "interrupted"),
            "Only one recipient heard the multicast. The interrupted acknowledgment cannot inform the sender.");
        battle.Advance(14);
        resumed.Advance(16);
        var sender = battle.EventsFor("Альфа");
        Check.That(resumed.Snapshot() == battle.Snapshot() &&
            sender.Count(e => e.Kind == "ack" && (e.Detail.Contains("Кадр") || e.Detail.Contains("Эхо"))) == 2 &&
            battle.View("Кадр").Inbox.Count == 1 && battle.View("Эхо").Inbox.Count == 1 &&
            battle.View("Кадр").Marks is [{ Mark.Version: 1 }] &&
            battle.View("Эхо").Marks is [{ Mark.Version: 1 }] &&
            battle.EventsFor("Дозорный").Any(e => e.Input?.Observations.Any(o => o.Channel == SensorChannel.Radio) == true),
            "Retry through the same transmitter, acknowledge both copies, issue once and deliver independent service reads.");

        battle.CutLine("Резерв", "node-1");
        battle.Advance(4);
        Check.That(battle.Nodes("Резерв")[1].Selected, "The operator selected a wired spare.");
        battle.CutLine("Резерв", "node-2");
        battle.Advance(3);
        resumed = Episode.Resume(battle.Snapshot());
        resumed.Advance(3);
        battle.Advance(3);
        Check.That(battle.Nodes("Резерв")[2] is { Selected: true, Stowed: false } &&
            resumed.Snapshot() == battle.Snapshot(), "A paid deployment survives a save during the operation.");
        battle.CutLine("Резерв", "node-3");
        battle.RunToEnd();
        Check.That(battle.Nodes("Резерв").All(n => !n.Connected) && !battle.Connection("Связист", "Сводка") &&
            battle.View("Связист").Marks.Length == 1,
            "An exhausted kit cannot fetch new marks or erase its old copy.");
        Briefings(Read("catalog.json"), Scenario.Read<Scenario>(Read("communications.json")));
        Capacity(Read("catalog.json"), Scenario.Read<Scenario>(Read("pass.json")));
    }

    private static void Capacity(string catalog, Scenario setup)
    {
        void Reject(Scenario scenario, string size, string queue)
        {
            try { using var invalid = Episode.Load(catalog, Scenario.Write(scenario)); }
            catch (InvalidDataException e) when (e.Message.Contains(size) && e.Message.Contains(queue)) { return; }
            throw new Exception("An indivisible packet must fit the assigned source and a possible relay path.");
        }
        var actor = setup.Actors[0] with { Interpretation = new(), Addresses = [new(setup.Actors[1].Actor)] };
        setup = setup with { Actors = [actor, setup.Actors[1]] };
        Reject(setup with { Mail = new(MessageBytes: 9000) }, "9000", "8192");
        Reject(setup with { Mail = new(AckBytes: 9000) }, "9000", "8192");
        Reject(setup with { Live = new(8100, RawBytes: 100) }, "8200", "8192");

        TerminalProfile Relay(string name, int bytes) => new(name, "", "", bytes, true,
            Station: new(new(30, 80, 1), actor.Side, new(), Available: false));
        var via = setup with
        {
            Actors = [actor with { CanDrive = false, CanUsePayload = false, Addresses = [] }, setup.Actors[1]],
            Terminals = [new("source", actor.Vehicle, "radio", 256, Addresses: [actor.Vehicle]),
                Relay("small", 255), Relay("desk", 128) with { Addresses = [actor.Actor] }],
            Resources = [new("air", 512)],
            Links = [new("in", "source", "small", ["air"], 512, 0), new("out", "small", "desk", ["air"], 512, 0)]
        };
        Reject(via with { Terminals = [via.Terminals[0] with { QueueBytes = 254 }, .. via.Terminals.Skip(1)] },
            "256", "254");
        Reject(via, "256", "255");
        using var disconnected = Episode.Load(catalog, Scenario.Write(via with { Links = [] }));
        using var possible = Episode.Load(catalog, Scenario.Write(via with
        {
            Terminals = [.. via.Terminals, Relay("fit", 256)],
            Links = [.. via.Links, new("next", "source", "fit", ["air"], 512, 0),
                new("last", "fit", "desk", ["air"], 512, 0)]
        }));
        Check.That(!possible.Connection(actor.Vehicle, actor.Actor) && possible.View(actor.Actor).Self == null &&
            possible.Events.Any(e => e.Source == actor.Vehicle && e.Kind == "overflow"),
            "A fitting offline route is a valid scenario even when the current queue or link prevents delivery.");
    }

    private static void Briefings(string catalog, Scenario scenario)
    {
        var sender = scenario.Actors.Single(a => a.Actor == "Альфа") with
            { CanDrive = false, CanUsePayload = false, Feeds = [] };
        var board = scenario.Boards.Single();
        var grant = board.Grants.Single(g => g.Actor == sender.Actor);
        var shared = scenario with
        {
            Actors = [.. scenario.Actors, sender with { Actor = "Смена" }, sender with { Actor = "Пост", Vehicle = "" }],
            Terminals = scenario.Terminals.Select(t => t.Id == sender.Actor
                ? t with { Addresses = [sender.Actor, "Смена", "Пост"] } : t).ToArray(),
            Boards = [board with { Grants = [.. board.Grants, grant with { Actor = "Смена" }, grant with { Actor = "Пост" }] }],
            Mail = scenario.Mail with { MessageBytes = 128 }
        };
        using var battle = Episode.Load(catalog, Scenario.Write(shared));
        battle.Advance(18);
        var marks = battle.View("Кадр").Marks.Select(m => m.Mark).ToArray();
        Check.That(marks.Length == 3 && marks.All(m => m.Id == m.Author && m.Version == 1) &&
            marks.Select(m => m.Author).ToHashSet().SetEquals(["Альфа", "Смена", "Пост"]),
            "Operators sharing a machine or working without one publish independent initial reports.");
    }
}
