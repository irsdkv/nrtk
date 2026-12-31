namespace Nrtk;

static class PreparedEnduranceLayoutChecks
{
    public static void Run()
    {
        const long second = 1_000_000;
        string Read(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Scenario", file));
        var pass = Scenario.Read<Scenario>(Read("pass.json"));
        var catalog = FieldCatalog.Extend(Scenario.Read<Catalog>(Read("catalog.json")));
        var plan = PreparedEndurance.Create(pass, catalog, null);
        var map = new Terrain(plan.Map);
        Check.That(map.MapId == "district-ruins-1" && map.Width == 2000 &&
            plan.Goals.All(g => g.Center == new Point(1600, 1000) && g.RadiusM == 120) &&
            plan.Actors.Where(a => a.Side == "Юг").All(a =>
                a.InitialInfo.Contains("Без воздействия") && a.InitialInfo.Contains("Воздействуй") &&
                a.InitialInfo.Contains("Резерв поддержки её не заменяет")),
            "The long battle has its own real ruin landscape, public circle and delivered survival/fire/material choices.");

        // Test real geography, including the receiving gates; no map or vehicle
        // speed is stretched to make a longer episode.
        foreach (var actor in plan.Actors.Where(a => a.Side == "Юг" || a.Vehicle.StartsWith("Атака ")))
        {
            var placement = plan.Vehicles.Single(v => v.Vehicle == actor.Vehicle);
            var build = catalog.Builds.Single(b => b.Id == placement.BuildId && b.Version == placement.Version);
            if (build.Flight != null) continue;
            Point at = placement.Start.Position;
            foreach (var waypoint in actor.Charter.Split(';', StringSplitOptions.TrimEntries)
                .Where(p => p.StartsWith("Через точку ", StringComparison.Ordinal))
                .Select(p => p[12..].Split(' ')).Select(p => new Point(
                    double.Parse(p[0], System.Globalization.CultureInfo.InvariantCulture),
                    double.Parse(p[1], System.Globalization.CultureInfo.InvariantCulture)))
                .Append(actor.Destination))
            {
                Check.That(Reaches(map, at, waypoint, build.Drive),
                    $"The actual paid ground machine has a clear authored approach: {actor.Vehicle}.");
                at = waypoint;
            }
        }
        var west = plan.Actors.Single(a => a.Vehicle == "Атака 011");
        var east = plan.Actors.Single(a => a.Vehicle == "Атака 021");
        Check.That(west.Destination.X < plan.Goals[0].Center.X && east.Destination.X > plan.Goals[0].Center.X &&
            plan.Actors.Where(a => a.Side == "Север").Take(10).All(a => !a.Charter.Contains("Через точку")) &&
            west.Charter.Contains("Поддерживай позицию") && east.Charter.Contains("Поддерживай позицию") &&
            plan.Vehicles.Length == 88 && Prices.Quote(plan, catalog, "Юг").Total == 4316,
            "Later finite groups receive real west/east sectors while the initial force, roles and full paid quote stay intact.");
        var widest = PreparedEndurance.DefenseOptions(catalog)
            .OrderByDescending(b => b.Drive.RadiusM).ThenByDescending(b => b.Design.Root.Profile.LengthM).First();
        var full = PreparedEndurance.Create(pass, catalog, null,
            Enumerable.Repeat(widest, PreparedEndurance.MaxDefenders).ToArray());
        // Only the geometry fixture covers its full quote; the real cap rejects
        // expensive rosters and the product budget is untouched.
        full = full with { Budget = new("Юг", Prices.Quote(full, catalog, "Юг").Total) };
        using var wide = Episode.Load(Scenario.Write(catalog.ForScenario(full)), Scenario.Write(full));
        foreach (var actor in full.Actors.Take(PreparedEndurance.MaxDefenders))
            Check.That(Reaches(map, full.Vehicles.Single(v => v.Vehicle == actor.Vehicle).Start.Position,
                actor.Destination, widest.Drive), "Sixteen supported machines have separate clear rear approaches.");

        // A short ordinary-clock fixture begins just before the public northern
        // waypoint. The existing onboard policy must actually turn into the circle.
        var scout = plan.Actors.Single(a => a.Vehicle == "Атака 001");
        var start = new Point(scout.Destination.X - 10, scout.Destination.Y);
        var reserve = plan.Deliveries.First(d => d.Author == "Оборона · старший");
        string reserveActor = plan.Actors.Single(a => a.Vehicle == reserve.Order.Recipient).Actor;
        var fixture = plan with
        {
            Actors = [.. plan.Actors.Select(a => a.Actor == scout.Actor || a.Actor == reserveActor
                ? a : a with { Charter = "Жди" })],
            Vehicles = [.. plan.Vehicles.Select(v => v.Vehicle == scout.Vehicle
                ? v with { Start = new(start, 0) } : v)],
            Deliveries = [reserve with { AtUs = second }],
            SupplyRoutes = [.. plan.SupplyRoutes.Select(r => r.Recipient == reserve.Order.Recipient
                ? r with { PreparationUs = second, TransportUs = 2 * second } : r)]
        };
        using var run = Episode.Load(Scenario.Write(catalog.ForScenario(fixture)), Scenario.Write(fixture));
        for (int i = 0; i < 40; i++) run.Advance(1);
        var moved = run.Machines.Single(m => m.Vehicle == scout.Vehicle);
        var admitted = run.Machines.Single(m => m.Vehicle == reserve.Order.Recipient);
        var receiving = fixture.Vehicles.Single(v => v.Vehicle == admitted.Vehicle).Start.Position;
        Check.That(moved.Pose.Position.DistanceTo(start) > 15 && moved.Guidance is { } target &&
            target.DistanceTo(scout.Destination) > 100 && target.DistanceTo(plan.Goals[0].Center) < 150 &&
            run.EventsFor(scout.Actor).Any(e => e.Input?.Self is { SampleUs: >= 20 * second }),
            "A real scout uses its fresh samples to turn from the road waypoint towards the public circle.");
        Check.That(admitted.Pose.Position.DistanceTo(receiving) > 25 &&
            run.EventsFor(reserveActor).Any(e => e.Input?.Self is { SampleUs: >= 4 * second }),
            "An ordinary finite reserve arrival leaves the clear rear receiving gate under its own program.");

        // Start one ordinary later arrival just before its first street turn.
        // The short fixture changes only placement and dispatch logistics.
        var later = plan.Deliveries.Single(d => d.Order.Recipient == west.Vehicle);
        var turning = fixture with
        {
            Actors = [.. plan.Actors.Select(a => a.Actor == west.Actor ? a : a with { Charter = "Жди" })],
            Vehicles = [.. plan.Vehicles.Select(v => v.Vehicle == west.Vehicle
                ? v with { Start = new(new(1190, 600), 0) } : v)],
            Deliveries = [later with { AtUs = second }],
            SupplyRoutes = [.. plan.SupplyRoutes.Select(r => r.Recipient == west.Vehicle
                ? r with { PreparationUs = second, TransportUs = 2 * second } : r)]
        };
        using var turn = Episode.Load(Scenario.Write(catalog.ForScenario(turning)), Scenario.Write(turning));
        turn.Advance(20);
        Check.That(turn.Machines.Single(m => m.Vehicle == west.Vehicle) is
            { Guidance: { X: 1200, Y: 1000 }, Pose.Position.Y: > 610 } &&
            turn.EventsFor(west.Actor).Any(e => e.Input?.Self is { SampleUs: >= 4 * second }),
            "An admitted later group turns down the actual cross street using fresh delivered samples.");
        using var continued = Episode.Resume(turn.Snapshot());
        turn.SetDirective(west.Actor, new("Жди"));
        continued.SetDirective(west.Actor, new("Жди"));
        turn.Advance(2);
        continued.Advance(2);
        Check.That(turn.Snapshot() == continued.Snapshot() &&
            turn.EventsFor(west.Actor).Last(e => e.Input != null).Decision!.Reply!.Actions.Length == 0,
            "The authored approach resumes identically and still obeys an ordinary player hold.");
    }

    private static bool Reaches(Terrain map, Point start, Point target, DriveProfile drive)
    {
        var pose = new Pose(start, Math.Atan2(target.Y - start.Y, target.X - start.X));
        for (int i = 0; i < 1000; i++)
        {
            var step = GroundMotion.Propose(pose, target, map, drive, 500, 30_000_000);
            if (step.Blocked) return false;
            if (step.Reached) return true;
            pose = step.Pose;
        }
        throw new InvalidOperationException("The prepared approach did not settle.");
    }
}
