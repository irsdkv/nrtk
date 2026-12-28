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
        var (duration, _) = staff.BeginWork(tech.Id, "Осмотр", 10_000_000);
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
        FiveHours(source, a);
    }

    private static void FiveHours(Scenario scenario, ActorProfile template)
    {
        var single = template with { Human = true };
        var pair = single with { Actor = "Наблюдение" };
        var busy = single with { Actor = "Работа" };
        var idle = single with { Actor = "Назначен", InitialTasks = [new("1", "Ожидание")] };
        long now = 0;
        using var journal = new Journal();
        var staff = new Staff(scenario with { DurationUs = 18_001_000_000, Actors = [single, pair, busy, idle],
            People = [new(idle.Actor, idle.Side, true, true, 0, 0)] }, journal, () => now);
        staff.Assigned(single.Actor, 1, initial: true);
        staff.Assigned(pair.Actor, 2, initial: true);
        staff.Assigned(busy.Actor, 3, initial: true);
        staff.Start();
        Check.That(staff.FindWorker(idle.Side, null, 1) == null && staff.Prepare(idle.Actor, 1) != null,
            "An open assignment prevents a conflicting service job or handover even between actions.");
        for (int i = 0; i < 18_000; i++)
        {
            staff.Attend(busy.Actor, action: true);
            staff.Attend(busy.Actor);
            now += 1_000_000;
            staff.Advance();
        }
        var people = staff.View();
        var active = people.Single(p => p.Id == busy.Actor);
        var watch = people.Single(p => p.Id == pair.Actor);
        Check.That(active.OffMapWorkUs == now && watch.OffMapWorkUs == now && active.EffortUs == now &&
            active.Fatigue > watch.Fatigue && watch.Fatigue > people.Single(p => p.Id == single.Actor).Fatigue &&
            active.SleepDebt == watch.SleepDebt, "Five hours of concurrent duties count once with distinct workloads.");
        now += 1_000_000;
        staff.Advance();
        Check.That(staff.CanDecide(single.Actor) && !staff.CanDecide(busy.Actor),
            "Sustained load slows actual decisions before a quiet watch at the same time of day.");
    }
}
