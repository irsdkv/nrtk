namespace Nrtk;

static class CompetitiveEliminationChecks
{
    public static void Run()
    {
        string Read(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Scenario", file));
        var pass = Scenario.Read<Scenario>(Read("pass.json"));
        var catalog = FieldCatalog.Extend(Scenario.Read<Catalog>(Read("catalog.json")));
        var plan = CompetitiveMatches.Elimination(pass, catalog, null);
        var restored = Scenario.Read<Scenario>(Scenario.Write(plan));
        Check.That(restored.Map == "district-1" && restored.DurationUs == 2_700_000_000 &&
            restored.Contest is { Kind: BattleKind.Elimination, CaptureSeconds: 0 } &&
            restored.Goals.Single(g => g.Side == "Юг").Vehicles!.SequenceEqual(new[] { "Парус", "Караван" }) &&
            pass.DurationUs == 60_000_000 && pass.Vehicles.Length == 2,
            "The city match protects two declared ground hulls under ordinary elimination rules and preserves the short exercise.");
        string builds = Scenario.Write(catalog.ForScenario(plan));
        foreach (var (side, lead, reserveCount) in new[] { ("Север", "Альфа", 4), ("Юг", "Бета", 2) })
        {
            using var game = Episode.Load(builds, Scenario.Write(plan with { PlayerSide = side }));
            Check.That(game.Machines.Count(m => m.Side == side) == 15 && game.View(lead).Peers.IsEmpty &&
                game.View(lead).Stock.Balances.Count(b => b.Item.Kind == StockKind.Equipment && b.Free == 1) == reserveCount,
                "Fifteen deployed participants and finite future equipment are distinct from initial planning knowledge.");
            game.Advance(6);
            Check.That(game.View(lead).Peers.Length >= 10 &&
                game.View(lead).Peers.All(p => plan.SideOf(p.State.Vehicle) == side) &&
                game.View(lead).Streams.All(s => s.Slice.Source == game.View(lead).Assignment!.Vehicle),
                "Both sides receive a living own team through ordinary links without free observation feeds.");
        }
        using var run = Episode.Load(builds, Scenario.Write(plan));
        run.Advance(6);
        var leadDecisions = run.EventsFor("Альфа").Where(e => e.Kind == "decision").ToArray();
        Check.That(leadDecisions.Any(e => e.Request?.Function == FunctionKind.Drive) &&
            leadDecisions.All(e => e.Decision?.Reply is { } reply && !reply.Reason.Contains("Недоступен адрес доклада")),
            "The prepared lead follows its search route without repeatedly reporting an unavailable self-address.");
        var wing = run.View("Вектор");
        var contact = new Contact(wing.Assignment!.Vehicle, run.NowUs, new(900, 600), 2);
        var report = new ReferenceProgram().DecideAsync(new(default,
            wing with { Contact = contact, ContactReceivedUs = run.NowUs }, "{}"), default).Result;
        Check.That(report.Actions.Any(a => a.Send is { Address: "Альфа" } mail && mail.Forwarded == contact),
            "Another prepared hunter still sends its fresh personal observation to the lead through its ordinary address.");
        run.Advance(24);
        Check.That(new[] { "Зоркий", "Луч" }.All(id => run.Machines.Single(m => m.Vehicle == id).Z > 5) &&
            run.View("Бета").Objective is { Vehicles: ["Парус"] } &&
            run.View("Контур").Objective is { Vehicles.IsEmpty: true } &&
            run.Machines.Single(m => m.Vehicle == "Парус").Pose.Position.DistanceTo(new(1612, 1412)) > 20 &&
            run.Events.All(e => e.Request?.Function != FunctionKind.Drive || e.Request.Target != default),
            "Protected movement, real air and support duties follow declared streets, never the elimination brief's zero area center.");
        run.SetDirective("Бета", new("К точке 1612 1212"));
        run.Advance(2);
        Check.That(run.Events.Any(e => e.Source == "Бета" && e.Request?.Target == new Point(1612, 1212)),
            "The protected lead remains under ordinary player route control.");
        using var ruins = Episode.Load(builds, Scenario.Write(plan with { Map = "district-ruins-1" }));
        Check.That(ruins.Machines.Count == 30 && ruins.View("Бета").Objective?.Vehicles.SequenceEqual(new[] { "Парус" }) == true,
            "The same prepared street mission can use the existing ruined district without changing protected stakes.");
    }
}
