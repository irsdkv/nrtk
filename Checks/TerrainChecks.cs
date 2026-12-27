namespace Nrtk;

static class TerrainChecks
{
    public static void Run()
    {
        var valley = new Terrain();
        Check.That(valley.HeightAt(new(10, 5)) == 5 && valley.HeightAt(new(15, 15)) == 8.25 &&
            valley.HeightAt(new(160, 160)) == 1, "Both triangle faces and the outer corner use the prepared heights.");
        var pit = new Point(65, 99);
        Check.That(!valley.HasSupport(pit) && valley.HasSupport(new(62, 99)) &&
            valley.HeightAt(pit) == -2 && valley.DeckHeightAt(pit) == 0 &&
            !valley.ClearRay(pit, -1, new(61, 99), .1),
            "The upper rim supports a load and hides a low object standing on the lower surface.");

        var town = new Terrain(Terrain.City);
        var ruins = new Terrain(Terrain.Ruins);
        var road = new Point(44, 44);
        Check.That(town.Surfaces.SequenceEqual(ruins.Surfaces) &&
            town.Landmarks.All(l => ruins.Landmarks.Any(r => l.Id == r.Id && l.Body.Center == r.Body.Center)) &&
            town.HeightAt(new(40, 20)) == 7 && ruins.HeightAt(new(40, 20)) == 7 &&
            town.SurfaceAt(road) == SurfaceKind.Road && town.CanStand(road, 1) && !ruins.CanStand(road, 1) &&
            town.HasLineOfSight(new(37, 44), new(51, 44)) && !ruins.HasLineOfSight(new(37, 44), new(51, 44)),
            "The same intersection on the same town plan becomes blocked by rubble.");

        var a = new Point(20, 80);
        var b = new Point(40, 80);
        Obstacle[] hanging = [new(new(30, 80), 1, 2, BaseZ: 2)];
        Check.That(!valley.ClearRay(a, 1, b, 5, hanging) && !valley.ClearRay(b, 5, a, 1, hanging) &&
            !valley.ClearRay(hanging[0].Center, 1, hanging[0].Center, 5, hanging) &&
            valley.ClearRay(a, 1, b, 1, hanging) && valley.ClearRay(a, 5, b, 5, hanging) &&
            valley.ClearRay(a, 1, b, 5) && !valley.Obstacles.Contains(hanging[0]),
            "A raised obstruction blocks both directions and vertical rays only inside its volume. It never joins public geography.");
        Check.That(Math.Abs(valley.PathLength(new(10, 40), new(60, 40), SurfaceKind.Forest) - 28) < 1e-9 &&
            Math.Abs(town.PathLength(new(140, 0), new(140, 160), SurfaceKind.Water) - 135) < 1e-9,
            "Count only actual path through a medium. Both bridges replace the underlying water.");
    }
}
