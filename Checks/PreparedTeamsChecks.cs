namespace Nrtk;

static class PreparedTeamsChecks
{
    public static void Run()
    {
        string Read(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Scenario", file));
        var basis = Scenario.Read<Scenario>(Read("pass.json"));
        var catalog = FieldCatalog.Extend(Scenario.Read<Catalog>(Read("catalog.json")));
        Build Pick(string name) => catalog.Builds.Single(b => b.Origin?.Name == name);
        var air = catalog.Builds.First(b => b.Appearance is { Frame: FrameKind.Copter, Kit: KitKind.Scout });
        const string red = "Начальник красных", blue = "Начальник синих", relief = "Сменный красных";
        List<PreparedMachine> roster = [];
        for (int i = 0; i < 10; i++)
        foreach (string side in new[] { "Юг", "Север" })
        {
            bool north = side == "Север";
            string actor = i == 0 ? north ? red : blue : i == 2 && north ? relief : $"{side} · оператор {i}";
            string vehicle = $"{side} · машина {i}";
            var start = new Point(north ? 30 : 600, 40 + i * 18);
            if (i == 1 && north) start = new(300, 320);
            if (i == 1 && !north) start = new(340, 320);
            var build = i == 9 ? air : Pick(i == 1 ? "Пирит" : "Самородок Глаз");
            var profile = new ActorProfile(side, actor, vehicle, start, true, false, 15_000_000, false)
                { Charter = "Без воздействия", Division = i == 1 ? "Разведка" : "Группа позиции" };
            roster.Add(new(profile, build, new(start, north ? 0 : Math.PI),
                ScoresObjective: i != 8, ReliefActor: i == 0 && north ? relief : null));
        }

        var plan = PreparedTeams.Compose(basis with { Map = "grove-1", DurationUs = 50_000_000 },
            [.. roster], blue, red);
        Check.That(basis.Vehicles.Length == 2 && basis.Actors[0].Feeds.Length == 1 &&
            plan.Vehicles.Length == 20 && plan.Actors.Count(a => a.Side == "Север") == 10 &&
            plan.Actors[0].Actor == blue && plan.Actors.Single(a => a.Actor == red).Division == "Группа позиции" &&
            plan.Goals.All(g => g.Vehicles is { Length: 8 } selected && selected.All(id => plan.SideOf(id) == g.Side)),
            "Compose named teams without mutating the seed, inferring sides from order, or scoring aircraft and excluded support.");

        using var game = Episode.Load(Scenario.Write(catalog.ForScenario(plan)), Scenario.Write(plan));
        Check.That(game.View(red).Self == null && game.View(red).Peers.Length == 0,
            "A deployment roster is not fabricated telemetry at model time zero.");
        game.Advance(3);
        var lead = game.View(red);
        string scout = roster.Single(m => m.Operator.Side == "Север" && m.Operator.Division == "Разведка").Operator.Actor;
        string own = plan.Actors.Single(a => a.Actor == red).Vehicle;
        Check.That(lead.Self?.Vehicle == own && lead.Peers.Length == 9 &&
            lead.Peers.All(p => plan.SideOf(p.State.Vehicle) == "Север") &&
            lead.Streams.All(s => s.Slice.Source == own) && lead.Contact == null &&
            game.View(scout).Contact != null && lead.Inbox.All(m => m.Forwarded == null),
            "Ordinary deliveries show the whole allied team while scout contacts still require a real report.");

        var ordinary = game.View(roster.Single(m => m.Operator.Actor == relief).Operator.Actor);
        Check.That(ordinary.Peers.Select(p => p.State.Vehicle).SequenceEqual([own]) &&
            !plan.Permissions.Any(p => p.Key.Actor == relief && p.Key.Endpoint.StartsWith("Юг")),
            "Only the declared relief partner receives another machine's status and candidate rights.");

        game.SetDirective(scout, new($"Доложи {red}"));
        game.SetDirective(red, new("К отметке"));
        game.Advance(7);
        var report = game.View(red).Inbox.FirstOrDefault(m => m.Forwarded != null)?.Forwarded;
        Check.That(report?.Source == "Север · машина 1" && game.EventsFor(red).Any(e =>
            e.Request?.Function == FunctionKind.Drive && e.Request.Target == report.Estimate),
            "A scout report crosses ordinary links and gives the lead a practical movement response to the original estimate.");

        game.SetDirective(red, new($"Передай движение {own} / {relief}"));
        var target = new Point(40, 40);
        game.SetDirective(relief, new($"Машина {own}; К точке 40 40"));
        game.Advance(12);
        Check.That(game.AssignmentsFor(own).Drive.Actor == relief &&
            game.Machines.Single(m => m.Vehicle == own).Pose.Position.X > 30 &&
            game.EventsFor(relief).Any(e => e.Request?.Vehicle == own && e.Request.Target == target),
            "A named lead can transfer a function; the relief operator then acts through its delivered peer state.");

        const string source = "Север · машина 1";
        long receivedSample = game.View(red).Peers.Single(p => p.State.Vehicle == source).State.SampleUs;
        game.SetFeed(red, new(source, false, false));
        game.Advance(16);
        var stale = game.View(red).Peers.Single(p => p.State.Vehicle == source);
        Check.That(game.NowUs - stale.State.SampleUs >= 15_000_000 && stale.State.SampleUs == receivedSample,
            "Revoking an allied feed preserves an old status sample rather than silently refreshing it.");

        using var resumed = Episode.Resume(game.Snapshot());
        game.Advance(2);
        resumed.Advance(2);
        Check.That(game.Snapshot() == resumed.Snapshot(), "Composed teams and their ordinary assignments survive continuation.");
    }
}
