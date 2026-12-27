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
