using Godot;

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
    private readonly TextureRect surface = new()
    {
        Name = "Projection", ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
        SizeFlagsVertical = SizeFlags.ExpandFill, ClipContents = true, MouseFilter = MouseFilterEnum.Stop
    };
    private readonly Label angle = Caption(), hint = Caption();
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
        var tools = new HBoxContainer();
        AddChild(tools);
        Tool(tools, "‹", () => Turn(-1));
        tools.AddChild(angle);
        Tool(tools, "›", () => Turn(1));
        Tool(tools, "−", () => Zoom(1.25f));
        Tool(tools, "+", () => Zoom(.8f));
        Tool(tools, "Вписать", Fit);
        AddChild(surface);
        surface.AddChild(world);
        world.AddChild(camera);
        surface.Texture = world.GetTexture();
        surface.Resized += Resize;
        surface.GuiInput += InputOnView;
        surface.Draw += DrawOverlay;
        LightStudio();

        var layers = new HBoxContainer();
        AddChild(layers);
        var group = new ButtonGroup();
        foreach (var (name, service) in new (string, Service?)[]
            { ("Сборка", null), ("Крепления", Service.Mount), ("Питание", Service.Power),
              ("Данные", Service.Data), ("Управление", Service.Control) })
        {
            var button = Tool(layers, name, () => ShowLayer(service));
            tabs.Add((button, service));
            button.SizeFlagsHorizontal = SizeFlags.ExpandFill;
            button.ToggleMode = true;
            button.ButtonGroup = group;
            button.ButtonPressed = service == layer;
        }
        hint.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        hint.CustomMinimumSize = new(0, 40);
        hint.MaxLinesVisible = 2;
        AddChild(hint);
        Turn(0);
        if (draft != null) { Rebuild(); Fit(); Status(); }
    }

    public void ShowLayer(Service? service)
    {
        if (layer == service) return;
        layer = service;
        foreach (var tab in tabs)
            if (tab.Layer == layer) tab.Button.ButtonPressed = true;
        Status();
        surface.QueueRedraw();
        LayerChanged?.Invoke(layer);
    }

    private static Label Caption()
    {
        var label = new Label { HorizontalAlignment = HorizontalAlignment.Center, SizeFlagsHorizontal = SizeFlags.ExpandFill };
        label.AddThemeFontOverride("font", AtlasUi.Body);
        label.AddThemeColorOverride("font_color", Ink);
        label.AddThemeFontSizeOverride("font_size", 13);
        return label;
    }

    private static Button Tool(HBoxContainer row, string text, Action action)
    {
        var button = new Button { Text = text, CustomMinimumSize = new(32, 31) };
        button.AddThemeFontOverride("font", AtlasUi.Bold);
        button.AddThemeFontSizeOverride("font_size", text.Length == 1 ? 20 : 13);
        button.AddThemeColorOverride("font_focus_color", Ink);
        foreach (var state in new[] { "normal", "hover", "pressed", "hover_pressed" })
        {
            bool active = state.Contains("pressed");
            var style = new StyleBoxFlat
            {
                BgColor = active ? AtlasUi.Deep : state == "hover" ? new Color("dce8d9") : AtlasUi.Pale,
                ContentMarginLeft = 6, ContentMarginRight = 6
            };
            style.SetCornerRadiusAll(4);
            button.AddThemeStyleboxOverride(state, style);
            button.AddThemeColorOverride(state == "normal" ? "font_color" : $"font_{state}_color",
                active ? Colors.White : Ink);
        }
        button.Pressed += action;
        row.AddChild(button);
        return button;
    }

    private void LightStudio()
    {
        camera.Environment = new Godot.Environment
        {
            AmbientLightSource = Godot.Environment.AmbientSource.Color,
            AmbientLightColor = new Color("ecf5ef"), AmbientLightEnergy = .53f
        };
        world.AddChild(new DirectionalLight3D
        {
            RotationDegrees = new(-55, -28, 0), LightEnergy = .54f, LightColor = new Color("fff6e3"),
            ShadowEnabled = true, ShadowOpacity = .63f, DirectionalShadowMaxDistance = 50
        });
        world.AddChild(new MeshInstance3D
        {
            Mesh = new PlaneMesh { Size = new(1000, 1000) },
            Position = new(0, -.005f, 0),
            MaterialOverride = new ShaderMaterial { Shader = new Shader { Code = """
                shader_type spatial;
                render_mode specular_disabled;
                varying vec2 pos;
                void vertex() { pos = VERTEX.xz; }
                float grid(vec2 p) {
                    vec2 step_size = fwidth(p);
                    vec2 cell = abs(fract(p - .5) - .5) / step_size;
                    return (1.0 - smoothstep(.0, .9, min(cell.x, cell.y))) * (1.0 - smoothstep(.07, .2, step_size.x));
                }
                void fragment() {
                    ALBEDO = vec3(.761, .783, .692) - .069 * grid(pos) - .034 * grid(pos * 4.);
                }
                """ } }
        });
    }

    public void Present(Build build, string selectedId, bool fit = false, bool preview = false)
    {
        bool changed = draft != build;
        if (preview && pressed != null) EndDrag();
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
            material.EmissionEnergyMultiplier = fitting ? .56f : .18f;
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
        fittedSize = Mathf.Max(bounds.Size.Y * surface.Size.Y / Math.Max(1, surface.Size.Y - 72),
            1.09f * bounds.Size.X * surface.Size.Y / surface.Size.X);
        camera.Size = fittedSize;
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
