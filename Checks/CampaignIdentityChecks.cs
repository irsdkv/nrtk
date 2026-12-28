namespace Nrtk;

static class CampaignIdentityChecks
{
    public static void Run()
    {
        string Read(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Scenario", file));
        var supplied = Scenario.Read<Catalog>(Read("catalog.json"));
        var original = supplied.Get("Гранит Смена", 1);
        var campaign = Scenario.Read<Scenario>(Read("campaign.json"));
        var pass = Scenario.Read<Scenario>(Read("pass.json"));
        var old = supplied.Get("Гранит", 1);
        var personal = old with { Id = original.Id, Drive = old.Drive with { SpeedMps = 3.14 } };
        var taken = personal with { Id = $"{personal.Id} (образец 2)" };
        var versions = new Catalog(2, [personal, taken]);
        var (examples, rename) = FieldCatalog.ProjectCampaign(supplied, versions);
        var moved = rename!.Replacement;
        var available = FieldCatalog.Extend(examples, versions);
        var ready = new Catalog(2, [.. available.Builds, .. versions.Builds]);
        Check.That(ready.Get(personal.Id, 1).Drive == personal.Drive && ready.Get(taken.Id, 1).Drive == taken.Drive &&
            ready.Get(moved.Id, 1).Assembly == original.Assembly &&
            FieldCatalog.ProjectCampaign(supplied, versions.Publish(moved with { Version = 2 })).Rename?.Replacement.Id == moved.Id &&
            FieldCatalog.ProjectCampaign(supplied, new(2, [personal with { Version = 2 }])) == (supplied, null),
            "Only a collision on the exact published key moves the newly shipped campaign build.");

        var plan = pass with { Vehicles = [pass.Vehicles[0] with { BuildId = personal.Id }, pass.Vehicles[1]] };
        using var player = Episode.Load(Scenario.Write(ready.ForScenario(plan)), Scenario.Write(plan));
        using var restored = Episode.Resume(player.Snapshot());
        using var restart = restored.Restart();
        Check.That(restart.MatchesBuilds(ready) && !restart.MatchesBuilds(supplied) &&
            Scenario.Write(restart.Scenario.Vehicles[0]) == Scenario.Write(plan.Vehicles[0]), "A pinned player scenario and save keep the player build.");

        var projected = rename.Apply(campaign);
        string oldBattery = WorkOrder.Model(original, "battery"), newBattery = WorkOrder.Model(moved, "battery");
        Check.That(projected.Vehicles.Count(v => v.BuildId == moved.Id) == 4 &&
            projected.Stock.Count(i => i.Spare?.Model == newBattery) == 6 &&
            campaign.Stock.Count(i => i.Spare?.Model == oldBattery) == 6 &&
            Scenario.Write(new ExampleRename(moved, original).Apply(projected)) == Scenario.Write(campaign),
            "Only built-in placements and spare model references change. The original template stays reusable.");
        using var shifted = Episode.Load(Scenario.Write(ready.ForScenario(projected)), Scenario.Write(projected));
        using var standard = Episode.Load(Scenario.Write(supplied.ForScenario(campaign)), Scenario.Write(campaign));
        Check.That(shifted.MatchesBuilds(ready) && standard.MatchesBuilds(supplied) && !standard.MatchesBuilds(ready),
            "The editor and the standalone campaign must each load their own coherent catalog.");
    }
}
