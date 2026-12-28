using Godot;

namespace Nrtk;

// Only the ten immutable terrain plans are shared. Never cache a session overlay here.
internal sealed record Relief(ImageTexture Texture, List<(Vector2 Pixel, int Height)> Labels)
{
    public const int Interval = 1;
    private const int Resolution = 768;
    private static readonly Dictionary<string, Relief> maps = [];
    private static readonly Dictionary<LandmarkKind, ImageTexture> signs = [];

    public static Texture2D Preview(Terrain ground) => Render(ground, Resolution).Texture;

    public static Relief Render(Terrain ground, int size)
    {
        if (!maps.TryGetValue(ground.MapId, out var map))
        {
            var labels = new List<(Vector2 Pixel, int Height)>();
            var pixels = Raster(ground, labels);
            map = new(TextureFrom(pixels, Resolution), labels);
            maps.Add(ground.MapId, map);
        }
        if (size == Resolution) return map;
        float scale = size / (float)Resolution;
        return new(map.Texture, [.. map.Labels.Select(l => (l.Pixel * scale, l.Height))]);
    }

    private static ImageTexture TextureFrom(byte[] pixels, int size)
    {
        using var image = Image.CreateFromData(size, size, false, Image.Format.Rgba8, pixels);
        return ImageTexture.CreateFromImage(image);
    }

    // Use the model's precedence at crossings. Between two vertical patch edges
    // the surface is constant along a scan line; sample an edge pixel separately.
    private static SurfaceKind[] Surfaces(Terrain ground, double step)
    {
        const int n = Resolution;
        var result = new SurfaceKind[n * n];
        var cuts = ground.Surfaces.SelectMany(p => new[] { p.X, p.X + p.Width })
            .Select(x => (int)(x / step)).SelectMany(x => new[] { x, x + 1 })
            .Where(x => x < n).Append(0).Append(n).Distinct().Order().ToArray();
        for (int y = 0; y < n; y++)
        for (int i = 0; i < cuts.Length - 1; i++)
        {
            int x = cuts[i];
            var surface = ground.SurfaceAt(new((x + .5) * step, (y + .5) * step));
            Array.Fill(result, surface, y * n + x, cuts[i + 1] - x);
        }
        return result;
    }

    private static byte[] Raster(Terrain ground, List<(Vector2 Pixel, int Height)> labels)
    {
        const int n = Resolution;
        double step = ground.Width / n;
        var surfaces = Surfaces(ground, step);
        var heights = new float[n * n];
        for (int y = 0; y < n; y++)
        for (int x = 0; x < n; x++)
            heights[y * n + x] = (float)ground.DeckHeightAt(new((x + .5) * step, (y + .5) * step));

        var pixels = new byte[n * n * 4];
        var grain = new Random(132);
        Color low = new("efe4c2"), high = new("d8c695"), contour = new("996332");
        Color grove = new("a9bc8d"), pine = new("3d6748"), gravel = new("b28a54");
        Color water = new("82bcb9"), bank = new("437679"), gap = new("63554a");
        Color road = new("fff8da"), verge = new("9d8257");
        for (int y = 0; y < n; y++)
        for (int x = 0; x < n; x++)
        {
            int i = y * n + x;
            float h = heights[i];
            // The drop at a gap has its own sign, not a band of fictitious slopes.
            float dx = x < n - 1 ? heights[i + 1] - h : h - heights[i - 1];
            float dy = y < n - 1 ? heights[i + n] - h : h - heights[i - n];
            float slope = MathF.Sqrt(dx * dx + dy * dy);
            int level = (int)MathF.Round(h / Interval) * Interval;
            bool major = level % 5 == 0;
            float line = level == 0 || slope < 1e-6f ? 0 :
                Math.Clamp((major ? 1.65f : 1.05f) - Math.Abs(h - level) / slope, 0, 1);
            float shade = (dx + dy) / (float)step * .12f;
            float noise = (grain.NextSingle() - .5f) * .033f;
            var tint = low.Lerp(high, h / 12);
            var surface = surfaces[i];
            bool edge = x > 0 && surfaces[i - 1] != surface || x < n - 1 && surfaces[i + 1] != surface ||
                y > 0 && surfaces[i - n] != surface || y < n - 1 && surfaces[i + n] != surface;
            float strength = major ? .69f : .41f;
            switch (surface)
            {
                case SurfaceKind.Forest:
                    tint = tint.Lerp(grove, .78f);
                    if (edge && (x + y) % 6 < 3) tint = pine;
                    strength *= .68f;
                    break;
                case SurfaceKind.Rough:
                    tint = tint.Lerp(gravel, (x + y) % 11 == 0 ? .54f : .23f);
                    break;
                case SurfaceKind.Road:
                    tint = edge ? verge : road;
                    strength *= .27f;
                    shade *= .3f;
                    break;
                case SurfaceKind.Water:
                    tint = edge ? bank : (y % 13 == 0 && (x + y * 3) % 37 < 11
                        ? water.Lightened(.29f) : water);
                    strength *= .27f;
                    shade *= .4f;
                    break;
                case SurfaceKind.Gap:
                    tint = edge || (x + y) % 7 < 2 ? gravel : gap;
                    strength = shade = 0;
                    break;
            }
            tint = tint.Lerp(contour, line * strength);
            Paint(pixels, i, tint, shade + noise);

            if (line < .86f || x < 24 || x >= n - 24 || y < 24 || y >= n - 24 ||
                y % 6 != 0 || surface != SurfaceKind.Soil) continue;
            Vector2 at = new(x + .5f, y + .5f);
            Point p = new(at.X * step, at.Y * step);
            if (!labels.Any(l => l.Pixel.DistanceSquaredTo(at) < 125 * 125) &&
                !ground.Obstacles.Any(b => b.Center.DistanceTo(p) < b.Radius + 17 * step))
                labels.Add((at, level));
        }

        // Small, scattered conifers are the forest fill, not individual obstacles.
        for (int y = 0; y < n; y += 14)
        for (int x = 0; x < n; x += 14)
        {
            int cx = x + grain.Next(2, 14), cy = y + grain.Next(5, 17);
            if (grain.Next(5) == 0) continue;
            int height = grain.Next(5, 11);
            float tone = grain.NextSingle() * .13f;
            for (int j = 0; j <= height; j++)
            for (int k = -2; k <= 2; k++)
            {
                int u = cx + k, v = cy - 5 + j;
                if (u >= n || v >= n || Math.Abs(k) > (j >= height - 1 ? 0 : (j + 1) / 3)) continue;
                int i = v * n + u;
                if (surfaces[i] == SurfaceKind.Forest) Paint(pixels, i, pine, tone + (k < 0 ? .10f : .01f));
            }
        }
        foreach (var landmark in ground.Landmarks)
        {
            var b = landmark.Body;
            Stamp(pixels, n, landmark.Kind, b.Center.X / step, b.Center.Y / step, b.Radius / step);
        }
        return pixels;
    }

    public static Texture2D Sign(LandmarkKind kind)
    {
        if (signs.TryGetValue(kind, out var sign)) return sign;
        var pixels = new byte[48 * 48 * 4];
        Stamp(pixels, 48, kind, 24, 24, 24);
        return signs[kind] = TextureFrom(pixels, 48);
    }

    // The outer ring follows the blocking disk exactly. Roofs and crowns inside
    // that boundary distinguish obstacle types without changing their footprint.
    private static void Stamp(byte[] pixels, int size, LandmarkKind kind, double cx, double cy, double radius)
    {
        Color ink = new("665238"), roof = new("b69a73"), light = new("dac49a");
        Color leaves = new("64844d"), crown = new("aec47e"), trunk = new("375738");
        for (int y = Math.Max(0, (int)(cy - radius)); y < Math.Min(size, cy + radius); y++)
        for (int x = Math.Max(0, (int)(cx - radius)); x < Math.Min(size, cx + radius); x++)
        {
            double u = (x + .5 - cx) / radius, v = (y + .5 - cy) / radius;
            double d = u * u + v * v;
            if (d > 1) continue;
            var fill = ink;
            if (kind == LandmarkKind.Tree)
            {
                double angle = Math.Atan2(v, u);
                double scallop = Math.Sin(7 * angle) + .6 * Math.Sin(13 * angle);
                fill = d > .90 || d < .008 ? trunk : d + .14 * scallop > .64 ? leaves :
                    leaves.Lerp(crown, (float)(.49 - .34 * (u + v) + .08 * scallop));
            }
            else if (kind == LandmarkKind.Rubble)
            {
                double a = u + .32 * v, b = v - .32 * u;
                double course = Math.Floor(b * 3.5);
                double brick = a * 1.7 + course * .5;
                if (d < .85 && b * 3.5 - course > .22 && brick - Math.Floor(brick) > .13)
                    fill = b * 3.5 - course < .48 ? light : roof;
            }
            else
            {
                double width = kind == LandmarkKind.House ? .64 : .77;
                double height = kind == LandmarkKind.Factory ? .55 : .49;
                if (Math.Abs(u) > width || Math.Abs(v) > height)
                {
                    bool shadow = Math.Abs(u - .08) < width && Math.Abs(v - .10) < height;
                    fill = shadow ? roof : d < .92 ? light.Lightened(.47f) : roof;
                }
                else if (Math.Abs(u) < width - .06 && Math.Abs(v) < height - .06)
                {
                    double pitch = kind == LandmarkKind.Factory ? Math.Sin(13 * u) : v * 2;
                    fill = pitch < 0 ? roof : ink.Lightened(.14f);
                    if (Math.Abs(pitch) < .12) fill = ink;
                    if (kind == LandmarkKind.Block && Math.Abs(u) < .33 && Math.Abs(v) < .22) fill = light;
                }
            }
            Paint(pixels, y * size + x, fill, 0);
        }
    }

    private static void Paint(byte[] pixels, int i, Color tint, float shade)
    {
        pixels[4 * i] = Channel(tint.R + shade);
        pixels[4 * i + 1] = Channel(tint.G + shade);
        pixels[4 * i + 2] = Channel(tint.B + shade);
        pixels[4 * i + 3] = 255;
    }

    private static byte Channel(float value) => (byte)(Math.Clamp(value, 0, 1) * 255);
}
