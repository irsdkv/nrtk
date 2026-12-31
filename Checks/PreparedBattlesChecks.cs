namespace Nrtk;

static class PreparedBattlesChecks
{
    public static void Run()
    {
        string Read(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Scenario", file));
        var pass = Scenario.Read<Scenario>(Read("pass.json"));
        var catalog = FieldCatalog.Extend(Scenario.Read<Catalog>(Read("catalog.json")));
        var plan = PreparedBattles.Grove(pass, catalog, null);
        string builds = Scenario.Write(catalog.ForScenario(plan));
        Check.That(pass.Map == "valley-1" && pass.DurationUs == 60_000_000 && pass.Vehicles.Length == 2 &&
            plan.Map == "grove-1" && plan.Actors[0].Actor == "Альфа" && plan.Actors[1].Actor == "Бета" &&
            plan.Goals.All(g => g.Vehicles is { Length: 11 } selected &&
                selected.All(id => id is not ("Зоркий" or "Луч") && plan.SideOf(id) == g.Side)),
            "The full team match preserves the short exercise and declares only its own ground machines for capture.");

        foreach (var (side, lead) in new[] { ("Север", "Альфа"), ("Юг", "Бета") })
        {
            using var player = Episode.Load(builds, Scenario.Write(plan with { PlayerSide = side }));
            Check.That(player.Machines.Count(m => m.Side == side) == 10 && player.View(lead).Peers.Length == 0 &&
                player.View(lead).Stock.Balances.Count(b => b.Item.Kind == StockKind.Equipment && b.Free == 1) == 2,
                "Ten deployed machines and two finite stored reserves are distinct from zero-time telemetry.");
            player.Advance(3);
            Check.That(player.View(lead).Peers.Length == 9 &&
                player.View(lead).Peers.All(p => plan.SideOf(p.State.Vehicle) == side) &&
                player.View(lead).Streams.All(s => s.Slice.Source == plan.Actors.Single(a => a.Actor == lead).Vehicle),
                "Both playable leads receive their actual allied team without free scout observation streams.");
        }

        using var game = Episode.Load(builds, Scenario.Write(plan));
        game.Advance(30);
        Check.That(new[] { "Зоркий", "Луч" }.All(id => game.Machines.Single(m => m.Vehicle == id) is
                { Z: > 5, Flight.Mode: AirMode.Hover }) &&
            new[] { "Смена", "Страж", "Запас", "Резерв" }.All(actor =>
                game.View(actor).Self == null && game.Events.All(e => e.Kind != "decision" || e.Source != actor)),
            "Both observers really fly while stored onboard reserve actors make no decisions.");
        game.Advance(213);
        Check.That(game.Machines.Count == 22 && game.View("Альфа").Peers.Any(p => p.State.Vehicle == "Базис") &&
            game.View("Бета").Peers.Any(p => p.State.Vehicle == "Монолит") &&
            !game.Machines.Any(m => m.Vehicle is "Разряд" or "Раскат"),
            "The first real preparation and transit deliver one distinct chassis per side; the second pair remains stored.");
        game.SetDirective("Смена", new("К точке 350 320"));
        game.Advance(3);
        using var copy = Episode.Resume(game.Snapshot());
        game.Advance(2);
        copy.Advance(2);
        Check.That(game.Snapshot() == copy.Snapshot() &&
            game.Events.Any(e => e.Source == "Смена" && e.Request?.Target == new Point(350, 320)),
            "A player retasks the admitted reserve through its normal operator, and the match continues across save/load.");
    }
}
