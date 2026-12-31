namespace Nrtk;

static class CompetitivePositionChecks
{
    public static void Run()
    {
        string Read(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Scenario", file));
        var pass = Scenario.Read<Scenario>(Read("pass.json"));
        var catalog = FieldCatalog.Extend(Scenario.Read<Catalog>(Read("catalog.json")));
        var plan = CompetitiveMatches.Position(pass, catalog, null);
        var restored = Scenario.Read<Scenario>(Scenario.Write(plan));
        Check.That(restored.Map == "basin-1" && restored.DurationUs == 1_500_000_000 &&
            restored.Contest is { Kind: BattleKind.Position, CaptureSeconds: 120 } &&
            restored.Goals.Single(g => g.Side == "Север").Vehicles!.Length == 5 &&
            restored.Goals.Single(g => g.Side == "Юг").Vehicles!.SequenceEqual(new[] { "Вега" }) &&
            pass.DurationUs == 60_000_000 && pass.Vehicles.Length == 2,
            "The larger bridge position is an ordinary editable match with explicit assault/guard groups, preserving the short exercise.");
        string builds = Scenario.Write(catalog.ForScenario(plan));
        foreach (var (side, lead) in new[] { ("Север", "Альфа"), ("Юг", "Бета") })
        {
            using var game = Episode.Load(builds, Scenario.Write(plan with { PlayerSide = side }));
            Check.That(game.Machines.Count(m => m.Side == side) == 12 && game.View(lead).Peers.IsEmpty &&
                game.View(lead).Stock.Balances.Count(b => b.Item.Kind == StockKind.Equipment && b.Free == 1) == 1,
                "Twelve deployed machines, a finite stored reserve and zero-time planned telemetry remain distinct.");
            game.Advance(6);
            Check.That(game.View(lead).Peers.Length == 11 &&
                game.View(lead).Peers.All(p => plan.SideOf(p.State.Vehicle) == side) &&
                game.View(lead).Streams.All(s => s.Slice.Source == game.View(lead).Assignment!.Vehicle),
                "Both leads receive their real linked teammates without receiving private observation feeds.");
        }
        using var run = Episode.Load(builds, Scenario.Write(plan));
        run.Advance(30);
        Check.That(new[] { "Зоркий", "Луч" }.All(id => run.Machines.Single(m => m.Vehicle == id).Z > 5) &&
            run.View("Гроза").Objective is { Vehicles.IsEmpty: true } &&
            run.View("Контур").Objective is { Vehicles.IsEmpty: true } &&
            run.View("Линия").Objective is { Vehicles: ["Липа"] } && !run.View("Линия").Self!.HasPayload,
            "Actual airborne observation and non-scoring support accompany a genuinely unarmed capture platform.");
        run.SetDirective("Вектор", new("К точке 1460 780"));
        run.Advance(2);
        Check.That(run.Events.Any(e => e.Source == "Вектор" && e.Request?.Target == new Point(1460, 780)),
            "A player can exchange entry into the circle for a normal covering point without changing eligibility.");
    }
}
