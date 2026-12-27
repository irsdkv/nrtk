namespace Nrtk;

static class StaffChecks
{
    public static void Run()
    {
        string file = Path.Combine(AppContext.BaseDirectory, "Scenario", "pass.json");
        var source = Scenario.Read<Scenario>(File.ReadAllText(file));
        var a = source.Actors[0];
        var tech = new PersonProfile("Мастер", a.Side, false, true, .5, .5)
        {
            Rest = [new(13_750_000, 15_000_000, true)]
        };
        var scenario = source with { People = [tech] };
        long t = 0;
        using var journal = new Journal();
        var staff = new Staff(scenario, journal, () => t, [tech.Id]);
        staff.Start();
        string? Worker(string? vehicle, long baseUs = 10_000_000) => staff.FindWorker(a.Side, vehicle, baseUs);
        Check.That(staff.Available(tech.Id) && Worker(null) == null, "Reserve does not staff the queue at a distance.");
        staff.Reserve(tech.Id, "1");
        Check.That(!staff.Available(tech.Id) && Worker(a.Vehicle) == null, "No double reservation or service in transit.");
        staff.Activate(tech.Id, "1", a.Vehicle);
        Check.That(Worker(null) == null && Worker(a.Vehicle, 10_000_001) == null && Worker(a.Vehicle) == tech.Id,
            "Check physical site and actual duration against the remaining shift.");
        long duration = staff.BeginWork(tech.Id, "Осмотр", 10_000_000);
        Check.That(duration == 13_750_000 && Worker(a.Vehicle) == null && !staff.CanReturn(tech.Id),
            "Initial fatigue and debt change work time and prevent simultaneous reassignment.");
        t = duration;
        staff.Advance();
        Check.That(staff.Working(tech.Id, "Осмотр"), "A completed job survives rest starting at its exact end.");
        staff.EndWork(tech.Id, "Осмотр");
        t = 15_000_000;
        staff.Advance();
        Check.That(staff.CanReturn(tech.Id), "Waking permits withdrawal.");
        staff.Reserve(tech.Id, "1");
        Check.That(Worker(a.Vehicle) == null && staff.View().Single().Vehicle == a.Vehicle,
            "A recalled technician waits on site without taking another job.");
        staff.Depart(tech.Id);
        staff.Lose(a.Vehicle);
        staff.Return(tech.Id);
        Check.That(staff.Available(tech.Id) && staff.View().Single() is { OnMapWorkUs: 13_750_000,
            Vehicle: null, SleepUs: 1_250_000, Fatigue: > .5 },
            "Returning preserves labor, fatigue and rest; transit detaches the former site.");
    }
}
