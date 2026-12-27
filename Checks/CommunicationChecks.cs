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
    }
}
