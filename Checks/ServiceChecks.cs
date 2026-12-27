namespace Nrtk;

static class ServiceChecks
{
    public static void Run()
    {
        string Read(string name) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Scenario", name));
        var baseline = Scenario.Read<Scenario>(Read("pass.json"));
        var location = baseline.Vehicles[1].Start.Position;
        var setup = baseline with
        {
            DurationUs = 6_000_000,
            Actors = [.. baseline.Actors.Select(a => a with { Charter = "Жди" })],
            Boards = [new("Север", "Бюро", [], [])],
            Terminals = [new("узел", "", "", 4096, Addresses: ["Бюро"],
                Station: new(new(25, 85, 1), "Север", new())),
                new("стол", "", "", 4096, Addresses: ["Альфа"], Station: new(new(27, 85, 1), "Север", new()))],
            Resources = [new("сеть", 1024)],
            Links = [new("канал", "узел", "стол", ["сеть"], 1024, 250_000)],
            Networks = [new("канал", 1_500_000, 4_000_000)],
            Reports = [new("Бюро", "Альфа", 500_000, location, 5, 1, 1),
                new("Бюро", "Альфа", 750_000, location, 5, 1, 1, Radio: true)],
            Impacts = [new("Бюро", 2_250_000, location, 2, 1, 1)]
        };
        using var battle = Episode.Load(Read("catalog.json"), Scenario.Write(setup));
        battle.Advance(1);
        Check.That(!battle.Connection("Бюро", "Альфа") && battle.View("Альфа").Inbox.IsEmpty,
            "The observation must wait for the external network.");
        battle.Advance(1);
        Check.That(battle.Connection("Бюро", "Альфа") && battle.View("Альфа").Inbox.IsEmpty,
            "A network window cannot bypass the queue, throughput or transport delay.");
        using var copy = Episode.Resume(battle.Snapshot());
        battle.RunToEnd();
        copy.RunToEnd();
        Check.That(!copy.Connection("Бюро", "Альфа") &&
            copy.View("Альфа").Inbox is [{ Sender: "Бюро", Forwarded.SampleUs: 500_000, ReceivedUs: 2_750_000 }] &&
            copy.View("Бета").Inbox.IsEmpty && copy.Events.Count(e => e.Kind == "service-impact") == 1 &&
            copy.Events.Any(e => e.Kind == "effect.hit" && e.Source == "Бюро") && copy.Snapshot() == battle.Snapshot(),
            "Only a detected observation should arrive. A silent emitter gives no report. Resume must preserve the scheduled effect.");

        // The goal and the first route recheck fall on the decision boundary.
        var north = setup.Vehicles[0];
        var ending = setup with
        {
            EndWhen = setup.Goals[0].Side,
            Goals = [setup.Goals[0] with { Center = north.Start.Position, Function = FunctionKind.Drive }, setup.Goals[1]],
            Vehicles = [north with { Conditions = [new("drive", OutageUntilUs: setup.IntervalUs)] }, setup.Vehicles[1]],
            Reports = [setup.Reports[0] with { AtUs = 0 }]
        };
        foreach (long open in new long[] { setup.IntervalUs, 1_500_000 })
        {
            using var stopped = Episode.Load(Read("catalog.json"), Scenario.Write(ending with
            {
                Networks = [setup.Networks[0] with { OpenUs = open }]
            }));
            stopped.RunToEnd();
            Check.That(stopped.EndedEarly && stopped.NowUs == setup.IntervalUs &&
                stopped.Events.Any(e => e.Kind == "queued") && !stopped.Events.Any(e => e.Kind is "sending" or "decision"),
                "An early goal leaves the report queued without starting another transfer or committing a group.");
            using var saved = Episode.Resume(stopped.Snapshot());
            Check.That(saved.Snapshot() == stopped.Snapshot(), "A due route check must settle before the final save.");
        }
    }
}
