using Godot;

namespace Nrtk;

internal sealed partial record Relief
{
    private readonly record struct HeightLine(Vector2 From, Vector2 To, int Height);
    private static readonly Dictionary<string, HeightLine[]> heightLines = [];

    // These are permanent geographic details. No live or actor-specific state is cached.
    public static void DrawDetail(Control canvas, Terrain ground, float scale, Vector2 offset)
    {
        var viewport = new Rect2(Vector2.Zero, canvas.Size);
        var visible = new Rect2(offset / scale, canvas.Size / scale)
            .Intersection(new Rect2(0, 0, (float)ground.Width, (float)ground.Height));
        float detail = Math.Clamp((scale * (float)ground.Width / Resolution - 1) / 1.4f, 0, 1);
        if (detail > 0)
        {
            if (!heightLines.TryGetValue(ground.MapId, out var lines))
                heightLines.Add(ground.MapId, lines = TraceHeights(ground));
            foreach (var line in lines)
            {
                var bounds = new Rect2(line.From, line.To - line.From).Abs();
                if (!visible.Grow(.5f).Intersects(bounds, true)) continue;
                bool major = line.Height % IndexInterval == 0;
                canvas.DrawLine(line.From * scale - offset, line.To * scale - offset,
                    new Color(new Color("94764d"), detail * (major ? .48f : .24f)), major ? 1.3f : .8f, true);
            }
        }
        if (scale >= 5) DrawCover(canvas, ground, visible, scale, offset);
        foreach (var landmark in ground.Landmarks)
        {
            var at = new Vector2((float)landmark.Body.Center.X, (float)landmark.Body.Center.Y) * scale - offset;
            float r = (float)landmark.Body.Radius * scale;
            if (r < 12 || !viewport.Intersects(new Rect2(at - Vector2.One * r, Vector2.One * r * 2))) continue;
            DrawLandmark(canvas, landmark, at, r);
        }
    }

    private static HeightLine[] TraceHeights(Terrain ground)
    {
        var plan = ground.Geography();
        List<HeightLine> lines = [];
        void Triangle(Vector2 a, Vector2 b, Vector2 c, int za, int zb, int zc)
        {
            int low = Math.Min(za, Math.Min(zb, zc)), high = Math.Max(za, Math.Max(zb, zc));
            for (int level = Math.Max(1, low + 1); level <= high; level++)
            {
                List<Vector2> points = [];
                void Edge(Vector2 from, Vector2 to, int first, int last)
                {
                    if ((first < level) == (last < level)) return;
                    var p = from.Lerp(to, (level - first) / (float)(last - first));
                    if (!points.Contains(p)) points.Add(p);
                }
                Edge(a, b, za, zb); Edge(b, c, zb, zc); Edge(c, a, zc, za);
                if (points.Count == 2) lines.Add(new(points[0], points[1], level));
            }
        }
        for (int y = 0; y < plan.Heights.Length - 1; y++)
        for (int x = 0; x < plan.Heights[y].Length - 1; x++)
        {
            var a = new Vector2(x * plan.Grid, y * plan.Grid);
            var b = a + Vector2.Right * plan.Grid;
            var c = a + Vector2.Down * plan.Grid;
            var d = a + Vector2.One * plan.Grid;
            Triangle(a, b, c, plan.Heights[y][x], plan.Heights[y][x + 1], plan.Heights[y + 1][x]);
            Triangle(d, c, b, plan.Heights[y + 1][x + 1], plan.Heights[y + 1][x], plan.Heights[y][x + 1]);
        }
        return [.. lines];
    }

    private static uint Grain(int x, int y)
    {
        uint value = unchecked((uint)x * 374761393 + (uint)y * 668265263);
        value = (value ^ value >> 13) * 1274126177;
        return value ^ value >> 16;
    }

    private static void DrawCover(Control canvas, Terrain ground, Rect2 visible, float scale, Vector2 offset)
    {
        // Sample only the visible metres; a large arena costs no more at close zoom.
        const float step = 3;
        for (int y = (int)Math.Floor(visible.Position.Y / step); y <= visible.End.Y / step; y++)
        for (int x = (int)Math.Floor(visible.Position.X / step); x <= visible.End.X / step; x++)
        {
            uint seed = Grain(x, y);
            var p = new Point((x + .25 + (seed & 255) / 512d) * step,
                (y + .25 + (seed >> 8 & 255) / 512d) * step);
            if (!ground.Contains(p)) continue;
            var kind = ground.SurfaceAt(p);
            var at = new Vector2((float)p.X, (float)p.Y) * scale - offset;
            float size = (.14f + (seed >> 16 & 255) / 1400f) * scale;
            if (kind == SurfaceKind.Forest)
            {
                // Soft undergrowth is a texture, not a new blocking tree.
                if (ground.Landmarks.Any(l => p.DistanceTo(l.Body.Center) < l.Body.Radius + .6)) continue;
                var tint = new Color("64805a45");
                canvas.DrawCircle(at, size, tint, true, -1, true);
                canvas.DrawCircle(at - new Vector2(size * .45f, size * .35f), size * .75f, new Color("b1c28e66"), true, -1, true);
            }
            else if (kind is SurfaceKind.Soil or SurfaceKind.Rough && scale >= 12)
            {
                Color tint = kind == SurfaceKind.Rough ? new("8f795b30") : new("9d95632b");
                canvas.DrawLine(at - Vector2.Right * size, at + Vector2.Right * size, tint, 1, true);
                if ((seed & 3) == 0) canvas.DrawLine(at, at + new Vector2(size * .3f, -size * .65f), tint, 1, true);
            }
            else if (kind == SurfaceKind.Water && scale >= 8)
                canvas.DrawArc(at, size * 2.2f, .25f, 2.6f, 7, new Color("e1f2e650"), 1, true);
        }
    }

    private static void DrawLandmark(Control canvas, Landmark landmark, Vector2 at, float r)
    {
        var ink = new Color("6e6951");
        if (landmark.Kind == LandmarkKind.Tree)
        {
            canvas.DrawCircle(at, r, new Color("71835f"), true, -1, true);
            const int count = 48;
            var crown = new Vector2[count];
            for (int i = 0; i < count; i++)
            {
                float angle = i * Mathf.Tau / count;
                float radius = r * (.84f + .07f * MathF.Sin(angle * 7) + .035f * MathF.Sin(angle * 11));
                crown[i] = at + Vector2.FromAngle(angle) * radius;
            }
            canvas.DrawColoredPolygon(crown, new Color("8ea267"));
            canvas.DrawPolyline([.. crown, crown[0]], new Color("556c4d"), 1.1f, true);
            for (int i = 0; i < 7; i++)
            {
                var center = at + Vector2.FromAngle(i * Mathf.Tau / 7) * r * .46f;
                canvas.DrawCircle(center, r * (.26f + (i % 3) * .025f),
                    new Color(i < 4 ? "a9ba7a88" : "657e5088"), true, -1, true);
            }
            canvas.DrawCircle(at - Vector2.One * r * .13f, r * .27f, new Color("afbf7c77"), true, -1, true);
        }
        else if (landmark.Kind == LandmarkKind.Rubble)
        {
            canvas.DrawCircle(at, r, new Color("b6a581"), true, -1, true);
            for (int i = 0; i < 17; i++)
            {
                float angle = i * 2.4f;
                var center = at + Vector2.FromAngle(angle) * r * (.15f + .034f * i);
                var half = Vector2.One * r * (.065f + .012f * (i % 4));
                Vector2[] stone = [center + new Vector2(-half.X, -half.Y), center + new Vector2(half.X * .8f, -half.Y * .6f),
                    center + half, center + new Vector2(-half.X * .7f, half.Y * .75f)];
                canvas.DrawColoredPolygon(stone, new Color(i % 3 == 0 ? "c7ba99" : "91866c"));
                canvas.DrawPolyline([.. stone, stone[0]], new Color("716b57"), .8f, true);
            }
        }
        else
        {
            // The circular apron marks the model's exact solid footprint, including
            // the corners not occupied by the illustrative roof inside it.
            canvas.DrawCircle(at, r, new Color("d4c9a9"), true, -1, true);
            var half = new Vector2(landmark.Kind == LandmarkKind.House ? .65f : .77f,
                landmark.Kind == LandmarkKind.Factory ? .55f : .49f) * r;
            var roof = new Rect2(at - half, half * 2);
            var shadow = new Rect2(roof.Position + Vector2.One * r * .065f, roof.Size);
            canvas.DrawRect(shadow, new Color("776e5860"));
            canvas.DrawRect(roof, new Color("b09b78"));
            canvas.DrawRect(new Rect2(roof.Position, new(roof.Size.X, half.Y)), new Color("c7b58c"));
            canvas.DrawRect(roof, ink, false, 1.1f);
            canvas.DrawLine(new(roof.Position.X, at.Y), new(roof.End.X, at.Y), ink, 1.1f, true);
            if (landmark.Kind == LandmarkKind.Factory)
            {
                for (int i = 1; i < 6; i++)
                {
                    float x = Mathf.Lerp(roof.Position.X, roof.End.X, i / 6f);
                    canvas.DrawLine(new(x, roof.Position.Y + 2), new(x, roof.End.Y - 2), new Color("7a755d"), 1, true);
                }
            }
            else if (r >= 26)
            {
                for (int i = 1; i <= 3; i++)
                {
                    float x = Mathf.Lerp(roof.Position.X, roof.End.X, i / 4f);
                    canvas.DrawRect(new Rect2(x - r * .045f, at.Y - half.Y * .73f, r * .09f, r * .12f), new Color("8c927e"));
                }
            }
            if (landmark.Kind == LandmarkKind.Block)
            {
                var court = new Rect2(at - half * .38f, half * .76f);
                canvas.DrawRect(court, new Color("cfc6a8"));
                canvas.DrawRect(court, new Color("8a826b"), false, 1);
            }
        }
        canvas.DrawArc(at, r, 0, Mathf.Tau, 64, new Color(ink, .6f), .9f, true);
    }
}
