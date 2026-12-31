using Godot;

namespace Nrtk;

internal static class TeamSymbols
{
    public static Color Color(string? side, IEnumerable<string>? knownSides = null) =>
        new(TeamPresentation.For(side, knownSides).ColorHex);

    public static void Draw(Control canvas, Vector2 center, float radius, TeamMarker marker, Color tint)
    {
        if (marker == TeamMarker.Circle)
            canvas.DrawCircle(center, radius, tint, true, -1, true);
        else
        {
            Vector2[] points = marker == TeamMarker.Hexagon
                ? [new(-1, 0), new(-.5f, -.866f), new(.5f, -.866f), new(1, 0), new(.5f, .866f), new(-.5f, .866f)]
                : [Vector2.Left, Vector2.Up, Vector2.Right, Vector2.Down];
            for (int i = 0; i < points.Length; i++) points[i] = center + points[i] * radius;
            canvas.DrawColoredPolygon(points, tint);
        }
    }
}
