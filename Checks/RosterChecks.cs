namespace Nrtk;

static class RosterChecks
{
    public static void Run()
    {
        string Read(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Scenario", file));
        var setup = Scenario.Read<Scenario>(Read("pass.json"));
        var driver = setup.Actors[0] with { CanUsePayload = false, Local = true };
        var other = driver with { Actor = "Наблюдатель", CanDrive = false };
        var worker = other with { Actor = "Диспетчер", Vehicle = "", Local = false, Feeds = [] };
        var parked = setup.Vehicles[1] with { Side = setup.Actors[1].Side };
        var scenario = setup with
        {
            Vehicles = [setup.Vehicles[0], parked], Actors = [other, worker, driver], DurationUs = 4_000_000
        };
        var episode = Episode.Load(Read("catalog.json"), Scenario.Write(scenario));
        episode.Advance(2);
        Check.That(episode.View(driver.Actor).Self?.LastResult is { Accepted: true } &&
            episode.View(other.Actor).Self is { LastResult: null } &&
            episode.View(worker.Actor) is { Self: null, Feeds.Length: 0 },
            "One device serves two people without exposing private receipts or inventing a dispatcher device.");
        var resumed = Episode.Resume(episode.Snapshot());
        episode.RunToEnd();
        resumed.RunToEnd();
        Check.That(episode.Machines.Single(m => m.Vehicle == parked.Vehicle).Pose == parked.Start &&
            episode.Machines.First().Pose != scenario.Vehicles[0].Start && episode.Snapshot() == resumed.Snapshot(),
            "A device without an actor persists independently of the actor roster.");
    }
}
