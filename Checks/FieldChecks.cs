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
        Preset(scenario, basis, wall);
        var hull = basis.Design.Root;
        basis.Design.Parts[Array.IndexOf(basis.Design.Parts, hull)] = hull with
        {
            Profile = hull.Profile with { Resistance = hull.Profile.Resistance with { FragmentArmor = .75 } }
        };
        var hazard = new FieldSite("опасность", SiteKind.Tripwire, new(new(49, 80), .5, 1),
            new(4, 0, Material: MaterialClass.Fragment));
        var move = second with { CanDrive = true, Destination = new(44, 80) };
        var tool = new ImpactProfile(0, 0, WorkReachM: 3);
        var work = Start(tool, new(43, 80, 1), 3_000_000, [wall, hazard], move);
        work.Advance(2);
        Check.That(work.Machines[0].Charges == 0 && work.Fields.Obstacles.Count == 1 &&
            !work.Terrain.ClearRay(new(40, 80), 1, new(46, 80), 1, work.Fields.Obstacles),
            "The wall blocks the path until the paid work finishes.");
        var resumed = Episode.Resume(work.Snapshot());
        resumed.Advance(1);
        Check.That(resumed.Events.Count(e => e.Kind == "hazard") == 1
            && resumed.PartState(second.Vehicle, hull.Id).Durability == hull.Profile.Resistance.Durability - 1,
            "Before reaching the wall, the resumed hazard applies the hull’s material protection once.");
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

    private static void Preset(Scenario scenario, Build basis, FieldSite wall)
    {
        var preset = FieldCatalog.All.Single(p => p.SourceId == "courier" && p.Variant == "Катковый трал");
        var roller = FieldCatalog.Create(preset);
        var actor = scenario.Actors[0] with { Directive = new("Работай 43 80 1,0") };
        var setup = scenario with
        {
            DurationUs = 36_000_000, Sites = [wall],
            Actors = [actor, scenario.Actors[1] with { Charter = "Жди" }],
            Vehicles = [new(actor.Vehicle, roller.Id, roller.Version, new(new(40, 80), 0)), scenario.Vehicles[1]]
        };
        string catalog = Scenario.Write(new Catalog(2, [roller, basis]));
        using var run = Episode.Load(catalog, Scenario.Write(setup));
        run.Advance(5);
        var sent = run.EventsFor(actor.Actor).First(e => e.Request != null);
        var started = run.Events.Single(e => e.Kind == "accepted");
        Check.That(sent.Request is { Part: "payload", Load: "Рабочий цикл", TargetZ: 1 } &&
            sent.Input!.Self!.Devices.Any(d => d.WorkReachM == 4 && d.Charges == preset.Charges) &&
            sent.TimeUs > setup.IntervalUs && started.TimeUs > sent.TimeUs &&
            run.Fields.Work.Single().DueUs == started.TimeUs + 30_000_000 &&
            run.Machines[0].Charges == preset.Charges - 1 && run.Fields.ActiveSites.Count == 1,
            "The remote reference operator waits for telemetry. Delivery starts a single paid 30-second work cycle.");
        using var resumed = Episode.Resume(run.Snapshot());
        run.SetCharter(actor.Actor, "Без воздействия");
        resumed.SetCharter(actor.Actor, "Без воздействия");
        run.RunToEnd();
        resumed.RunToEnd();
        Check.That(run.Snapshot() == resumed.Snapshot() && resumed.Fields.ActiveSites.Count == 0 &&
            resumed.EventsFor(actor.Actor).Count(e => e.Request != null) == 1 &&
            resumed.Events.Single(e => e.Kind == "work.done").TimeUs == started.TimeUs + 30_000_000 &&
            resumed.Machines[0].Charges == preset.Charges - 1 && resumed.Machines[0].Pose == setup.Vehicles[0].Start,
            "A separate default waypoint must not interrupt the job or consume another charge on resume.");
        using var miss = Episode.Load(catalog, Scenario.Write(setup with { Sites = [], DurationUs = 12_000_000 }));
        miss.Advance(7);
        Check.That(miss.EventsFor(actor.Actor).Count(e => e.Request != null) == 1,
            "A refused work instruction is not reissued on every fresh snapshot.");
        miss.SetDirective(actor.Actor, actor.Directive);
        miss.RunToEnd();
        Check.That(miss.Events.Count(e => e.Kind == "refused" && e.Detail.Contains("участка")) == 2 &&
            miss.Machines[0].Charges == preset.Charges && miss.Fields.Work.Count == 0,
            "Reissuing identical text permits a fresh attempt. Only the receiver checks the site before spending.");
        var task = actor with { Directive = null, InitialTasks = [new("one", actor.Directive!.Text)] };
        using var late = Episode.Load(catalog, Scenario.Write(setup with
        {
            Actors = [task, setup.Actors[1]], CommandLifetimeUs = 100_000
        }));
        late.Advance(3);
        using var copy = Episode.Resume(late.Snapshot());
        copy.SetDirective(actor.Actor, new("Действуй", "one"));
        copy.Advance(6);
        Check.That(copy.EventsFor(actor.Actor).Count(e => e.Request != null) == 1 && copy.Fields.Work.Count == 0 &&
            copy.Events.Any(e => e.Kind == "refused" && e.Detail.Contains("срока")) &&
            copy.Machines[0].Charges == preset.Charges,
            "A late command cannot start work. An unrelated task binding cannot repeat the task's order.");
        copy.SetDirective(actor.Actor, new("Без воздействия; К точке 38 81", "one"));
        copy.Advance(1);
        Check.That(copy.EventsFor(actor.Actor).Last(e => e.Request != null).Request is
            { Function: FunctionKind.Drive, Target: { X: 38, Y: 81 } },
            "The operator can explicitly reposition without repeating the task's work order.");
    }
}
