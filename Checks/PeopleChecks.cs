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
