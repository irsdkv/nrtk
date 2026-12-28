namespace Nrtk;

// Detached rows in metres, north to south. A prepared map contains no live
// obstacles, positions, scenario sites or observations.
public sealed record MapGeography(string MapId, int Grid, double GapDepth, int[][] Heights,
    IReadOnlyList<SurfacePatch> Surfaces, IReadOnlyList<Landmark> Landmarks);

public sealed partial class Terrain
{
    public MapGeography Geography()
    {
        var rows = new int[heights.GetLength(0)][];
        for (int y = 0; y < rows.Length; y++)
        {
            rows[y] = new int[heights.GetLength(1)];
            for (int x = 0; x < rows[y].Length; x++) rows[y][x] = heights[y, x];
        }
        return new(MapId, Grid, GapDepth, rows, Surfaces, Landmarks);
    }
}
