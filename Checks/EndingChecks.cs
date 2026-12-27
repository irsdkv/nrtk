namespace Nrtk;

static class EndingChecks
{
    public static void Run()
    {
        string Read(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Scenario", file));
        var scenario = Scenario.Read<Scenario>(Read("pass.json"));
        var catalog = Read("catalog.json");
        var north = scenario.Vehicles[0];
        foreach (long until in new long[] { 0, 400_001, 1_000_000, 1_200_000 })
        {
            var s = scenario with
            {
                Goals = [scenario.Goals[0] with { Center = north.Start.Position, Function = FunctionKind.Drive },
                    scenario.Goals[1]],
                EndWhen = scenario.Goals[0].Side,
                Vehicles = [north with { Charges = 1, Conditions = [new("drive", OutageUntilUs: until)] },
                    scenario.Vehicles[1]]
            };
            using var battle = Episode.Load(catalog, Scenario.Write(s));
            battle.RunToEnd();
            Check.That(battle.EndedEarly && battle.NowUs == until && battle.CanSave &&
                battle.Results[0].Achieved && battle.Machines[0].Charges == 1 &&
                battle.Events.Count(e => e.Kind == "decision") == (until > s.IntervalUs ? 2 : 0),
                "Restored drive ends at its actual event. Only earlier complete groups may commit.");
            using var restored = Episode.Resume(battle.Snapshot());
            restored.RunToEnd();
            Check.That(restored.Snapshot() == battle.Snapshot(), "A finished checkpoint is read-only.");
        }
    }
}
