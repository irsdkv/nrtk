using Godot;

namespace Nrtk;

// Paginated cards and the detail panel share static pictures. A changed draft is a
// new Build, even if it still has the original name and version.
internal static class MachinePortrait
{
    private static readonly Queue<(Build Build, Texture2D Image)> recent = [];

    public static Control Create(Build build) => new TextureRect
    {
        Texture = Picture(build),
        ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
        StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered,
        TextureFilter = CanvasItem.TextureFilterEnum.LinearWithMipmaps,
        SizeFlagsHorizontal = Control.SizeFlags.ExpandFill, SizeFlagsVertical = Control.SizeFlags.ExpandFill,
        MouseFilter = Control.MouseFilterEnum.Ignore
    };

    private static Texture2D Picture(Build build)
    {
        foreach (var entry in recent)
            if (ReferenceEquals(entry.Build, build)) return entry.Image;

        using var image = Render(build);
        image.GenerateMipmaps();
        var texture = ImageTexture.CreateFromImage(image);
        if (recent.Count == 16) recent.Dequeue();
        recent.Enqueue((build, texture));
        return texture;
    }

    // Orthographic projection in the same world coordinates as the assembly.
    // Draw only visible faces, resolving overlaps per pixel, without a live viewport.
    internal static Image Render(Build build)
    {
        // Keep long wings broadside to the picture, and handheld displays facing the reader.
        var direction = build.Appearance?.Frame switch
        {
            FrameKind.Wing or FrameKind.Vtol => new Vector3(-1, -.67f, .43f),
            FrameKind.Copter => new Vector3(-.49f, -.92f, 1),
            FrameKind.Handheld => new Vector3(-.73f, -.62f, -1),
            _ => new Vector3(-.72f, -.63f, 1)
        };
        var view = Basis.LookingAt(direction, Vector3.Up).Transposed();
        var light = view * new Vector3(-.22f, .9f, -.36f * direction.Z).Normalized();
        var faces = new List<PartSkin.Face>(1600);
        Vector3 low = Vector3.Inf, high = -Vector3.Inf;
        void Project(Transform3D transform, List<PartSkin.Face> source)
        {
            transform = new Transform3D(view, Vector3.Zero) * transform;
            foreach (var face in source)
            {
                var a = transform * face.A;
                var b = transform * face.B;
                var c = transform * face.C;
                var normal = (b - a).Cross(c - a);
                if (normal.Z <= 0) continue;
                low = low.Min(a).Min(b).Min(c);
                high = high.Max(a).Max(b).Max(c);
                float shade = .67f + .5f * normal.Normalized().Dot(light);
                var paint = (face.Paint * shade).Clamp();
                paint.A = 1;
                faces.Add(new(a, b, c, paint));
            }
        }

        foreach (var part in build.Design.Parts)
        {
            var body = PartSkin.Transform(build, part);
            Project(body, PartSkin.Geometry(build, part));
            if (part.Parent == null) continue;
            var parent = PartSkin.Transform(build, build.Design.Get(part.Parent));
            Project(Transform3D.Identity, PartSkin.Supports(build, part, parent, body));
        }

        var extent = high - low;
        float scale = Math.Min(412 / extent.X, 224 / extent.Y);
        int width = Mathf.CeilToInt(extent.X * scale) + 24;
        int height = Mathf.CeilToInt(extent.Y * scale) + 32;
        var pixels = new byte[width * height * 4];
        var depth = new float[width * height];
        Array.Fill(depth, float.NegativeInfinity);
        Vector3 Pixel(Vector3 point) =>
            new(12 + (point.X - low.X) * scale, 9 + (high.Y - point.Y) * scale, (point.Z - low.Z) * scale);

        foreach (var part in build.Design.Parts)
        {
            if (part.Parent != null && part.Mount != "tow") continue;
            var pose = PartSkin.Transform(build, part);
            var center = Pixel(view * new Vector3(pose.Origin.X, 0, pose.Origin.Z));
            Shadow(pixels, width, height, center, pose.Basis.Scale * scale);
        }
        foreach (var (a, b, c, paint) in faces)
            Triangle(pixels, depth, width, Pixel(a), Pixel(b), Pixel(c), paint);

        // A fine dark rim at depth discontinuities separates attached components.
        for (int i = width; i < depth.Length - width; i++)
        {
            float z = depth[i];
            if (float.IsNegativeInfinity(z)) continue;
            float next = Math.Min(Math.Min(depth[i - 1], depth[i + 1]), Math.Min(depth[i - width], depth[i + width]));
            if (z - next < 6) continue;
            for (int j = i * 4; j < i * 4 + 3; j++) pixels[j] = (byte)(pixels[j] * .66f);
        }
        return Image.CreateFromData(width, height, false, Image.Format.Rgba8, pixels);
    }

    private static void Triangle(byte[] pixels, float[] depth, int width, Vector3 a, Vector3 b, Vector3 c, Color paint)
    {
        var u = b - a;
        var v = c - a;
        float area = v.X * u.Y - u.X * v.Y;
        if (area < .001f) return;
        int left = (int)Math.Min(a.X, Math.Min(b.X, c.X)), right = (int)Math.Max(a.X, Math.Max(b.X, c.X));
        int top = (int)Math.Min(a.Y, Math.Min(b.Y, c.Y)), bottom = (int)Math.Max(a.Y, Math.Max(b.Y, c.Y));
        byte red = (byte)paint.R8, green = (byte)paint.G8, blue = (byte)paint.B8;
        for (int y = top; y <= bottom; y++)
        {
            float dy = y + .5f - a.Y;
            for (int x = left; x <= right; x++)
            {
                float dx = x + .5f - a.X;
                float s = dy * v.X - dx * v.Y;
                float t = dx * u.Y - dy * u.X;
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
    }

    private static void Shadow(byte[] pixels, int width, int height, Vector3 center, Vector3 size)
    {
        float rx = Math.Min(Math.Min(center.X, width - center.X) - 4, size.X * .41f + size.Z * .25f);
        float ry = Math.Min(Math.Min(center.Y, height - center.Y) - 4, size.X * .13f + size.Z * .14f);
        if (rx <= 0 || ry <= 0) return;
        for (int y = (int)(center.Y - ry); y < center.Y + ry; y++)
        {
            float dy = (y - center.Y) / ry;
            for (int x = (int)(center.X - rx); x < center.X + rx; x++)
            {
                float dx = (x - center.X) / rx;
                float opacity = Math.Clamp(1 - dx * dx - dy * dy, 0, 1);
                if (opacity == 0) continue;
                int index = (y * width + x) * 4;
                pixels[index] = 32;
                pixels[index + 1] = 52;
                pixels[index + 2] = 44;
                pixels[index + 3] = (byte)(90 * opacity);
            }
        }
    }
}
