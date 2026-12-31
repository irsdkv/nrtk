namespace Nrtk;

static class WaypointChecks
{
    public static void Run()
    {
        string Read(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Scenario", file));
        var basis = Scenario.Read<Scenario>(Read("pass.json"));
        var build = Scenario.Read<Catalog>(Read("catalog.json")).Get("Гранит", 1);
        Point[] approach = [new(44, 44), new(64, 44)];
        Point[] back = [new(64, 44), new(44, 44)];
        var charter = ReferenceProgram.WaypointCharter(approach, back);
        Check.That(ReferenceProgram.Preview(charter).All(p => p.Syntax == ReferenceSyntax.Command) &&
            ReferenceProgram.Preview("Через точку X Y; Обратно через точку 200 80", new Terrain(Terrain.City)) is
                [(_, ReferenceSyntax.Invalid), (_, ReferenceSyntax.OutsideMap)],
            "Authored waypoint clauses use the existing visible syntax and map validation.");
        var driver = basis.Actors[0] with
        {
            Charter = charter, Local = true, CanUsePayload = false, Destination = new(80, 44)
        };
        var plan = basis with
        {
            Map = Terrain.City, PlayerSide = driver.Side, DurationUs = 90_000_000,
            Actors = [driver, basis.Actors[1] with { Charter = "Жди", Local = true, CanUsePayload = false }],
            Vehicles = [basis.Vehicles[0] with { Start = new(new(44, 80), -Math.PI / 2) }, basis.Vehicles[1]]
        };
        using var run = Episode.Load(Scenario.Write(new Catalog(2, [build])), Scenario.Write(plan));
        run.Advance(6);
        run.SetDirective(driver.Actor, new("Остановись"));
        run.Advance(3);
        Point stopped = run.Machines[0].Pose.Position;
        using var loaded = Episode.Resume(run.Snapshot());
        foreach (var game in new[] { run, loaded }) game.Advance(3);
        Check.That(run.Machines[0].Pose.Position == stopped && run.Snapshot() == loaded.Snapshot(),
            "An explicit stop holds across a saved multi-point route without autonomous restart.");
        foreach (var game in new[] { run, loaded })
        {
            game.SetDirective(driver.Actor, null);
            game.Advance(55);
        }
        var points = run.EventsFor(driver.Actor).Where(e => e.Request?.Function == FunctionKind.Drive)
            .Select(e => e.Request!.Target).ToArray();
        Check.That(approach.All(points.Contains) && points.Contains(driver.Destination) &&
            run.Machines[0].Pose.Position.DistanceTo(driver.Destination) <= 1 &&
            !run.Events.Any(e => e.Kind == "contact" && e.Source == driver.Vehicle) &&
            run.Snapshot() == loaded.Snapshot(),
            "The ordinary vehicle follows authored streets around the building, resumes its progress and reaches the final sector.");

        var program = new ReferenceProgram();
        ProgramReply Decide(ActorView input, string memory = "{}") =>
            program.DecideAsync(new(default, input, memory), default).Result;
        var current = run.View(driver.Actor);
        var commanded = current with { Brief = current.Brief with
            { Directive = new("К точке 50 80", null, TextAuthor.Player, current.NowUs), DirectiveRevision = 10 } };
        Check.That(Decide(commanded).Actions.Single().Command?.Target == new Point(50, 80) &&
            Decide(commanded with { Brief = commanded.Brief with
                { Directive = new("Жди", null, TextAuthor.Player, current.NowUs) } }).Actions.Length == 0,
            "A player point or wait overrides the declared route.");
        var task = current with { Brief = current.Brief with { Tasks =
            [new("route", "К точке 50 70", new(50, 70), "lead", "lead", 1, 0, TaskState.Active)] } };
        Check.That(Decide(task).Actions.Single().Command?.Target == new Point(50, 70),
            "An ordinary task is not redirected through an inherited charter route.");
        var taskRoute = task with { Brief = task.Brief with { Tasks =
            [task.Brief.Tasks[0] with { Text = "Через точку 60 70" }] } };
        Check.That(Decide(taskRoute).Actions.Single().Command?.Target == new Point(60, 70),
            "A higher-priority task can author its own waypoint plan and final destination.");

        var returning = current with { Objective = new(driver.Side, new(100, 80), 8, FunctionKind.Drive, [driver.Vehicle], true)
            { Contest = new(BattleKind.Flag, true, 0, new(0, FlagState.Carried), new(44, 80), 8, true) } };
        var answer = Decide(returning);
        Check.That(answer.Actions.Single().Command?.Target == back[0] &&
            Decide(returning with { NowUs = returning.NowUs + driver.MaxAgeUs }).Actions.Length == 0,
            "The existing delivered own carrying cue selects return waypoints, while stale navigation cannot advance them.");
        ReferenceProgram.Validate(ProgramSpec.Reference, answer.Memory);
        var legacy = current with { Brief = current.Brief with
            { Charter = current.Brief.Charter with { Text = "К точке 60 80" } } };
        Check.That(Decide(legacy).Memory?.Contains("Waypoints") == false,
            "An ordinary actor retains the legacy memory shape without waypoint opt-in.");
    }
}
