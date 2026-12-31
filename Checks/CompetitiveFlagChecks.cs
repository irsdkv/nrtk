namespace Nrtk;

static class CompetitiveFlagChecks
{
    public static void Run()
    {
        string Read(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Scenario", file));
        var pass = Scenario.Read<Scenario>(Read("pass.json"));
        var catalog = FieldCatalog.Extend(Scenario.Read<Catalog>(Read("catalog.json")));
        var plan = CompetitiveMatches.Flag(pass, catalog, "Север");
        var restored = Scenario.Read<Scenario>(Scenario.Write(plan));
        Check.That(pass.DurationUs == 60_000_000 && pass.Vehicles.Length == 2 &&
            restored.Map == "basin-1" && restored.Contest?.Kind == BattleKind.Flag &&
            restored.Goals.Single(g => g.Side == "Север").Vehicles!.SequenceEqual(new[] { "Лоток", "Борт" }) &&
            restored.Goals.Single(g => g.Side == "Юг").Vehicles!.SequenceEqual(new[] { "Застава", "Заслон" }) &&
            restored.Actors.GroupBy(a => a.Side).All(g => g.Count() == 13),
            "The editable river match preserves the short exercise and names two couriers and two guards among real support teams and one finite reserve per side.");
        string builds = Scenario.Write(catalog.ForScenario(plan));
        var editedPlan = plan with { Goals = [.. plan.Goals.Select(g => g.Side == "Север"
            ? g with { Vehicles = ["Атлас"] } : g)] };
        using (var edited = Episode.Load(builds, Scenario.Write(editedPlan)))
            Check.That(edited.View("Курьер").Objective is { Vehicles.IsEmpty: true, Contest.Kind: BattleKind.Flag } &&
                edited.View("Альфа").Objective is { Vehicles: ["Атлас"] } &&
                edited.View("Курьер").Brief.Charter.Text == plan.Actors.Single(a => a.Actor == "Курьер").Charter,
                "Changing the prepared eligible set retains only the authorized public mission and preserves authored instructions.");
        foreach (string side in new[] { "Север", "Юг" })
        {
            using var game = Episode.Load(builds, Scenario.Write(plan with { PlayerSide = side }));
            string lead = side == "Север" ? "Альфа" : "Бета";
            Check.That(game.Machines.Count(m => m.Side == side) == 12 &&
                game.View(lead).Stock.Balances.Count(b => b.Item.Kind == StockKind.Equipment && b.Free == 1) == 1 &&
                game.View(lead).Peers.IsEmpty && game.View(lead).Objective is { Vehicles.IsEmpty: true },
                "Deployment planning is distinct from delivered telemetry; the support lead is not eligible to carry or return the token.");
            game.Advance(6);
            var view = game.View(lead);
            Check.That(view.Peers.Length == 11 && view.Peers.All(p => plan.SideOf(p.State.Vehicle) == side) &&
                view.Streams.All(s => s.Slice.Source == view.Assignment!.Vehicle),
                "Both leads receive actual own-team telemetry through the authored network, without free teammate observation streams.");
        }
        using var run = Episode.Load(builds, Scenario.Write(plan with { PlayerSide = null }));
        run.Advance(30);
        Check.That(new[] { "Зоркий", "Луч" }.All(id => run.Machines.Single(m => m.Vehicle == id).Z > 5) &&
            run.View("Курьер").Objective is { Vehicles.Length: 1 } &&
            run.View("Вектор").Objective is { Vehicles.IsEmpty: true } &&
            run.Machines.Single(m => m.Vehicle == "Лоток").Pose.Position.DistanceTo(new(200, 1180)) > 20,
            "The air observers really fly, the courier travels, and non-scoring escorts retain only the public mission.");
        run.SetDirective("Линия", new("К точке 1080 816"));
        run.Advance(2);
        Check.That(run.Events.Any(e => e.Source == "Линия" && e.Request?.Target == new Point(1080, 816)),
            "A normal player instruction can reallocate bridge cover without replacing the authored mission.");
    }
}
