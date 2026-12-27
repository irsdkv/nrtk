namespace Nrtk;

static class FieldChecks
{
    public static void Run()
    {
        string Read(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Scenario", file));
        var scenario = Scenario.Read<Scenario>(Read("pass.json"));
        var first = scenario.Actors[0] with { Local = true, CanDrive = false };
        var second = scenario.Actors[1] with { Local = true, CanUsePayload = false, CanDrive = false };
        var basis = Scenario.Read<Catalog>(Read("catalog.json")).Get("Гранит", 1);
        var build = basis with { Assembly = basis.Assembly with { Charges = 1 } };

        Episode Start(ImpactProfile impact, Transform3 target, long delay, FieldSite[] sites,
            ActorProfile other)
        {
            var source = build with
            {
                Id = "Источник",
                Effect = new(new("Применение", delay, delay, 1), new("Ресурс", 1, 1), impact)
            };
            var setup = scenario with
            {
                Actors = [first with { FieldTarget = target }, other],
                Vehicles = [new(first.Vehicle, source.Id, 1, new(new(40, 80), 0)),
                    new(second.Vehicle, basis.Id, 1, new(new(54, 80), Math.PI))],
                Sites = sites, DurationUs = 7_000_000, Environment = new() { StartSecond = 0 }
            };
            return Episode.Load(Scenario.Write(new Catalog(2, [source, basis])), Scenario.Write(setup));
        }

        var light = new ImpactProfile(0, 0, 3, new(1_750_000, .9, 1));
        var at = new Transform3(54, 80, 1);
        var lit = Start(light, at, 250_000, [], second);
        lit.Advance(2);
        var continuation = Episode.Resume(lit.Snapshot());
        Check.That(lit.Machines[0].Charges == 0 && lit.Fields.Light(new(54, 80), 1, lit.NowUs, .2) == .9 &&
            lit.Fields.Light(new(40, 80), 1, lit.NowUs, .2) == .2 && lit.EventsFor(first.Actor).All(e => e.Kind != "zone.start"),
            "A finite light changes local illumination without broadcasting a world event.");
        lit.RunToEnd();
        continuation.RunToEnd();
        Check.That(continuation.Snapshot() == lit.Snapshot() && lit.Fields.Zones.Count == 0 &&
            lit.Events.Single(e => e.Kind == "zone.end").TimeUs == 3_000_000,
            "A consumed dose is not reissued on load and expires on the exact sample boundary.");

        var wall = new FieldSite("завал", SiteKind.Rubble, new(new(43, 80), 1, 2));
        var hazard = new FieldSite("опасность", SiteKind.Tripwire, new(new(49, 80), .5, 1), new(4, 0));
        var move = second with { CanDrive = true, Destination = new(44, 80) };
        var tool = new ImpactProfile(0, 0, WorkReachM: 3);
        var work = Start(tool, new(43, 80, 1), 3_000_000, [wall, hazard], move);
        work.Advance(2);
        Check.That(work.Machines[0].Charges == 0 && work.Fields.Obstacles.Count == 1 &&
            !work.Terrain.ClearRay(new(40, 80), 1, new(46, 80), 1, work.Fields.Obstacles),
            "The wall blocks the path until the paid work finishes.");
        var resumed = Episode.Resume(work.Snapshot());
        work.RunToEnd();
        resumed.RunToEnd();
        Check.That(work.Snapshot() == resumed.Snapshot() && work.Fields.ActiveSites.Count == 0 &&
            work.Events.Single(e => e.Kind == "work.done").TimeUs == 4_000_000 &&
            work.Events.Count(e => e.Kind == "hazard") == 1 && work.Machines[1].Pose.Position == move.Destination,
            "One hazard triggers during movement, one completed job opens the route, including after load.");
        build = build with { Assembly = build.Assembly with { Battery = new(110_000_000, 510) } };
        var interrupted = Start(tool, new(43, 80, 1), 3_000_000, [wall, hazard], move);
        interrupted.RunToEnd();
        Check.That(interrupted.Fields.Obstacles.Count == 1 && interrupted.Machines[0].Charges == 0 &&
            interrupted.Events.Count(e => e.Kind == "work.interrupted") == 1 &&
            interrupted.Machines[1].Pose.Position.X >= 45,
            "Losing power interrupts work without clearing the site or refunding a used material.");

        // One idle second, samples at 0 and 1 s, exactly one admission.
        long capacity = (long)(basis.Drive.IdleWatts * 1_000_000) + 2 * basis.Assembly.SampleUj + basis.Assembly.ShotUj;
        build = build with { Assembly = build.Assembly with { Battery = new(capacity, 510) } };
        var empty = Start(tool, new(43, 80, 1), 3_000_000, [wall], second);
        empty.Advance(1);
        var saved = Episode.Resume(empty.Snapshot());
        Check.That(saved.Machines[0] is { EnergyUj: 0, Charges: 0 } && saved.Fields.Capture().Work.Length == 0 &&
            saved.Events.Single(e => e.Kind == "accepted").TimeUs == 1_000_000 &&
            saved.Events.Single(e => e.Kind == "work.interrupted").TimeUs == 1_000_000,
            "An admission using the last energy interrupts immediately, before the same-time save.");
        saved.RunToEnd();
        Check.That(saved.Fields.Obstacles.Count == 1 && saved.Events.Count(e => e.Kind == "work.interrupted") == 1,
            "Resuming the exhausted tool must not complete or interrupt that job again.");
    }
}
