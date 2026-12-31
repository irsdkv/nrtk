using Godot;

namespace Nrtk;

// One flat-shaded mesh per selectable part. Keep the triangles independent of the scene
// so the same shapes, paints and poses can also be projected into catalog illustrations.
internal sealed partial class PartSkin
{
    internal readonly record struct Face(Vector3 A, Vector3 B, Vector3 C, Color Paint);
    private readonly List<Face> faces = [];
    private readonly Vector3 size;

    private PartSkin(Vector3 size) => this.size = size;

    // Keep render-only scales invertible and coordinates within float precision.
    // The model and saved catalog retain the exact authored values.
    private const float DrawingLimit = 8192;
    private static Vector3 SizeOf(SkinPart p)
    {
        static float Axis(double value) => (float)Math.Clamp(value, 1e-6, DrawingLimit);
        return new(Axis(p.LengthM), Axis(p.HeightM), Axis(p.WidthM));
    }

    public static Transform3D Pose(Transform3 pose)
    {
        static float Position(double value) => (float)Math.Clamp(value, -DrawingLimit, DrawingLimit);
        float yaw = (float)pose.Yaw;
        if (!float.IsFinite(yaw)) yaw = (float)Math.Atan2(Math.Sin(pose.Yaw), Math.Cos(pose.Yaw));
        return new(new Basis(Vector3.Up, yaw), new(Position(pose.X), Position(pose.Z), -Position(pose.Y)));
    }

    public static Transform3D Transform(Build build, Part part) => Transform(new SkinModel(build), new SkinPart(part));
    public static Transform3D Transform(MapDrawing drawing, MapPart part) => Transform(new SkinModel(drawing), new SkinPart(part));
    internal static Transform3D Transform(SkinModel model, SkinPart part)
    {
        var pose = Pose(model.Pose(part.Id));
        return new(pose.Basis * Basis.FromScale(SizeOf(part)), pose.Origin);
    }

    public static List<Face> Geometry(Build build, Part part) => Geometry(new SkinModel(build), new SkinPart(part));
    public static List<Face> Geometry(MapDrawing drawing, MapPart part) => Geometry(new SkinModel(drawing), new SkinPart(part));
    internal static List<Face> Geometry(SkinModel model, SkinPart part)
    {
        var skin = new PartSkin(SizeOf(part));
        skin.Draw(model, part);
        return skin.faces;
    }

    public static Node3D Create(Build build, Part part) => DrawMesh(Geometry(build, part));

    private static MeshInstance3D DrawMesh(List<Face> triangles)
    {
        var vertices = new Vector3[triangles.Count * 3];
        var normals = new Vector3[vertices.Length];
        var colors = new Color[vertices.Length];
        int i = 0;
        foreach (var (a, b, c, paint) in triangles)
        {
            // Godot uses clockwise front faces.
            vertices[i] = a;
            vertices[i + 1] = c;
            vertices[i + 2] = b;
            normals[i] = normals[i + 1] = normals[i + 2] = (b - a).Cross(c - a).Normalized();
            colors[i] = colors[i + 1] = colors[i + 2] = paint;
            i += 3;
        }
        using var arrays = new Godot.Collections.Array();
        arrays.Resize((int)Mesh.ArrayType.Max);
        arrays[(int)Mesh.ArrayType.Vertex] = vertices;
        arrays[(int)Mesh.ArrayType.Normal] = normals;
        arrays[(int)Mesh.ArrayType.Color] = colors;
        var mesh = new ArrayMesh();
        mesh.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles, arrays);
        return new()
        {
            Mesh = mesh,
            MaterialOverride = new StandardMaterial3D
            {
                VertexColorUseAsAlbedo = true, VertexColorIsSrgb = true, Metallic = .09f, Roughness = .65f
            }
        };
    }

    private void Quad(Color paint, Vector3 a, Vector3 b, Vector3 c, Vector3 d)
    {
        faces.Add(new(a, b, c, paint));
        faces.Add(new(c, d, a, paint));
    }

    private void Block(Color paint, Vector3 center, Vector3 extent, Basis rotation)
    {
        var x = rotation.X * extent.X * .5f;
        var y = rotation.Y * extent.Y * .5f;
        var z = rotation.Z * extent.Z * .5f;
        void Pair(Vector3 u, Vector3 v, Vector3 w)
        {
            var a = center + w;
            var b = center - w;
            Quad(paint, a - u - v, a + u - v, a + u + v, a - u + v);
            Quad(paint, b - u + v, b + u + v, b + u - v, b - u - v);
        }
        Pair(x, y, z);
        Pair(z, x, y);
        Pair(y, z, x);
    }

    private void Box(Color paint, float x, float y, float z, float length, float height, float width, float yaw = 0)
        => Block(paint, new(x, y, z), new(length, height, width), new Basis(Vector3.Up, yaw));

    private void Beam(Color paint, Vector3 a, Vector3 b, float width, float height)
    {
        var delta = b - a;
        if (delta.IsZeroApprox()) return;
        var up = Math.Abs(delta.Normalized().Y) > .99f ? Vector3.Forward : Vector3.Up;
        Block(paint, (a + b) / 2, new(width, height, delta.Length()), Basis.LookingAt(delta, up));
    }

    // Extrude a footprint listed counterclockwise as viewed from above (+X right, +Z down).
    private void Plate(Color paint, float y, float height, ReadOnlySpan<Vector2> footprint)
    {
        Vector3 Point(Vector2 p) => new(p.X, y + height / 2, p.Y);
        Vector3 down = Vector3.Down * height;
        var start = Point(footprint[0]);
        for (int i = 0; i < footprint.Length; i++)
        {
            var a = Point(footprint[i]);
            var b = Point(footprint[(i + 1) % footprint.Length]);
            Quad(paint, a, a + down, b + down, b);
            if (i == 0 || i == footprint.Length - 1) continue;
            faces.Add(new(start, a, b, paint));
            faces.Add(new(start + down, b + down, a + down, paint));
        }
    }

    private void Drum(Color paint, Vector3 center, float diameter, float height, Vector3 axis = default,
        float inner = 0)
    {
        if (axis == default) axis = Vector3.Up;
        var x = axis == Vector3.Right ? Vector3.Up : Vector3.Right;
        var z = axis.Cross(x);
        // Diameter is in local height units for wheels/lenses, shorter plan dimension for upright parts.
        var radius = diameter * (axis == Vector3.Up ? Math.Min(size.X, size.Z) : size.Y) * .5f;
        x = x * radius / size;
        z = z * radius / size;
        if (axis == Vector3.Right && size.Y > size.Z) z *= size.Z / size.Y;
        var a = center + axis * height * .5f;
        var b = center - axis * height * .5f;
        var prev = x;
        const int steps = 16;
        for (int i = 1; i <= steps; i++)
        {
            var angle = i * Mathf.Tau / steps;
            var next = x * Mathf.Cos(angle) + z * Mathf.Sin(angle);
            Quad(paint, a + prev, b + prev, b + next, a + next);
            if (inner > 0)
            {
                var u = prev * inner;
                var v = next * inner;
                Quad(paint, a + prev, a + next, a + v, a + u);
                Quad(paint, b + next, b + prev, b + u, b + v);
                Quad(paint, a + v, b + v, b + u, a + u);
            }
            else
            {
                faces.Add(new(a, a + prev, a + next, paint));
                faces.Add(new(b, b + next, b + prev, paint));
            }
            prev = next;
        }
    }
}
