using Godot;

namespace Nrtk;

// One texture per prepared map. Each pixel's height, gradient and surface come
// from the same terrain used by navigation and the line-of-sight test.
internal static class Relief
{
    public static ImageTexture Render(Terrain ground, int size)
    {
        var pixels = new byte[size * size * 3];
        var grain = new Random(132);
        double scale = ground.Width / size;
        Color low = new("f2ebd3"), high = new("aab794"), contour = new("947d52");
        Color gravel = new("b7a078");
        int i = 0;
        for (int y = 0; y < size; y++)
        for (int x = 0; x < size; x++)
        {
            var p = new Point((x + 0.5) * scale, (y + 0.5) * scale);
            double h = ground.HeightAt(p);
            double dx = ground.HeightAt(p with { X = Math.Min(ground.Width, p.X + scale) }) - h;
            double dy = ground.HeightAt(p with { Y = Math.Min(ground.Height, p.Y + scale) }) - h;
            // Anti-alias 1 m isolines in screen space, suppress flat plateaux.
            double slope = double.Hypot(dx, dy);
            double line = h < 0.5 || slope < 1e-8 ? 0 : Math.Max(0, 1 - Math.Abs(h - Math.Round(h)) / slope);
            float shade = (float)((dx + dy) / scale * 0.14 + (grain.NextDouble() - 0.5) * 0.035);
            var tint = low.Lerp(high, (float)Math.Sqrt(h / 12));
            if (ground.IsRough(p))
                tint = tint.Lerp(gravel, (x + y) % 9 == 0 ? 0.62f : 0.28f);
            var color = tint.Lerp(contour, (float)line * (Math.Round(h) % 5 == 0 ? 0.93f : 0.6f));
            pixels[i++] = Channel(color.R + shade);
            pixels[i++] = Channel(color.G + shade);
            pixels[i++] = Channel(color.B + shade);
        }
        using var image = Image.CreateFromData(size, size, false, Image.Format.Rgb8, pixels);
        return ImageTexture.CreateFromImage(image);
    }

    private static byte Channel(float value) => (byte)(Math.Clamp(value, 0, 1) * 255);
}
