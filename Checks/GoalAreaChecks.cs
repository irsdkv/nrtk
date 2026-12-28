namespace Nrtk;

static class GoalAreaChecks
{
    public static void Run()
    {
        string Read(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Scenario", file));
        string catalog = Read("catalog.json");
        var pass = Scenario.Read<Scenario>(Read("pass.json"));
        var north = pass.Goals[0] with { Center = new(300, 300) };
        var south = pass.Goals[1];
        var large = pass with { Map = "grove-1", Goals = [north, south], EndWhen = north.Side };
        var small = large with { Map = Terrain.Id };
        Episode Open(Scenario scenario) => Episode.Load(catalog, Scenario.Write(scenario));
        using var original = Open(large);
        using var flags = Open(large with { Contest = new(BattleKind.Flag) });
        Check.That(large.Goals.All(large.UsesGoalArea) && flags.Scenario.Goals.All(flags.Scenario.UsesGoalArea),
            "Both classic and flag plans use two independent circles.");

        var capture = small with { Contest = new(BattleKind.Position, 2) };
        var endurance = small with { Contest = new(BattleKind.Endurance, 2), Budget = new(south.Side, 1_000_000) };
        foreach (var plan in new[] { capture, endurance })
        {
            using var battle = Open(plan);
            using var resumed = Episode.Resume(battle.Snapshot());
            Check.That(plan.Goals.Where(plan.UsesGoalArea).SequenceEqual([south]) &&
                resumed.Scenario.Goals[0].Center == north.Center &&
                plan.Actors.All(a => resumed.View(a.Actor).Objective?.Center == south.Center),
                "Switching to a smaller map retains the inactive circle while both sides see the defended area.");
        }

        var survival = small with { Contest = new(BattleKind.Elimination),
            Goals = [north, south with { RadiusM = -1 }], DurationUs = 500_000 };
        using var run = Open(survival);
        run.RunToEnd();
        Check.That(!survival.Goals.Any(survival.UsesGoalArea) &&
            survival.Actors.All(a => run.ActorResult(a.Actor).Objective is
                { Contest.Kind: BattleKind.Elimination, Center: { X: 0, Y: 0 }, RadiusM: 0 }) &&
            run.ResearchSide(south.Side).Objective.RadiusM == 0 && run.ResearchResults().Candidates.Length == 0,
            "No inactive geometry may reach an elimination briefing, map or goal evidence.");
        var ready = Scenario.Read<Catalog>(catalog).Builds;
        var device = ready.Single(b => b.Id == "Детектор шума");
        var preview = PlacementAssessment.Inspect(survival, survival.Vehicles[0], device, ready);
        Check.That(preview.Result != null && !preview.Warnings.Any(w => w.Contains("целевой зоны") || w.Contains("Цель стороны")),
            "Elimination does not ask an immobile machine to enter a zone or satisfy a function.");

        // A JSON number outside the range of double is read as infinity and cannot be saved again.
        string overflow = Scenario.Write(survival).Replace("\"X\":300", "\"X\":1e500");
        try
        {
            using var broken = Episode.Load(catalog, overflow);
            throw new Exception("The archived plan must retain serializable numbers, including dormant fields.");
        }
        catch (InvalidDataException) { }

        foreach (var invalid in new[] { small, small with { Contest = new(BattleKind.Flag) },
                     capture with { EndWhen = south.Side }, capture with { Goals = survival.Goals },
                     survival with { Goals = [north with { Vehicles = [] }, south] },
                     survival with { Goals = [north with { Vehicles = [pass.Vehicles[1].Vehicle] }, south] },
                     survival with { Goals = [north with { Function = FunctionKind.Mechanics }, south] } })
        {
            try { using var bad = Open(invalid); }
            catch (InvalidDataException) { continue; }
            throw new Exception("Switching back revalidates active areas. Vehicle and function declarations stay mandatory.");
        }
    }
}
