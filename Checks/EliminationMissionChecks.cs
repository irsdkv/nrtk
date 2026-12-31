namespace Nrtk;

static class EliminationMissionChecks
{
    public static void Run()
    {
        string Read(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Scenario", file));
        var seed = Scenario.Read<Scenario>(Read("pass.json"));
        var catalog = FieldCatalog.Extend(Scenario.Read<Catalog>(Read("catalog.json")));
        Build Build(string name) => catalog.Builds.Single(b => b.Origin?.Name == name);
        var gun = Build("Флюорит");
        var scout = Build("Кремень Вышка");
        var light = Build("Самородок Лента");
        var protectedBuild = Build("Шельф");
        string search = ReferenceProgram.WaypointCharter([new(400, 600), new(800, 600), new(800, 1000)], repeat: true);
        string escape = ReferenceProgram.WaypointCharter([new(800, 1000), new(800, 1400), new(400, 1400)], repeat: true);
        string distant = ReferenceProgram.WaypointCharter([new(1200, 1400), new(1600, 1400), new(1600, 1000), new(1200, 1000)], repeat: true);
        PreparedMachine Machine(string side, string actor, string car, Build build, Point start,
            Point end, string charter, bool payload = false, bool scoring = true) => new(
                new ActorProfile(side, actor, car, end, true, payload, 15_000_000, true)
                { Role = ActorRole.Onboard, Charter = charter, ReceivePublicObjective = !scoring },
                build, new(start, 0), scoring);
        Scenario Plan(bool reports) => PreparedTeams.Compose(seed with
        {
            Map = "district-ruins-1", DurationUs = 180_000_000, EndWhen = "Север",
            Contest = new(BattleKind.Elimination),
            Goals = [new("Север", default, 0, FunctionKind.Drive), new("Юг", default, 0, FunctionKind.Drive)]
        },
        [
            Machine("Север", "Поиск", "Искатель", gun, new(400, 1000), new(400, 1000), "Ищи противника; " + search, true),
            Machine("Север", "Дозор", "Наблюдатель", scout, new(560, 960), new(560, 960),
                "Разведывай позицию" + (reports ? "; Доложи Поиск" : ""), scoring: false),
            Machine("Юг", "Выход", "Первая", protectedBuild, new(560, 1000), new(400, 1000), "Сохраняй машину; " + escape),
            Machine("Юг", "Обход", "Вторая", light, new(1200, 1200), new(1200, 1200), "Сохраняй машину; " + distant)
        ], "Поиск", "Выход");
        string builds = Scenario.Write(new Catalog(2, [gun, scout, light, protectedBuild]));
        using var informed = Episode.Load(builds, Scenario.Write(Plan(true)));
        using var silent = Episode.Load(builds, Scenario.Write(Plan(false)));
        informed.Advance(20);
        using var resumed = Episode.Resume(informed.Snapshot());
        informed.RunToEnd();
        resumed.RunToEnd();
        silent.RunToEnd();
        var investigations = informed.EventsFor("Поиск").Where(e => e.Request?.Function == FunctionKind.Drive &&
            e.Detail.Contains("полученную отметку")).ToArray();
        int Shots(Episode game) => gun.Assembly.Charges - game.Machines.Single(m => m.Vehicle == "Искатель").Charges;
        Console.WriteLine($"Elimination role play: {investigations.Length} report approaches; " +
            $"informed/silent actual charges spent {Shots(informed)}/{Shots(silent)}; " +
            $"actual hit events {informed.Events.Count(e => e.Kind == "effect.hit")}");
        Check.That(investigations.Length > 0 && investigations.All(e => e.Input?.Inbox.Any(i => i.Forwarded != null) == true) &&
            silent.EventsFor("Поиск").All(e => !e.Detail.Contains("полученную отметку")),
            "Only actually delivered reports interrupt the hunter's declared search, without a private target roster.");
        Check.That(Shots(informed) > 0 && Shots(silent) == 0 && informed.Events.Any(e => e.Kind == "effect.hit") &&
            informed.EventsFor("Поиск").Where(e => e.Request?.Function == FunctionKind.Payload)
                .All(e => e.Input?.Contact is { Source: "Искатель", Environmental: false }),
            "The reported approach leads to real personal observation and ordinary fire; a report alone never fires.");
        var survival = informed.EventsFor("Обход").Where(e => e.Request?.Function == FunctionKind.Drive).ToArray();
        Check.That(survival.Select(e => e.Request!.Target).Distinct().Count() > 1 &&
            survival.All(e => e.Request!.Target != default) && informed.Snapshot() == resumed.Snapshot() &&
            informed.View("Поиск").Objective is { Center: { X: 0, Y: 0 }, Vehicles: ["Искатель"] },
            "Protected platforms follow their authored survival streets; the absent goal circle never attracts movement, and save/load is exact.");

        CheckOverrides(informed.View("Поиск"));
        Check.That(ReferenceProgram.Preview("Ищи противника; Сохраняй машину").All(p => p.Syntax == ReferenceSyntax.Command),
            "Elimination duties are explicit editable phrases.");
    }

    private static void CheckOverrides(ActorView current)
    {
        var program = new ReferenceProgram();
        ProgramReply Decide(ActorView input, string memory = "{}") => program.DecideAsync(new(default, input, memory), default).Result;
        long now = current.NowUs;
        var self = current.Self! with { SampleUs = now, Pose = new(new(400, 1000), 0), Drive = true,
            Payload = true, Charges = 3, NavigationAvailable = true, Guidance = null };
        var mark = new Contact("Наблюдатель", now, new(500, 1000), 1);
        var view = current with
        {
            Self = self, SelfReceivedUs = now, Contact = null, ContactReceivedUs = null,
            Streams = [], Inbox = [new(1, "Дозор", now, now, "Отметка", mark)],
            Brief = current.Brief with { Directive = null, Tasks = [] }
        };
        var checking = Decide(view);
        Check.That(checking.Actions.Length == 1, checking.Reason);
        Point target = checking.Actions.Single().Command!.Target;
        Check.That(target != mark.Estimate && target.DistanceTo(mark.Estimate) >= 5 &&
            checking.Actions.All(a => a.Command?.Function != FunctionKind.Payload),
            "Investigation leaves arrival room and cannot turn a forwarded estimate into firing authority.");
        ReferenceProgram.Validate(ProgramSpec.Reference, checking.Memory);
        var arrived = view with { Self = self with { Pose = new(target, 0) } };
        var continued = Decide(arrived, checking.Memory!);
        var repeated = Decide(arrived, continued.Memory!);
        Check.That(continued.Actions.Single().Command?.Target == new Point(400, 600) &&
            repeated.Reason.Contains("продолжаю заданный маршрут") &&
            repeated.Actions.All(a => a.Command?.Target == new Point(400, 600)),
            "Reaching the investigation resumes the saved route; the same report cannot restart it.");
        var expired = view with { NowUs = now + view.Assignment!.MaxAgeUs,
            Self = self with { SampleUs = now + view.Assignment.MaxAgeUs }, SelfReceivedUs = now + view.Assignment.MaxAgeUs };
        Check.That(Decide(expired, checking.Memory!).Actions.Single().Command?.Target == new Point(400, 600) &&
            Decide(view with { Inbox = [] }, checking.Memory!).Actions.Single().Command?.Target == new Point(400, 600),
            "An expired or removed report resumes the route without movement toward hidden state.");
        ActorView Directive(string text) => view with { Brief = view.Brief with
            { Directive = new(text, null, TextAuthor.Player, now), DirectiveRevision = 100 } };
        Check.That(Decide(Directive("Остановись")).Actions.Single().Command?.Ground == GroundOrder.Stop &&
            Decide(Directive("К точке 410 1020")).Actions.Single().Command?.Target == new Point(410, 1020) &&
            Decide(Directive("Жди")).Actions.Length == 0 &&
            Decide(Directive("Без воздействия")).Actions.Single().Command?.Target == new Point(400, 600) &&
            Decide(view with { Controls = [.. view.Controls.Where(c => c.Function != FunctionKind.Payload)] })
                .Actions.Single().Command?.Target == new Point(400, 600) &&
            Decide(view with { Permissions = [] }).Actions.Length == 0 &&
            Decide(view with { NowUs = now + view.Assignment.MaxAgeUs }).Actions.Length == 0,
            "Player stop, point, wait, no-effect, real rights and fresh own state retain priority over opt-in search.");
        var task = view with { Brief = view.Brief with { Tasks =
            [new("one", "Занять точку", new(410, 1020), "lead", "lead", 1, now, TaskState.Active)] } };
        Check.That(Decide(task).Actions.Single().Command?.Target == new Point(410, 1020),
            "An ordinary assigned task overrides the inherited search and its route.");
        var survivor = view with { Brief = view.Brief with { Charter = view.Brief.Charter with
            { Text = "Сохраняй машину; " + ReferenceProgram.WaypointCharter([new(400, 600)], repeat: true) } } };
        Check.That(Decide(survivor).Actions.Single().Command?.Target == new Point(400, 600),
            "A survival duty follows the authored route even when it receives the same tempting report.");
    }
}
