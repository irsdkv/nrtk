namespace Nrtk;

static class InstallationChecks
{
    public static void Run()
    {
        string Read(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Scenario", file));
        var scenario = Scenario.Read<Scenario>(Read("pass.json"));
        scenario = scenario with { Vehicles = scenario.Vehicles.Select(v => v with { Version = 2 }).ToArray() };
        var battle = Episode.Load(Read("catalog.json"), Scenario.Write(scenario));
        var first = scenario.Actors[0];
        string a = first.Vehicle, b = scenario.Actors[1].Vehicle;
        var initial = battle.Inspect(a);
        battle.SetExternalPower(a, false);
        Check.That(!battle.Machines[0].Camera && battle.Machines[1].Camera &&
            battle.RequestMechanical(a, new("box", MechanicalAction.Place)) == null &&
            battle.RequestMechanical(b, new("joint", MechanicalAction.Move, 2)) == null,
            "Identical versions have independent supplies and moving parts.");
        battle.Advance(1);
        Check.That(battle.Inspect(a).Mechanics.Active?.PartId == "box" && battle.Inspect(b).Design.Get("joint").Offset > 0 &&
            battle.View(first.Actor).Self is { Camera: true } &&
            battle.EventsFor(first.Actor).All(e => e.Kind != "intervention"),
            "The first received reading predates the switch. The operator cannot see current research interventions.");
        var resumed = Episode.Resume(battle.Snapshot());
        Check.That(resumed.Snapshot() == battle.Snapshot(), "Loading must restore a moving winch without re-sampling.");
        battle.Advance(1);
        Check.That(battle.View(first.Actor).Self is { Camera: false } && battle.Machines[0].Drive,
            "Only the next delivered reading reflects the camera outage; movement still has power.");
        battle.RunToEnd();
        resumed.RunToEnd();
        Check.That(resumed.Snapshot() == battle.Snapshot(),
            "The continued run preserves part poses, detached cargo, fuel, journal and all decisions.");
        var left = battle.Inspect(a);
        var right = battle.Inspect(b);
        Check.That(left.Design.Get("box").Parent == null && right.Design.Get("box").Parent == "winch" &&
            left.Sources.Single(s => s.Id == "generator") == initial.Sources.Single(s => s.Id == "generator") with { Running = false } &&
            right.Sources.Single(s => s.Id == "generator") is { FuelMl: 0, Running: false } &&
            battle.Machines[0].Pose.Position == first.Destination,
            "One carrier releases its load and drives on battery; only the connected twin consumes its fuel.");
    }
}
