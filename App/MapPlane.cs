using Godot;

namespace Nrtk;

public partial class Battle
{
    // Both live and static maps use square, clipped canvases. The offset is in screen pixels.
    private readonly record struct MapPlane(Control Canvas, Terrain Ground, float ScaleM, Vector2 Offset)
    {
        public Vector2 At(Point p) => new Vector2((float)p.X, (float)p.Y) * ScaleM - Offset;

        public void DrawGrid(List<Rect2> labels)
        {
            float size = Canvas.Size.X;
            int interval = Terrain.Grid;
            while (interval * ScaleM < 55) interval *= 2;
            var line = new Color("4b5c533b");
            for (int m = 0; m <= Ground.Width; m += interval)
            {
                var at = At(new(m, m));
                if (at.X >= 0 && at.X < size)
                {
                    Canvas.DrawLine(new(at.X, 0), new(at.X, size), line);
                    if (at.X > 33 && at.X < size - 14)
                    {
                        var rect = new Rect2(at.X - 13, 2, 26, 17);
                        if (!labels.Any(l => l.Intersects(rect)))
                        {
                            Canvas.DrawString(AtlasUi.Body, new(at.X - 13, 15), $"{m}",
                                HorizontalAlignment.Center, 26, 12, Ink);
                            labels.Add(rect);
                        }
                    }
                }
                if (at.Y >= 0 && at.Y < size)
                {
                    Canvas.DrawLine(new(0, at.Y), new(size, at.Y), line);
                    if (at.Y > 20 && at.Y < size - 8)
                    {
                        var rect = new Rect2(3, at.Y - 9, 26, 18);
                        if (labels.Any(l => l.Intersects(rect))) continue;
                        Canvas.DrawString(AtlasUi.Body, new(5, at.Y + 4), $"{m}", fontSize: 12, modulate: Ink);
                        labels.Add(rect);
                    }
                }
            }
        }

        public Vector2 Objective(Point center, double radius)
        {
            var p = At(center);
            Region(center, radius, new Color("edb43935"));
            float r = (float)radius * ScaleM;
            if (r <= Ground.Width * ScaleM * 1.42)
                for (int n = 0; n < 48; n++)
                    Canvas.DrawArc(p, r, n * Mathf.Tau / 48, (n + 0.6f) * Mathf.Tau / 48, 4, Bronze, 2, true);
            Canvas.DrawLine(p + Vector2.Left * 9, p + Vector2.Right * 9, Bronze, 1.6f, true);
            Canvas.DrawLine(p + Vector2.Up * 9, p + Vector2.Down * 9, Bronze, 1.6f, true);
            return new(p.X, Math.Max(0, p.Y - r));
        }

        // Clip disks at the map edge. A sensor estimate can lie far outside the map.
        public void Region(Point center, double radius, Color color)
        {
            if (radius <= 0) return;
            float size = Canvas.Size.X;
            // The canvas clips ordinary disks. Keep very large or distant estimates
            // in double precision until they intersect the visible rectangle.
            if (Ground.Contains(center) && radius * ScaleM <= size * 2)
            {
                Canvas.DrawCircle(At(center), (float)radius * ScaleM, color, true, -1, true);
                return;
            }
            for (int y = 0; y < size; y++)
            {
                double dy = ((y + .5 + Offset.Y) / ScaleM - center.Y) / radius;
                if (Math.Abs(dy) >= 1) continue;
                double span = radius * Math.Sqrt(1 - dy * dy);
                double left = Math.Max(0, (center.X - span) * ScaleM - Offset.X);
                double right = Math.Min(size, (center.X + span) * ScaleM - Offset.X);
                if (right > left) Canvas.DrawLine(new((float)left, y + .5f), new((float)right, y + .5f), color, 1);
            }
        }
    }
}
