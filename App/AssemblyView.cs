using Godot;
using A = Nrtk.AtlasUi;

namespace Nrtk;

public partial class AssemblyView : VBoxContainer
{
    public event Action<string>? Selected;
    public event Action<Build, string>? Moved;

    public event Action<Service?>? LayerChanged;
    public Service? Layer => layer;

    private static readonly Color Ink = AtlasUi.Ink, Teal = AtlasUi.Teal, Red = AtlasUi.Rust;
    private static readonly string[] Angles = ["Спереди справа", "Спереди слева", "Сзади слева", "Сзади справа"];
    private static readonly Vector3[] Views = [new(1, 1, 1), new(1, 1, -1), new(-1, 1, -1), new(-1, 1, 1)];
    private readonly SubViewport world = new() { OwnWorld3D = true, Msaa3D = Viewport.Msaa.Msaa4X };
    private readonly Camera3D camera = new() { Projection = Camera3D.ProjectionType.Orthogonal };
    private readonly ShaderMaterial paper = new();
    private readonly PlaneMesh contact = new() { Size = new(1.42f, 1.42f) };
    private readonly TextureRect surface = new()
    {
        Name = "Projection", ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
        SizeFlagsVertical = SizeFlags.ExpandFill, ClipContents = true, MouseFilter = MouseFilterEnum.Stop,
        FocusMode = FocusModeEnum.All, AccessibilityName = "Модель сборки. Стрелки сдвигают вид."
    };
    private readonly Label angle = Caption(), hint = Caption();
    private readonly HBoxContainer tools = new() { MouseFilter = MouseFilterEnum.Ignore };
    private readonly Dictionary<string, MeshInstance3D> bodies = [];
    private readonly List<(Button Button, Service? Layer)> tabs = [];
    private bool fitting;
    private Build draft = null!;
    private AssemblyDesign design = null!;
    private string selected = "";
    private Service? layer;
    private int view = 1;
    private float fittedSize;

    public override void _Ready()
    {
        CustomMinimumSize = new(425, 330);
        SizeFlagsHorizontal = SizeFlagsVertical = SizeFlags.ExpandFill;
        AddThemeConstantOverride("separation", 6);
        AddChild(surface);
        surface.AddChild(world);
        world.AddChild(camera);
        surface.Texture = world.GetTexture();
        surface.Resized += Resize;
        surface.GuiInput += InputOnView;
        surface.Draw += DrawOverlay;
        surface.FocusEntered += surface.QueueRedraw;
        surface.FocusExited += CancelDrag;
        LightStudio();

        // Share the two margins reserved by Fit with the selected and secondary captions.
        surface.AddChild(tools);
        tools.SetAnchorsPreset(LayoutPreset.TopRight);
        tools.Position = new(surface.Size.X - 312, 7);
        tools.Size = new(304, 30);
        Tool("‹", "Предыдущий ракурс", () => Turn(-1));
        tools.AddChild(angle);
        Tool("›", "Следующий ракурс", () => Turn(1));
        Tool("−", "Отдалить", () => Zoom(1.25f));
        Tool("+", "Приблизить", () => Zoom(.8f));
        Tool("Вписать", "Показать всю сборку", Fit);

        surface.AddChild(hint);
        hint.SetAnchorsPreset(LayoutPreset.BottomWide);
        hint.OffsetTop = -40;
        hint.OffsetBottom = -2;
        hint.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        hint.MaxLinesVisible = 2;
        hint.ClipText = true;
        hint.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;

        var layers = new HBoxContainer();
        AddChild(layers);
        var group = new ButtonGroup();
        foreach (var (name, service) in new (string, Service?)[]
            { ("Сборка", null), ("Крепления", Service.Mount), ("Питание", Service.Power),
              ("Данные", Service.Data), ("Управление", Service.Control) })
        {
            var button = A.ActionButton(name, () => ShowLayer(service), AtlasAction.Choice);
            button.AccessibilityName = name;
            button.CustomMinimumSize = new(0, 39);
            button.AddThemeFontSizeOverride("font_size", 14);
            button.SizeFlagsHorizontal = SizeFlags.ExpandFill;
            button.ToggleMode = true;
            button.ButtonGroup = group;
            layers.AddChild(button);
            tabs.Add((button, service));
        }
        MarkLayer();
        Turn(0);
        if (draft != null) { Rebuild(); Fit(); Status(); }
    }

    public void ShowLayer(Service? service)
    {
        if (layer == service) return;
        CancelDrag();
        layer = service;
        labelBounds.Clear();
        MarkLayer();
        Status();
        surface.QueueRedraw();
        LayerChanged?.Invoke(layer);
    }

    private void MarkLayer()
    {
        foreach (var (button, service) in tabs)
        {
            bool active = service == layer;
            button.ButtonPressed = active;
            button.Text = (active ? "✓ " : "") + button.AccessibilityName;
            A.Paint(button, active ? AtlasAction.Selected : AtlasAction.Choice);
        }
    }

    private static Label Caption()
    {
        var label = A.Text("", 13, Ink);
        label.AddThemeColorOverride("font_outline_color", new Color("e4e5d8"));
        label.AddThemeConstantOverride("outline_size", 3);
        label.HorizontalAlignment = HorizontalAlignment.Center;
        label.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        return label;
    }

    private void Tool(string text, string description, Action action)
    {
        var button = A.ActionButton(text, action, AtlasAction.Choice);
        button.AccessibilityName = button.TooltipText = description;
        button.CustomMinimumSize = new(text.Length == 1 ? 29 : 65, 30);
        button.AddThemeFontSizeOverride("font_size", text.Length == 1 ? 20 : 13);
        tools.AddChild(button);
    }

    private void LightStudio()
    {
        camera.Environment = new Godot.Environment
        {
            AmbientLightSource = Godot.Environment.AmbientSource.Color,
            AmbientLightColor = new Color("f0f7ff"), AmbientLightEnergy = .65f
        };
        world.AddChild(new DirectionalLight3D
        {
            RotationDegrees = new(-55, -28, 0), LightEnergy = .28f, LightColor = new Color("fffdf7"),
            ShadowEnabled = true, ShadowOpacity = .48f, DirectionalShadowMaxDistance = 50
        });

        // Keep the paper and fine grid independent of the directional light and of the
        // selected part's emission. The compatibility renderer uses sRGB output.
        paper.Shader = new Shader { Code = """
            shader_type spatial;
            render_mode unshaded;
            uniform float spacing = 0.25;
            varying vec2 pos;
            void vertex() { pos = VERTEX.xz; }
            void fragment() {
                vec2 p = pos / spacing;
                vec2 step_size = fwidth(p);
                vec2 cell = abs(fract(p - 0.5) - 0.5) / step_size;
                float grid = (1.0 - smoothstep(0.0, 0.86, min(cell.x, cell.y)))
                    * (1.0 - smoothstep(0.07, 0.2, step_size.x));
                ALBEDO = vec3(0.891, 0.899, 0.845) - vec3(0.10, 0.083, 0.076) * grid;
            }
            """ };
        world.AddChild(new MeshInstance3D
        {
            Mesh = new PlaneMesh { Size = new(1000, 1000) },
            Position = new(0, -.005f, 0),
            MaterialOverride = paper,
            CastShadow = GeometryInstance3D.ShadowCastingSetting.Off
        });
        contact.Material = new ShaderMaterial { Shader = new Shader { Code = """
            shader_type spatial;
            render_mode unshaded;
            void fragment() {
                vec2 d = UV * 2.0 - 1.0;
                float r = dot(d * d, d * d);
                ALBEDO = vec3(0.13, 0.20, 0.17);
                ALPHA = 0.29 * (1.0 - smoothstep(0.03, 0.95, r));
            }
            """ } };
    }

    public void Present(Build build, string selectedId, bool fit = false, bool preview = false)
    {
        bool changed = draft != build;
        labelBounds.Clear();
        if (pressed != null) EndDrag();
        draft = build;
        fitting = preview;
        selected = selectedId;
        if (!IsNodeReady()) return;
        if (changed) Rebuild();
        else Highlight();
        if (fit || fittedSize == 0) Fit();
        Status();
        surface.QueueRedraw();
    }

    private static Transform3D Pose(Transform3 p) => new(new Basis(Vector3.Up, (float)p.Yaw),
        new Vector3((float)p.X, (float)p.Z, -(float)p.Y));

    private void Rebuild()
    {
        EndDrag();
        foreach (var node in bodies.Values) node.QueueFree();
        bodies.Clear();
        design = draft.Design;
        foreach (var part in design.Parts)
        {
            var body = (MeshInstance3D)PartSkin.Create(draft, part);
            body.Transform = PartSkin.Transform(draft, part);
            bodies.Add(part.Id, body);
            world.AddChild(body);
            // One footprint per independent object. A towed load rests on its own wheels.
            if (part.Parent == null || design.PortOf(part.Parent, part.Mount!).Mode == "tow")
            {
                float span = draft.Flight != null && part == design.Root ? .72f : 1;
                body.AddChild(new MeshInstance3D
                {
                    Name = "Footprint", Mesh = contact,
                    Position = new(0, (-.002f - body.Position.Y) / body.Scale.Y, 0),
                    Scale = new(span, 1, span), CastShadow = GeometryInstance3D.ShadowCastingSetting.Off
                });
            }
        }
        foreach (var part in design.Parts)
            if (part.Parent is string parent)
                PartSkin.Attach(draft, part, bodies[parent], bodies[part.Id]);
        Highlight();
    }

    private void Highlight()
    {
        foreach (var (id, body) in bodies)
        {
            var material = (StandardMaterial3D)body.MaterialOverride;
            material.EmissionEnabled = id == selected;
            if (id != selected) continue;
            material.Emission = fitting ? AtlasUi.Gold : Teal;
            material.EmissionEnergyMultiplier = fitting ? .38f : .13f;
        }
    }

    private void Resize()
    {
        if (surface.Size.X < 2 || surface.Size.Y < 2) return;
        world.Size = (Vector2I)surface.Size;
        Fit();
    }

    private void Turn(int step)
    {
        view = (view + step + Views.Length) % Views.Length;
        angle.Text = Angles[view];
        camera.Basis = Basis.LookingAt(-Views[view], Vector3.Up);
        Fit();
    }

    private static IEnumerable<Vector3> Corners(MeshInstance3D body)
    {
        var box = body.GetAabb();
        for (int i = 0; i < 8; i++)
            yield return body.Transform * box.GetEndpoint(i);
    }

    private void Fit()
    {
        if (bodies.Count == 0 || surface.Size.X < 2 || surface.Size.Y < 2) return;
        var points = bodies.Values.SelectMany(Corners).Select(p => p * camera.Basis);
        var bounds = new Aabb(points.First(), Vector3.Zero);
        foreach (var p in points) bounds = bounds.Expand(p);
        // Leave room above and below for labels without shrinking wide, low assemblies.
        fittedSize = Mathf.Max(bounds.Size.Y * surface.Size.Y / Math.Max(1, surface.Size.Y - 84),
            1.09f * bounds.Size.X * surface.Size.Y / surface.Size.X);
        camera.Size = fittedSize;
        // Keep a similar number of cells at fit; zoom then magnifies the grid with the model.
        paper.SetShaderParameter("spacing", MathF.Pow(2, MathF.Round(MathF.Log2(fittedSize / 8))));
        camera.Position = camera.Basis * (bounds.GetCenter() + Vector3.Back * (bounds.Size.Z / 2 + 8));
        surface.QueueRedraw();
    }

    private Vector3 ScreenDelta(Vector2 delta) =>
        camera.Basis * new Vector3(delta.X, -delta.Y, 0) * (camera.Size / surface.Size.Y);

    private void Zoom(float factor)
    {
        if (fittedSize <= 0) return;
        camera.Size = Mathf.Clamp(camera.Size * factor, fittedSize / 8, fittedSize * 3);
        surface.QueueRedraw();
    }

    private string? Pick(Vector2 pixel)
    {
        var origin = camera.ProjectRayOrigin(pixel);
        var end = origin + camera.ProjectRayNormal(pixel) * camera.Far;
        string? best = null;
        float distance = float.MaxValue;
        foreach (var (id, body) in bodies)
        {
            var local = body.Transform.AffineInverse();
            // A profile box can include the space between rotor arms or above the bed.
            var begin = local * origin;
            var finish = local * end;
            if (!body.GetAabb().IntersectsSegment(begin, finish)) continue;
            using var hit = body.Mesh.GenerateTriangleMesh().IntersectSegment(begin, finish);
            if (hit.Count == 0) continue;
            float depth = origin.DistanceSquaredTo(body.Transform * hit["position"].AsVector3());
            if (depth < distance) (best, distance) = (id, depth);
        }
        return best;
    }
}
