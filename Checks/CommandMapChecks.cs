namespace Nrtk;

static class CommandMapChecks
{
    public static void Run()
    {
        Grid();
        KnownMap();
        Routing();
        Cover();
        ProfileProjection();
        ReportKnowledge();
    }

    private static DriveProfile Drive(double speed = 5, double radius = .5) =>
        new(speed, 2, 10, 1000, 5, 2, 20, .8, radius, RoughSpeedFactor: .5, MaxGrade: 2, MaxCrossGrade: 2);

    private static ActorView View(string map = "basin-1", Point? at = null) =>
        new("commander", 0, new("own", 1, 0, new(at ?? new(200, 1200), 0), 1000000, 0, true, true, false, null), 0, null, null)
        {
            Map = new(map, 0, 100000000),
            TravelProfiles = [new("own", Drive(), null, true)]
        };

    private static void Grid()
    {
        var terrain = new Terrain("basin-1");
        var grid = GameGrid.For(terrain);
        Check.That(grid.Origin == new Point(0, terrain.Height) && grid.At(new(0, terrain.Height))?.Address == "A1" &&
            grid.At(new(terrain.Width, 0))?.Address == "O15" && grid.Find("a1") == grid.Cell(0, 0),
            "Grid addresses must start southwest and progress east/north with model Y converted only at the boundary.");
        foreach (var map in Terrain.MapIds.Select(id => new Terrain(id)))
        {
            var fixedGrid = GameGrid.For(map);
            foreach (var p in new[] { new Point(0, 0), new Point(map.Width, map.Height), new Point(map.Width / 3, map.Height / 3) })
            {
                var cell = fixedGrid.At(p)!;
                Check.That(fixedGrid.Find(cell.Address) == cell && cell.Bounds.Contains(p),
                    "A point, its address and the decoded bounds must agree on every prepared map, including edges.");
            }
        }
        var wide = new GameGrid(1200, 300, 20);
        Check.That(wide.Cell(26, 0).Address == "AA1" && wide.Find("AA1") == wide.Cell(26, 0) &&
            wide.Find("AAAAAA1") == null && wide.Find("A0") == null && wide.Find("A1x") == null &&
            grid.At(new(-1, 10)) == null && grid.At(new(double.NaN, 0)) == null,
            "Grid parsing must support column letters without accepting malformed or out-of-map addresses.");
    }

    private static void KnownMap()
    {
        var view = View();
        var before = Scenario.Write(view);
        var known = CommandMap.Map(view, new(0, 1000, 400, 1400), heights: false)!;
        Check.That(known.MapId == view.Map!.MapId && known.Heights.Count == 0 &&
            known.Landmarks.All(l => l.Body.Center.X - l.Body.Radius <= 400 && l.Body.Center.Y + l.Body.Radius >= 1000) &&
            CommandMap.Map(view with { Map = null }) == null && CommandMap.For(view with { Map = new("hidden-map", 0, 1) }) == null &&
            Scenario.Write(view) == before,
            "Map research must use only permitted prepared geography, honour layers/area, and never modify knowledge.");
        Check.That(CommandMap.Map(view)!.Landmarks.SequenceEqual(new Terrain("basin-1").Landmarks),
            "Known map contents cannot include live machines, hidden field objects or a private objective location.");
    }

    private static void Routing()
    {
        var view = View();
        var route = CommandMap.Route(view, "own", new(200, 1200), new(2100, 1200));
        var ground = new Terrain("basin-1");
        Check.That(route.Ok && route.Points.Length > 2 && route.Points[0] == new Point(200, 1200) &&
            route.Points[^1] == new Point(2100, 1200) && route.LengthM > 1900 && route.Seconds > 0 &&
            route.UncertainSegments.Length == route.Points.Length - 1,
            "Routing across the basin must find a known crossing and identify uncertainty instead of sending a direct water route.");
        for (int i = 1; i < route.Points.Length; i++)
            Check.That(ground.PathLength(route.Points[i - 1], route.Points[i], SurfaceKind.Water) == 0,
                "Every returned route segment must respect known water even after path simplification.");
        var repeat = CommandMap.Route(view, "own", new(200, 1200), new(2100, 1200));
        Check.That(Scenario.Write(route) == Scenario.Write(repeat),
            "The same permitted snapshot must give the same result; no hidden-world query or side effect is available to routing.");
        var ford = View("ford-1", new(50, 120));
        var slow = CommandMap.Route(ford, "own", new(50, 120), new(50, 160));
        var fast = CommandMap.Route(ford with { TravelProfiles = [new("own", Drive(10), null, true)] },
            "own", new(50, 120), new(50, 160));
        Check.That(slow.Ok && fast.Ok && Math.Abs(slow.Seconds - 2 * fast.Seconds) < 1e-8,
            "Time estimates must reflect the named assembly's speed and known rough ford.");
        Check.That(!CommandMap.Route(view, "opponent", new(200, 1200), new(300, 1200)).Ok &&
            !CommandMap.Route(view with { Self = view.Self! with { Drive = false } }, "own", new(200, 1200), new(300, 1200)).Ok &&
            !CommandMap.Route(view with { TravelProfiles = [new("own", Drive(), null, false)] }, "own", new(200, 1200), new(300, 1200)).Ok &&
            !CommandMap.Route(view, "own", new(200, 1200), new(double.PositiveInfinity, 20)).Ok &&
            !CommandMap.Route(view with { TravelProfiles = [new("own", Drive(radius: 300), null, true)] },
                "own", new(200, 1200), new(300, 1200)).Ok,
            "Unknown machines, known loss of drive, absent equipment, invalid coordinates and insufficient known clearance must fail without live detail.");
    }

    private static void Cover()
    {
        var view = View(Terrain.City, new(43, 21));
        var cover = CommandMap.Cover(view, "own", new(43, 21), new(135, 21), 20);
        Check.That(cover is { Route.Ok: true } && cover.Route.Seconds <= 20 &&
            !new Terrain(Terrain.City).HasLineOfSight(new(135, 21), cover.Destination) &&
            CommandMap.Cover(view, "own", new(43, 21), new(135, 21), -1) == null,
            "Cover must be reachable within the declared estimate and interrupt the known low line of sight; invalid time has no fallback action.");
    }

    private static void ProfileProjection()
    {
        string Read(string name) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Scenario", name + ".json"));
        using var episode = Episode.Load(Read("catalog"), Read("pass"));
        foreach (var actor in episode.Scenario.Actors)
        {
            var view = episode.View(actor.Actor);
            Check.That(view.TravelProfiles.All(p => episode.Scenario.SideOf(p.Vehicle) == actor.Side) &&
                (actor.Vehicle.Length == 0 || view.TravelProfiles.Any(p => p.Vehicle == actor.Vehicle)),
                "Initial travel profiles must identify permitted own equipment without publishing the opponent's configurations.");
            var restored = Scenario.Read<ActorView>(Scenario.Write(view));
            Check.That(restored == view && restored.TravelProfiles.SequenceEqual(view.TravelProfiles),
                "Travel knowledge must survive the existing actor snapshot encoding with value equality.");
        }
    }

    private static void ReportKnowledge()
    {
        var view = View() with { NowUs = 10_000_000, Self = null, SelfReceivedUs = null };
        var preview = CommandMap.Route(view, "own", new(200, 1200), new(300, 1200));
        Check.That(preview.Ok && preview.StateEvidence is { Source: "unconfirmed", DriveAvailable: null },
            "An explicitly specified known-map route remains a static preview before any telemetry; it must not claim readiness.");
        var latest = new Telemetry("own", 2, 1_000_000, new(new(220, 1200), 0), 1, 0, true, true, false, null);
        var older = latest with { Sequence = 1, SampleUs = 0, Drive = false };
        view = view with
        {
            Peers = [new(older, 9_000_000)],
            CommandReports = [new("own:2", "telemetry", "own", 2, 1_000_000,
                [new("operator", 1_100_000), new("lieutenant", 2_000_000), new(view.Actor, 3_000_000)], latest)]
        };
        var route = CommandMap.Route(view, "own", new(220, 1200), new(300, 1200));
        Check.That(route.Ok && CommandMap.State(view, "own")?.State == latest &&
            route.StateEvidence is { Source: "command-report", SampleUs: 1_000_000, ReceivedUs: 3_000_000,
                AgeUs: 9_000_000, DriveAvailable: true },
            "Latest recipient-visible telemetry must retain original age and the final-hop receipt; a late older peer cannot replace it.");
        var lost = latest with { Drive = false };
        view = view with { CommandReports = [view.CommandReports[0] with { Telemetry = lost }] };
        Check.That(!CommandMap.Route(view, "own", new(220, 1200), new(300, 1200)).Ok,
            "A delivered report of unavailable drive remains a known refusal rather than unconfirmed readiness.");
    }

}
