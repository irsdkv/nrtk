using Godot;

namespace Nrtk;

public partial class Battle
{
    // Canvas-local metres share one scale on both axes. The offset is in screen pixels.
    private readonly record struct MapPlane(Control Canvas, Terrain Ground, float ScaleM, Vector2 Offset)
    {
        public Vector2 At(Point p) => new Vector2((float)p.X, (float)p.Y) * ScaleM - Offset;

        public void DrawGrid(List<Rect2> labels)
        {
            Vector2 size = Canvas.Size;
            int interval = Terrain.Grid;
            while (interval * ScaleM < 75) interval *= 2;
            var line = new Color("4b5c5328");
            for (int m = 0; m <= Ground.Width; m += interval)
            {
                float x = At(new(m, 0)).X;
                if (x < 0 || x >= size.X) continue;
                Canvas.DrawLine(new(x, 0), new(x, size.Y), line);
                var rect = new Rect2(x - 15, 2, 30, 17);
                if (x < 34 || x >= size.X - 16 || labels.Any(l => l.Intersects(rect))) continue;
                Canvas.DrawString(AtlasUi.Body, new(x - 15, 15), $"{m}", HorizontalAlignment.Center, 30, 12, Ink);
                labels.Add(rect);
            }
            for (int m = 0; m <= Ground.Height; m += interval)
            {
                float y = At(new(0, m)).Y;
                if (y < 0 || y >= size.Y) continue;
                Canvas.DrawLine(new(0, y), new(size.X, y), line);
                var rect = new Rect2(3, y - 9, 30, 18);
                if (y < 22 || y >= size.Y - 8 || labels.Any(l => l.Intersects(rect))) continue;
                Canvas.DrawString(AtlasUi.Body, new(5, y + 4), $"{m}", fontSize: 12, modulate: Ink);
                labels.Add(rect);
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
            Vector2 size = Canvas.Size;
            // The canvas clips ordinary disks. Keep very large or distant estimates
            // in double precision until they intersect the visible rectangle.
            if (Ground.Contains(center) && radius * ScaleM <= Math.Max(size.X, size.Y) * 2)
            {
                Canvas.DrawCircle(At(center), (float)radius * ScaleM, color, true, -1, true);
                return;
            }
            for (int y = 0; y < size.Y; y++)
            {
                double dy = ((y + .5 + Offset.Y) / ScaleM - center.Y) / radius;
                if (Math.Abs(dy) >= 1) continue;
                double span = radius * Math.Sqrt(1 - dy * dy);
                double left = Math.Max(0, (center.X - span) * ScaleM - Offset.X);
                double right = Math.Min(size.X, (center.X + span) * ScaleM - Offset.X);
                if (right > left) Canvas.DrawLine(new((float)left, y + .5f), new((float)right, y + .5f), color, 1);
            }
        }
    }
}
