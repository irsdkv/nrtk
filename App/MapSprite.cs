using Godot;

namespace Nrtk;

// An overhead drawing of the installed assembly, with the vehicle's actual
// origin retained as its pivot. Its paint never encodes the team's identity.
internal sealed partial class MapSprite : IDisposable
{
    public ImageTexture Body { get; private set; } = null!;
    public ImageTexture Shadow { get; private set; } = null!;
    private readonly Bitmap hitMask = new();
    public Vector2 Pivot { get; private set; }
    public float PixelsPerMetre { get; private set; }
    public Rect2 BoundsMetres { get; private set; }
    public float HeightMetres { get; private set; }
    public string Label { get; }

    public MapSprite(Build drawing) : this(new SkinModel(drawing)) { }
    public MapSprite(MapDrawing drawing) : this(new SkinModel(drawing)) { CreateLayers(drawing); }
    private MapSprite(SkinModel drawing)
    {
        using var frame = Render(drawing);
        Load(frame);
        Label = Caption(drawing);
    }

    private MapSprite(Frame frame)
    {
        Load(frame);
        Label = "";
    }

    private void Load(Frame frame)
    {
        hitMask.CreateFromImageAlpha(frame.Body, .12f);
        frame.Body.GenerateMipmaps();
        frame.Shadow.GenerateMipmaps();
        Body = ImageTexture.CreateFromImage(frame.Body);
        Shadow = ImageTexture.CreateFromImage(frame.Shadow);
        Pivot = frame.Pivot;
        PixelsPerMetre = frame.PixelsPerMetre;
        BoundsMetres = frame.BoundsMetres;
        HeightMetres = frame.HeightMetres;
    }

    public static string Caption(Build drawing) => Caption(new SkinModel(drawing));
    public static string Caption(MapDrawing drawing) => Caption(new SkinModel(drawing));
    public static string ModelName(string id) =>
        id.StartsWith("Парк · ", StringComparison.Ordinal) ? id[7..] : id;
    private static string Caption(SkinModel drawing) => $"{ModelName(drawing.Id)} · в. {drawing.Version}";

    public void Dispose()
    {
        Body.Dispose();
        Shadow.Dispose();
        hitMask.Dispose();
        mapHull?.Dispose();
        foreach (var layer in mapLayers) layer.Sprite?.Dispose();
    }

    public bool Hit(Vector2 cursor, Vector2 at, double heading, float pixelsPerMetre)
    {
        var pixel = (cursor - at).Rotated(-(float)heading) * (PixelsPerMetre / pixelsPerMetre) + Pivot;
        var cell = new Vector2I((int)MathF.Floor(pixel.X), (int)MathF.Floor(pixel.Y));
        var size = hitMask.GetSize();
        return cell.X >= 0 && cell.Y >= 0 && cell.X < size.X && cell.Y < size.Y && hitMask.GetBitv(cell);
    }

    public Rect2 Draw(Control canvas, Vector2 at, double heading, float pixelsPerMetre, float opacity = 1)
    {
        float scale = pixelsPerMetre / PixelsPerMetre;
        var turn = new Transform2D((float)heading, at);
        var shift = new Vector2(1.4f, 1.9f) + new Vector2(.18f, .24f) * Math.Min(HeightMetres * pixelsPerMetre, 36);
        var paint = new Color(1, 1, 1, opacity);
        canvas.DrawSetTransform(at + shift, (float)heading, Vector2.One * scale);
        canvas.DrawTexture(Shadow, -Pivot, paint);
        canvas.DrawSetTransform(at, (float)heading, Vector2.One * scale);
        canvas.DrawTexture(Body, -Pivot, paint);
        canvas.DrawSetTransform(Vector2.Zero);
        var corner = -Pivot * scale;
        var size = Body.GetSize() * scale;
        var bounds = new Rect2(turn * corner, Vector2.Zero);
        for (int i = 1; i < 4; i++)
            bounds = bounds.Expand(turn * (corner + new Vector2((i & 1) == 0 ? 0 : size.X, (i & 2) == 0 ? 0 : size.Y)));
        return bounds.Merge(new Rect2(bounds.Position + shift, bounds.Size));
    }

    internal sealed record Frame(Image Body, Image Shadow, Vector2 Pivot, float PixelsPerMetre,
        Rect2 BoundsMetres, float HeightMetres) : IDisposable
    {
        public void Dispose() { Body.Dispose(); Shadow.Dispose(); }
    }

    // Rasterize at twice the texture resolution: small optics, tread rails and
    // rotor rims remain clean when the map turns the complete drawing.
    internal static Frame Render(Build drawing) => Render(new SkinModel(drawing));
    internal static Frame Render(MapDrawing drawing) => Render(new SkinModel(drawing));
    private static Frame Render(SkinModel drawing, HashSet<string>? include = null, Transform3D? frame = null, HashSet<string>? barrels = null)
    {
        const int detail = 384, margin = 16, sampling = 2;
        var faces = new List<PartSkin.Face>(1600);
        Vector3 low = Vector3.Inf, high = -Vector3.Inf;
        float heightMetres = 0;
        Vector3 Project(Vector3 p) => new(p.X, -p.Z, p.Y);
        void Add(Transform3D transform, IEnumerable<PartSkin.Face> triangles)
        {
            foreach (var face in triangles)
            {
                var a = Project(transform * face.A);
                var b = Project(transform * face.B);
                var c = Project(transform * face.C);
                var normal = (b - a).Cross(c - a);
                if (normal.Z <= 0) continue;
                low = low.Min(a).Min(b).Min(c);
                high = high.Max(a).Max(b).Max(c);
                heightMetres = Math.Max(heightMetres, Math.Max(a.Z, Math.Max(b.Z, c.Z)));
                // Neutral overhead light lets the map rotate the body without
                // rotating a painted sun highlight along with it.
                float shade = .58f + .48f * normal.Normalized().Z;
                var paint = (face.Paint * shade).Clamp();
                paint.A = 1;
                faces.Add(new(a, b, c, paint));
            }
        }

        foreach (var part in drawing.Parts)
        {
            if (!drawing.Body(part.Id) || include != null && !include.Contains(part.Id)) continue;
            var body = PartSkin.Transform(drawing, part);
            var silhouette = body;
            // Reveal the existing lower running gear at map size. A strict
            // overhead roof hides the wheel cuts, tread links and foot ends.
            // This is a drawing exaggeration; model dimensions stay untouched.
            if (!drawing.Flying && part.Kind == PartKind.Drive &&
                drawing.Appearance?.Frame is FrameKind.Wheels or FrameKind.Tracks or FrameKind.Legs)
                silhouette.Basis *= Basis.FromScale(new Vector3(1, 1, 1.24f));
            var geometry = PartSkin.Geometry(drawing, part);
            if (barrels?.Contains(part.Id) == true)
            {
                // Lengthen the existing front barrel in the map drawing only.
                // Its base, housing and actual assembly dimensions stay intact.
                static Vector3 Muzzle(Vector3 p) => p.X > .2f ? p with { X = .2f + (p.X - .2f) * 2.2f } : p;
                for (int i = 0; i < geometry.Count; i++)
                {
                    var f = geometry[i];
                    geometry[i] = f with { A = Muzzle(f.A), B = Muzzle(f.B), C = Muzzle(f.C) };
                }
            }
            Add((frame ?? Transform3D.Identity) * silhouette, geometry);
            if (part.Parent is not { } parent || include != null && !include.Contains(parent)) continue;
            Add(frame ?? Transform3D.Identity, PartSkin.Supports(drawing, part,
                PartSkin.Transform(drawing, drawing.Get(parent)), body));
        }

        var extent = high - low;
        float scale = detail / Math.Max(extent.X, extent.Y);
        int width = Mathf.CeilToInt(extent.X * scale / sampling) * sampling + margin * 2;
        int height = Mathf.CeilToInt(extent.Y * scale / sampling) * sampling + margin * 2;
        var pixels = new byte[width * height * 4];
        var depth = new float[width * height];
        Array.Fill(depth, float.NegativeInfinity);
        Vector3 Pixel(Vector3 p) => new(margin + (p.X - low.X) * scale,
            margin + (p.Y - low.Y) * scale, p.Z * scale);
        foreach (var face in faces)
            Triangle(pixels, depth, width, height, Pixel(face.A), Pixel(face.B), Pixel(face.C), face.Paint);

        // A narrow recess at a height step separates a removable module from the
        // roof below it. This follows real geometry rather than an icon stencil.
        for (int y = 1; y < height - 1; y++)
        for (int x = 1; x < width - 1; x++)
        {
            int i = y * width + x;
            if (float.IsNegativeInfinity(depth[i])) continue;
            float neighbor = Math.Min(Math.Min(depth[i - 1], depth[i + 1]), Math.Min(depth[i - width], depth[i + width]));
            float relief = depth[i] - neighbor;
            float darken = float.IsNegativeInfinity(neighbor) ? .63f : relief > 3 ? .76f : 1;
            for (int channel = 0; channel < 3; channel++) pixels[i * 4 + channel] = (byte)(pixels[i * 4 + channel] * darken);
        }
        var image = Image.CreateFromData(width, height, false, Image.Format.Rgba8, pixels);
        image.Resize((width + 1) / sampling, (height + 1) / sampling, Image.Interpolation.Lanczos);
        var size = image.GetSize();
        var shadow = SoftShadow(image.GetData(), size.X, size.Y);
        return new(image, shadow, new Vector2(margin - low.X * scale, margin - low.Y * scale) / sampling,
            scale / sampling, new(new Vector2(low.X, low.Y), new(extent.X, extent.Y)), heightMetres);
    }

    private static void Triangle(byte[] pixels, float[] depth, int width, int height,
        Vector3 a, Vector3 b, Vector3 c, Color paint)
    {
        var u = b - a;
        var v = c - a;
        float area = u.X * v.Y - u.Y * v.X;
        if (area <= 0) return;
        int left = Math.Max(0, Mathf.FloorToInt(Math.Min(a.X, Math.Min(b.X, c.X))));
        int right = Math.Min(width - 1, Mathf.CeilToInt(Math.Max(a.X, Math.Max(b.X, c.X))));
        int top = Math.Max(0, Mathf.FloorToInt(Math.Min(a.Y, Math.Min(b.Y, c.Y))));
        int bottom = Math.Min(height - 1, Mathf.CeilToInt(Math.Max(a.Y, Math.Max(b.Y, c.Y))));
        byte red = (byte)paint.R8, green = (byte)paint.G8, blue = (byte)paint.B8;
        for (int y = top; y <= bottom; y++)
        for (int x = left; x <= right; x++)
        {
            float dx = x + .5f - a.X, dy = y + .5f - a.Y;
            float s = dx * v.Y - dy * v.X;
            float t = u.X * dy - u.Y * dx;
            if (s < 0 || t < 0 || s + t > area) continue;
            float z = a.Z + (s * u.Z + t * v.Z) / area;
            int i = y * width + x;
            if (depth[i] >= z) continue;
            depth[i] = z;
            pixels[i * 4] = red;
            pixels[i * 4 + 1] = green;
            pixels[i * 4 + 2] = blue;
            pixels[i * 4 + 3] = 255;
        }
    }

    private static Image SoftShadow(byte[] pixels, int width, int height)
    {
        var alpha = new float[width * height];
        var work = new float[alpha.Length];
        for (int i = 0; i < alpha.Length; i++) alpha[i] = pixels[i * 4 + 3];
        ReadOnlySpan<int> weights = [1, 4, 6, 4, 1];
        for (int pass = 0; pass < 2; pass++)
        {
            for (int y = 0; y < height; y++)
            for (int x = 0; x < width; x++)
            {
                float sum = 0;
                for (int k = -2; k <= 2; k++)
                    if (x + k >= 0 && x + k < width) sum += alpha[y * width + x + k] * weights[k + 2];
                work[y * width + x] = sum / 16;
            }
            for (int y = 0; y < height; y++)
            for (int x = 0; x < width; x++)
            {
                float sum = 0;
                for (int k = -2; k <= 2; k++)
                    if (y + k >= 0 && y + k < height) sum += work[(y + k) * width + x] * weights[k + 2];
                alpha[y * width + x] = sum / 16;
            }
        }
        var shadow = new byte[pixels.Length];
        for (int i = 0; i < alpha.Length; i++)
        {
            shadow[i * 4] = 19;
            shadow[i * 4 + 1] = 31;
            shadow[i * 4 + 2] = 24;
            shadow[i * 4 + 3] = (byte)(alpha[i] * .35f);
        }
        return Image.CreateFromData(width, height, false, Image.Format.Rgba8, shadow);
    }
}
