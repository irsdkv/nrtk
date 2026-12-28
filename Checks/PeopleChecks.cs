namespace Nrtk;

static class PeopleChecks
{
    public static void Run()
    {
        string Read(string name) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Scenario", name));
        var s = Scenario.Read<Scenario>(Read("pass.json"));
        var a = s.Actors[0] with { Human = true };
        var b = s.Actors[1] with { Human = true, Local = true };
        var p = new PersonProfile(a.Actor, a.Side, true, false, .5, .25)
        {
            Rest = [new(2_500_000, 4_000_000, false), new(4_000_000, 6_500_000, true)]
        };
        var profile = s with { DurationUs = 8_000_000, Actors = [a, b], People = [p] };
        Episode Start(Scenario setup) => Episode.Load(Read("catalog.json"), Scenario.Write(setup));
        using var e = Start(profile);
        e.Advance(3);
        var pause = e.People.Single(x => x.Id == a.Actor);
        e.Paused = true;
        e.Advance(3);
        Check.That(e.People.Contains(pause) && pause is { Duty: Duty.Break, OffMapWorkUs: 2_500_000, BreakUs: 500_000 },
            "Two active functions share a person. Rest starts between decisions and stops with the clock.");
        e.Paused = false;
        using var resumed = Episode.Resume(e.Snapshot());
        e.RunToEnd();
        resumed.RunToEnd();
        var result = e.People.Single(x => x.Id == a.Actor);
        Check.That(result is { Duty: Duty.Working, BreakUs: 1_500_000, SleepUs: 2_500_000, OffMapWorkUs: 4_000_000 } &&
            result.SleepDebt < p.SleepDebt && result.Fatigue < p.Fatigue &&
            e.EventsFor(a.Actor).Count(x => x.Kind == "decision") == 2 &&
            e.EventsFor(b.Actor).Count(x => x.Kind == "decision") == 8 &&
            resumed.Snapshot() == e.Snapshot(),
            "Sleep repays debt, the fatigued operator decides less often, continuation preserves all activity segments.");

        using var night = Start(profile with { Environment = new() { StartSecond = 0 } });
        night.RunToEnd();
        Check.That(night.EventsFor(b.Actor).Count(x => x.Kind == "decision") == 4,
            "The same rested operator gets a slower decision cadence at night.");

        var command = Scenario.Read<Scenario>(Read("command.json"));
        using var reports = Start(command);
        reports.RunToEnd();
        var observer = reports.People.Single(p => p.Id == "Дозор");
        int actions = reports.EventsFor("Дозор").Count(e => e.Decision?.Reply?.Actions.Length > 0);
        Check.That(reports.View("Старший").Inbox.Any(m => m.Sender == "Дозор" && m.Forwarded != null) &&
            actions > 0 && observer.OffMapWorkUs > actions * 2_000_000L && observer.WaitUs > 0 &&
            observer.WaitUs + observer.OffMapWorkUs == reports.NowUs &&
            observer.EffortUs == observer.OffMapWorkUs * .625 && observer.Fatigue > 0,
            "New observations cost effort even between the reports made without a control post.");

        using var idle = Start(command with { Actors = [.. command.Actors.Select(x => x.Actor != "Дозор" ? x :
            x with { Feeds = [], InitialTasks = [new("1", "Ожидание"), new("2", "Ожидание")] })] });
        idle.RunToEnd();
        Check.That(idle.People.Single(p => p.Id == "Дозор") is { OffMapWorkUs: 0, EffortUs: 0 } &&
            idle.EventsFor("Дозор").Any(e => e.Kind == "decision"),
            "Polling with two open tasks but no new data or action does not cost a full shift.");

        var sender = a with { CanDrive = false, CanUsePayload = false, Local = true,
            Addresses = [new("Связист")], Briefing = new("Связист", "Проверка") };
        var peer = sender with { Actor = "Связист", Briefing = null, Addresses = [] };
        using var mail = Start(s with { DurationUs = 5_000_000, Actors = [sender, peer, s.Actors[1]] });
        mail.Advance(1);
        using var copy = Episode.Resume(mail.Snapshot());
        mail.RunToEnd();
        copy.RunToEnd();
        Check.That(mail.View(peer.Actor).Inbox.Count == 1 &&
            mail.People.Single(p => p.Id == sender.Actor).OnMapWorkUs == 2_000_000 &&
            mail.People.Single(p => p.Id == peer.Actor).OnMapWorkUs == 1_000_000 &&
            copy.Snapshot() == mail.Snapshot(),
            "An actual reply and receipt start bounded work once, including across a save with both windows open.");

        var at = s.Vehicles[0].Start.Position;
        var hazard = new FieldSite("опасность", SiteKind.Tripwire, new(at, .5, 1), new(1000, 0));
        using var risk = Start(profile with
        {
            Sites = [hazard], Actors = [a with { Local = true }, b],
            People = [new("Мастер", a.Side, false, true, .2, .1)]
        });
        using var recovered = Episode.Resume(risk.Snapshot());
        risk.RunToEnd();
        recovered.RunToEnd();
        Check.That(risk.People.Single(x => x.Id == a.Actor) is { Duty: Duty.Lost, LostUs: 0, OnMapWorkUs: 0 } &&
            risk.People.Single(x => x.Id == "Мастер") is { Duty: Duty.Waiting, WaitUs: 8_000_000 } &&
            risk.Events.Count(x => x.Kind == "person-lost") == 1 && risk.Snapshot() == recovered.Snapshot() &&
            risk.EventsFor(a.Actor).All(x => x.Kind != "decision"),
            "Loss follows the occupied unit alone, survives rest boundaries and ends the actor's work.");
    }
}
