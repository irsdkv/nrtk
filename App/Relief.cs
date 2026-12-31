using Godot;

namespace Nrtk;

// Only the ten immutable terrain plans are shared. Never cache a session overlay here.
internal sealed partial record Relief(ImageTexture Texture, List<(Vector2 Pixel, int Height)> DetailLabels)
{
    public const int Interval = 1, IndexInterval = 5;

    public List<(Vector2 Pixel, int Height)> Labels { get; } = Spaced(DetailLabels, 158);

    private static List<(Vector2 Pixel, int Height)> Spaced(
        IEnumerable<(Vector2 Pixel, int Height)> candidates, float distance)
    {
        List<(Vector2 Pixel, int Height)> result = [];
        foreach (var label in candidates)
            if (!result.Any(l => l.Pixel.DistanceSquaredTo(label.Pixel) < distance * distance))
                result.Add(label);
        return result;
    }

    private const int Resolution = 1024;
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
        return new(map.Texture, [.. map.DetailLabels.Select(l => (l.Pixel * scale, l.Height))]);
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

    // Pigment varies inside a surface. Only the model determines where it ends.
    private static float Margin(SurfaceKind[] surfaces, int x, int y)
    {
        const int n = Resolution;
        int i = y * n + x;
        var surface = surfaces[i];
        for (int d = 1; d <= 10; d++)
            if (x >= d && surfaces[i - d] != surface || x < n - d && surfaces[i + d] != surface ||
                y >= d && surfaces[i - d * n] != surface || y < n - d && surfaces[i + d * n] != surface)
                return (11 - d) / 10f;
        return 0;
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
        const int grainSize = 6, stride = n / grainSize + 2;
        var brush = new Random(531);
        var dye = new float[stride * stride];
        for (int i = 0; i < dye.Length; i++) dye[i] = brush.NextSingle() - .5f;
        float Wash(int x, int y, int size)
        {
            int i = (y / size) * stride + x / size;
            float u = (x % size) / (float)size, v = (y % size) / (float)size;
            return Mathf.Lerp(Mathf.Lerp(dye[i], dye[i + 1], u), Mathf.Lerp(dye[i + stride], dye[i + stride + 1], u), v);
        }

        List<(Vector2 Pixel, int Height)> candidates = [];
        Color low = new("eee6c7"), high = new("d9cda7"), contour = new("98794d");
        Color grove = new("b6c29b"), pine = new("57775a"), gravel = new("b09c76");
        Color water = new("8fbab5"), bank = new("618c88"), gap = new("746553");
        Color road = new("f8f1d6"), verge = new("ad9a72");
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
            bool major = level % IndexInterval == 0;
            float line = level == 0 || slope < 1e-6f ? 0 :
                Math.Clamp((major ? 1.65f : 1.05f) - Math.Abs(h - level) / slope, 0, 1);
            float shade = (dx + dy) / (float)step * .035f;
            float noise = (grain.NextSingle() - .5f) * .014f;
            var tint = low.Lerp(high, h / 14);
            tint = tint.Lightened((Wash(x, y, 36) + .45f * Wash(x, y, 18)) * .035f);
            var surface = surfaces[i];
            bool edge = x > 0 && surfaces[i - 1] != surface || x < n - 1 && surfaces[i + 1] != surface ||
                y > 0 && surfaces[i - n] != surface || y < n - 1 && surfaces[i + n] != surface;
            float strength = major ? .46f : .24f;
            switch (surface)
            {
                case SurfaceKind.Forest:
                    float shadeOfGreen = Wash(x, y, 24) + .55f * Wash(x, y, grainSize);
                    tint = tint.Lerp(grove, .88f).Lerp(pine, .07f + .15f * shadeOfGreen);
                    tint = tint.Lerp(low, Margin(surfaces, x, y) * (.32f - .39f * shadeOfGreen));
                    if (edge && (x + y) % 10 < 4) tint = tint.Lerp(pine, .58f);
                    strength *= .68f;
                    break;
                case SurfaceKind.Rough:
                    tint = tint.Lerp(gravel, .19f + .1f * Wash(x, y, 24));
                    if ((x + y) % 17 == 0) tint = tint.Lerp(gravel, .14f);
                    break;
                case SurfaceKind.Road:
                    tint = edge ? verge : road;
                    strength *= .27f;
                    shade *= .3f;
                    break;
                case SurfaceKind.Water:
                    float ripple = Wash(x, y, grainSize);
                    float current = Wash(x, y, 18) + .55f * ripple;
                    tint = water.Lerp(bank, .24f + .28f * current);
                    float coast = Margin(surfaces, x, y);
                    tint = tint.Lerp(low, coast * (.32f - .4f * current));
                    if (edge) tint = bank;
                    else if ((y + (int)(ripple * 4)) % 13 == 0 && current > .09f) tint = tint.Lightened(.17f);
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
            if (!ground.Obstacles.Any(b => b.Center.DistanceTo(p) < b.Radius + 17 * step))
                candidates.Add((at, level));
        }
        // Give index contours and peaks first choice of space at either scale.
        labels.AddRange(Spaced(candidates.OrderByDescending(l => l.Height % IndexInterval == 0)
            .ThenByDescending(l => l.Height), 94));

        // Light crown texture describes forest cover; only the larger dark-rimmed
        // landmark crowns below are solid individual obstacles.
        for (int y = 8; y < n - 8; y += 19)
        for (int x = 8; x < n - 8; x += 19)
        {
            int cx = x + grain.Next(-8, 9), cy = y + grain.Next(-8, 9);
            int r = grain.Next(2, 5);
            for (int v = -r; v <= r; v++)
            for (int u = -r; u <= r; u++)
            {
                if (u * u + v * v > r * r || cx + u < 0 || cx + u >= n || cy + v < 0 || cy + v >= n) continue;
                int i = (cy + v) * n + cx + u;
                if (surfaces[i] != SurfaceKind.Forest) continue;
                Paint(pixels, i, grove.Lerp(pine, .20f + .08f * (u + v) / r), 0);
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
