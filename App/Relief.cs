using Godot;

namespace Nrtk;

// A prepared map is immutable. Sample its heights and surface once per map.
internal sealed record Relief(ImageTexture Texture, List<(Vector2 Pixel, int Height)> Labels)
{
    public const int Interval = 1;

    public static Relief Render(Terrain ground, int size)
    {
        var pixels = new byte[size * size * 3];
        var labels = new List<(Vector2 Pixel, int Height)>();
        var grain = new Random(132);
        double scale = ground.Width / size;
        Color low = new("f6eed9"), high = new("bdc99e"), contour = new("846234");
        Color gravel = new("ac844d"), trees = new("68a474"), road = new("fffdfa");
        Color water = new("74bbcf"), gap = new("635953");
        int i = 0;
        for (int y = 0; y < size; y++)
        for (int x = 0; x < size; x++)
        {
            var p = new Point((x + 0.5) * scale, (y + 0.5) * scale);
            double h = ground.HeightAt(p);
            // A vertical step at a gap has its own symbol, not a gradual slope.
            double top = ground.DeckHeightAt(p);
            double dx = ground.DeckHeightAt(p with { X = Math.Min(ground.Width, p.X + scale) }) - top;
            double dy = ground.DeckHeightAt(p with { Y = Math.Min(ground.Height, p.Y + scale) }) - top;
            double slope = double.Hypot(dx, dy);
            int level = (int)Math.Round(h / Interval) * Interval;
            double line = level == 0 || slope < 1e-8 ? 0 : Math.Max(0, 1 - Math.Abs(h - level) / slope);
            float shade = (float)((dx + dy) / scale * 0.14 + (grain.NextDouble() - 0.5) * 0.035);
            var tint = low.Lerp(high, (float)Math.Sqrt(top / 12));
            var surface = ground.SurfaceAt(p);
            tint = surface switch
            {
                SurfaceKind.Rough => tint.Lerp(gravel, (x + y) % 9 == 0 ? .6f : .27f),
                SurfaceKind.Forest => tint.Lerp(trees, (x + y / 7 * 4) % 9 < 2 && y % 7 < 2 ? .94f : .45f),
                SurfaceKind.Road => road,
                SurfaceKind.Water => water,
                SurfaceKind.Gap => (x + y) % 5 == 0 ? gravel : gap,
                _ => tint
            };
            if (surface != SurfaceKind.Gap)
                tint = tint.Lerp(contour, (float)line * (level % 5 == 0 ? .95f : .62f));
            pixels[i++] = Channel(tint.R + shade);
            pixels[i++] = Channel(tint.G + shade);
            pixels[i++] = Channel(tint.B + shade);

            // Pick readable positions on the rendered isolines, away from objects and the frame.
            if (line < .85 || x < 18 || x >= size - 18 || y < 18 || y >= size - 18 ||
                y % 6 != 0 || surface != SurfaceKind.Soil) continue;
            Vector2 at = new(x + .5f, y + .5f);
            if (!labels.Any(label => label.Pixel.DistanceSquaredTo(at) < 100 * 100) &&
                !ground.Obstacles.Any(b => b.Center.DistanceTo(p) < b.Radius + 4))
                labels.Add((at, level));
        }
        using var image = Image.CreateFromData(size, size, false, Image.Format.Rgb8, pixels);
        return new(ImageTexture.CreateFromImage(image), labels);
    }

    private static byte Channel(float value) => (byte)(Math.Clamp(value, 0, 1) * 255);
}
