namespace Nrtk;

static class PreparedMapsChecks
{
    public static void Run()
    {
        var maps = Terrain.MapIds.Select(id => new Terrain(id)).ToArray();
        Check.That(maps.Length == 13 && maps.DistinctBy(m => m.MapId).Count() == 13 &&
            maps.DistinctBy(m => m.Name).Count() == 13 && maps.All(m => !string.IsNullOrWhiteSpace(m.Name)),
            "Every prepared map must be identifiable in the picker and in saved scenarios.");
        foreach (var map in maps)
        {
            var geography = Scenario.Read<MapGeography>(Scenario.Write(map.Geography()));
            Check.That(geography.MapId == map.MapId && geography.Grid == Terrain.Grid &&
                geography.GapDepth == Terrain.GapDepth && geography.Surfaces.SequenceEqual(map.Surfaces) &&
                geography.Landmarks.SequenceEqual(map.Landmarks) &&
                geography.Heights.Length == 1 + map.Height / Terrain.Grid &&
                geography.Heights.All(row => row.Length == 1 + map.Width / Terrain.Grid),
                "The external program receives the same fixed relief, obstacles and ordered surface layers as the map.");
            for (int y = 0; y < geography.Heights.Length; y++)
            for (int x = 0; x < geography.Heights[y].Length; x++)
                Check.That(geography.Heights[y][x] == map.DeckHeightAt(new(x * Terrain.Grid, y * Terrain.Grid)),
                    "Geography rows must start in the north and match the simulation's triangular mesh.");
        }
        try
        {
            _ = new Terrain("missing");
            throw new InvalidOperationException("An unknown map must not silently load another plan.");
        }
        catch (InvalidDataException) { }

        string Read(string preset) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Scenario", preset + ".json"));
        string catalog = Read("catalog");
        string[] presets = ["pass", "mixed", "communications", "command", "service", "campaign"];
        foreach (string preset in presets)
        {
            var scenario = Scenario.Read<Scenario>(Read(preset));
            foreach (var map in maps)
            {
                var battle = Episode.Load(catalog, Scenario.Write(scenario with { Map = map.MapId }));
                if (preset == "pass")
                    Check.That(Episode.Resume(battle.Snapshot()).Terrain.MapId == map.MapId,
                        $"The saved episode must reopen on {map.Name}.");
                if (map.Width == 160) continue;
                foreach (var placement in scenario.Vehicles)
                    Check.That(map.SurfaceAt(placement.Start.Position) is not (SurfaceKind.Gap or SurfaceKind.Water),
                        $"{map.Name} / {preset}: {placement.Vehicle} must not be stranded at startup.");
                foreach (var node in scenario.Terminals)
                    if (node.Station?.Position is { } p)
                        Check.That(p.Z > map.HeightAt(new(p.X, p.Y)),
                            $"{map.Name} / {preset}: {node.Id} must start above ground.");
                if (preset == "campaign") CheckCentralApproach(map, scenario, catalog);
            }
        }

        var ford = new Terrain("ford-1");
        Check.That(ford.Width == 200 && Reaches(ford, new(50, 120), new(50, 160)) &&
            Reaches(ford, new(150, 120), new(150, 160)) && !Reaches(ford, new(70, 120), new(70, 160)) &&
            ford.SurfaceAt(new(50, 140)) == SurfaceKind.Rough,
            "Only the two shallow channels allow travel between the banks.");
        var ridge = new Terrain("ridge-1");
        Check.That(ridge.Width == 320 && !ridge.HasLineOfSight(new(80, 280), new(240, 280)) &&
            ridge.HasLineOfSight(new(80, 280), new(240, 280), 15, 15) && !ridge.HasSupport(new(160, 234)),
            "The southern ridge masks a low observer but not one above the crest. The cut has no deck support.");
        var grove = new Terrain("grove-1");
        Check.That(grove.Width == 640 &&
            Math.Abs(grove.PathLength(new(400, 300), new(620, 300), SurfaceKind.Forest) - 177) < 1e-9 &&
            grove.PathLength(new(400, 320), new(620, 320), SurfaceKind.Forest) == 0 &&
            Reaches(grove, new(400, 320), new(620, 320)) && !Reaches(grove, new(400, 292), new(480, 292)),
            "The road gives a clear route through the eastern grove. The nearby stand of trees blocks travel.");
        CheckDistrict("canal-1", "canal-ruins-1", 240, new(120, 40), new(120, 120));
        CheckDistrict("works-1", "works-ruins-1", 480, new(360, 240), new(360, 360));
        CheckLargeLandscapes();
    }

    private static void CheckLargeLandscapes()
    {
        var basin = new Terrain("basin-1");
        Check.That(basin.Width == 2400 && basin.Height == 2400 &&
            Reaches(basin, new(200, 1200), new(800, 800)) &&
            Reaches(basin, new(800, 800), new(1600, 800)) &&
            Reaches(basin, new(1600, 800), new(2100, 1200)) &&
            Reaches(basin, new(200, 1200), new(800, 1600)) &&
            Reaches(basin, new(800, 1600), new(1600, 1600)) &&
            Reaches(basin, new(1600, 1600), new(2100, 1200)) &&
            !Reaches(basin, new(900, 1200), new(1300, 1200)) &&
            basin.SurfaceAt(new(1200, 800)) == SurfaceKind.Road &&
            basin.SurfaceAt(new(1200, 1600)) == SurfaceKind.Road,
            "The two broad basin crossings have physically clear approaches. The river still stops a direct drive.");
        Check.That(!basin.HasLineOfSight(new(500, 280), new(1050, 280)) &&
            basin.HasLineOfSight(new(500, 280), new(1050, 280), 40, 40) &&
            basin.PathLength(new(690, 300), new(970, 300), SurfaceKind.Forest) > 200,
            "The northern wooded ridge masks a low observer while an elevated observer sees over it.");

        CheckDistrict("district-1", "district-ruins-1", 2000, new(400, 280), new(400, 600));
        foreach (string id in new[] { "district-1", "district-ruins-1" })
        {
            var district = new Terrain(id);
            Check.That(Reaches(district, new(200, 1000), new(800, 1000)) &&
                Reaches(district, new(800, 1000), new(800, 600)) &&
                Reaches(district, new(800, 600), new(1600, 600)) &&
                Reaches(district, new(1600, 600), new(1600, 1400)) &&
                Reaches(district, new(1500, 1000), new(1600, 1000)) &&
                district.CanStand(new(1000, 1000), 25) &&
                !district.HasLineOfSight(new(880, 750), new(1020, 750)),
                $"{id}: main streets and plazas stay accessible while the blocks provide real occlusion.");
        }
    }

    private static void CheckCentralApproach(Terrain map, Scenario scenario, string catalog)
    {
        double center = map.Width / 2;
        Point Shift(Point p) => new(p.X + center - 80, p.Y + center - 80);
        var centered = scenario with
        {
            Map = map.MapId,
            Vehicles = scenario.Vehicles.Select(v => v with
                { Start = v.Start with { Position = Shift(v.Start.Position) } }).ToArray(),
            Sites = scenario.Sites.Select(s => s with
                { Body = s.Body with { Center = Shift(s.Body.Center) } }).ToArray()
        };
        _ = Episode.Load(catalog, Scenario.Write(centered));
        foreach (var node in scenario.Terminals)
            if (node.Station?.Position is { } p)
                Check.That(p.Z > map.HeightAt(Shift(new(p.X, p.Y))),
                    $"{map.Name}: centered station {node.Id} must stay above ground.");
        Check.That(map.Width == map.Height &&
            centered.Vehicles.All(v => map.SurfaceAt(v.Start.Position) is not (SurfaceKind.Water or SurfaceKind.Gap)) &&
            Reaches(map, Shift(new(21, 85)), Shift(new(64, 80))) &&
            Reaches(map, Shift(new(139, 75)), Shift(new(96, 80))),
            $"{map.Name}: allow the campaign formation at the center with approaches from both sides.");
    }

    private static void CheckDistrict(string id, string damaged, int size, Point crossing, Point alternative)
    {
        var intact = new Terrain(id);
        var ruins = new Terrain(damaged);
        Check.That(intact.Width == size && ruins.Width == size && intact.Surfaces.SequenceEqual(ruins.Surfaces) &&
            intact.Landmarks.All(l => ruins.Landmarks.Any(r => r.Id == l.Id && r.Kind == l.Kind &&
                r.Body.Center == l.Body.Center && r.Body.Radius == l.Body.Radius)) &&
            intact.Landmarks.Any(l => ruins.Landmarks.Any(r => r.Id == l.Id && r.Body.Height < l.Body.Height)),
            $"{id}: the damaged variant must use the original plan and actually lower buildings.");
        for (int y = 0; y <= size; y += Terrain.Grid)
        for (int x = 0; x <= size; x += Terrain.Grid)
            Check.That(intact.HeightAt(new(x, y)) == ruins.HeightAt(new(x, y)), $"{id}: preserve relief.");
        Point West(Point p) => new(p.X - 15, p.Y);
        Point East(Point p) => new(p.X + 15, p.Y);
        Check.That(intact.SurfaceAt(crossing) == SurfaceKind.Road &&
            intact.HasLineOfSight(West(crossing), East(crossing)) && !ruins.HasLineOfSight(West(crossing), East(crossing)) &&
            Reaches(intact, West(crossing), East(crossing)) && !Reaches(ruins, West(crossing), East(crossing)) &&
            Reaches(ruins, West(alternative), East(alternative)),
            $"{id}: rubble interrupts a road and its sight line while an alternative stays open.");
    }

    private static bool Reaches(Terrain map, Point start, Point end)
    {
        var drive = new DriveProfile(2, 1, 40, 500, 108, 32, 30, .8, 1);
        var pose = new Pose(start, Math.Atan2(end.Y - start.Y, end.X - start.X));
        for (int i = 0; i < 1000; i++)
        {
            var step = GroundMotion.Propose(pose, end, map, drive, 500, 30_000_000);
            if (step.Blocked) return false;
            if (step.Reached) return true;
            pose = step.Pose;
        }
        throw new InvalidOperationException($"{map.Name}: movement failed to settle between {start} and {end}.");
    }
}
