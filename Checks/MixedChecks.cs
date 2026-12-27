namespace Nrtk;

static class MixedChecks
{
    public static void Run()
    {
        string Read(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Scenario", file));
        string catalog = Read("catalog.json"), scenario = Read("mixed.json");
        var battle = Episode.Load(catalog, scenario);
        battle.Advance(4);
        Check.That(battle.Machines.Any(m => m.Wing && m.Flight?.Progress is > 0 and < 1) &&
            battle.Machines.Any(m => !m.Wing && m.Flight?.Mode == AirMode.Hover) &&
            battle.Fields.Zones.Count == 1, "Checkpoint during a mode change, another flight and finite illumination.");
        var resumed = Episode.Resume(battle.Snapshot());
        battle.RunToEnd();
        resumed.RunToEnd();
        Check.That(battle.Machines.Count(m => m.Flight?.Landed == true) == 2 &&
            battle.Events.Count(e => e.Kind == "zone.end") == 2 && battle.Fields.Zones.Count == 0 &&
            battle.Snapshot() == resumed.Snapshot(),
            "Resume both aircraft through landing and light expiry with identical observations, equipment and outcomes.");
    }
}
