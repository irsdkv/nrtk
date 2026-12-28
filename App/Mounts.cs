using Godot;
using A = Nrtk.AtlasUi;

namespace Nrtk;

public partial class AssemblyView
{
    private sealed record Slot(string Name, Vector2 Pixel, AssemblyDesign? Preview, string Reason);
    private Slot[]? targets;
    private readonly Dictionary<string, Rect2> labelBounds = [];
    private Part? pressed;
    private Vector2 start;
    private readonly Dictionary<Node3D, Transform3D> moving = [];

    private void Status(string? message = null, bool error = false)
    {
        hint.OffsetLeft = targets == null ? 124 : 8;
        hint.OffsetRight = -hint.OffsetLeft;
        hint.Text = message ?? layer switch
        {
            Service.Mount => "Кольцо — есть место · точка — занято",
            Service.Power => Direction("Питание · источник → потребитель"),
            Service.Data => Direction("Данные · отправитель → получатель"),
            Service.Control => Direction("Команды · контроллер → устройство"),
            _ when fitting => "Примерка · колесо меняет масштаб",
            _ => "ЛКМ — перенос · ПКМ — сдвиг\nКолесо — масштаб"
        };
        hint.AddThemeColorOverride("font_color", error ? Red : Ink);
        surface.TooltipText = error && targets == null ? message : "";
    }

    private IEnumerable<Connection> LocalLines() => design.Connections.Where(c =>
        c.Service == layer && (c.From == selected || c.To == selected));

    private string Peer(Connection c) => c.From == selected ? c.To : c.From;

    // A short projected segment may not fit an arrowhead.
    private string Direction(string legend)
    {
        if (design == null) return legend;
        var lines = LocalLines().ToArray();
        if (lines.Length == 0) return "Нет связей с выбранным узлом";
        var first = lines[0];
        if (lines.Any(c => Peer(c) != Peer(first))) return legend;
        bool both = lines.Any(c => c.From != first.From);
        string arrow = both ? "↔" : "→";
        string text = $"{WorkshopNames.Part(design, first.From)} {arrow} {WorkshopNames.Part(design, first.To)}";
        if (A.Body.GetStringSize(text, fontSize: 13).X <= hint.Size.X) return text;
        if (both) return "Связь в обе стороны";
        return selected == first.From ? "От выбранного узла" : "К выбранному узлу";
    }

    private void CancelDrag()
    {
        if (pressed != null)
        {
            EndDrag();
            Status("Перенос отменён.");
        }
        surface.QueueRedraw();
    }

    private string? LabelAt(Vector2 pixel)
    {
        if (fitting || targets != null) return null;
        foreach (var (id, box) in labelBounds)
            if (box.HasPoint(pixel)) return id;
        return null;
    }

    private void LabelCursor(Vector2 pixel)
    {
        var id = LabelAt(pixel);
        surface.MouseDefaultCursorShape = id != null && id != selected ? CursorShape.PointingHand : CursorShape.Arrow;
    }

    private void InputOnView(InputEvent e)
    {
        if (e is InputEventKey { Pressed: true } key && surface.HasFocus())
        {
            if (key.Keycode == Key.Escape && pressed != null) CancelDrag();
            else
            {
                Vector2 direction = key.Keycode switch
                {
                    Key.Left => Vector2.Left, Key.Right => Vector2.Right,
                    Key.Up => Vector2.Up, Key.Down => Vector2.Down,
                    _ => Vector2.Zero
                };
                if (direction == Vector2.Zero || pressed != null) return;
                camera.Position -= ScreenDelta(direction * 24);
                surface.QueueRedraw();
            }
            surface.AcceptEvent();
            return;
        }
        if (e is InputEventMouseMotion motion)
        {
            LabelCursor(motion.Position);
            if (pressed != null && (motion.ButtonMask & MouseButtonMask.Left) != 0)
            {
                if (targets != null || start.DistanceTo(motion.Position) > 5)
                    Preview(motion.Position);
            }
            else if (pressed == null && (motion.ButtonMask & (MouseButtonMask.Right | MouseButtonMask.Middle)) != 0)
            {
                camera.Position -= ScreenDelta(motion.Relative);
                surface.QueueRedraw();
            }
            return;
        }

        if (e is not InputEventMouseButton mouse) return;
        if (mouse.ButtonIndex == MouseButton.Left)
        {
            if (fitting) return;
            if (!mouse.Pressed)
            {
                if (targets != null) Drop(mouse.Position);
                else EndDrag();
            }
            else if (LabelAt(mouse.Position) is string label)
            {
                // A caption selects the part, but only the mesh is a drag handle.
                if (label != selected) Selected?.Invoke(label);
            }
            else if (Pick(mouse.Position) is string id)
            {
                Selected?.Invoke(id);
                if (id != selected || fitting) return;
                Status();
                var part = design.Get(id);
                if (part.Profile.Kind != PartKind.Platform) pressed = part;
                start = mouse.Position;
            }
        }
        else if (mouse.Pressed && targets == null)
        {
            if (mouse.ButtonIndex == MouseButton.WheelUp) Zoom(.8f);
            if (mouse.ButtonIndex == MouseButton.WheelDown) Zoom(1.25f);
        }
    }

    private IEnumerable<(Part Parent, Port Port, Vector2 Pixel)> Mounts()
    {
        foreach (var part in design.Parts)
        {
            foreach (var port in part.Profile.Ports)
                if (port.Direction != PortDirection.In && port.Services.Contains(Service.Mount))
                    yield return (part, port, camera.UnprojectPosition(Pose(design.MountPose(part.Id, port.Id)).Origin));
        }
    }

    // The exact graph validated for the highlighted slot is the graph delivered on drop.
    private IEnumerable<Slot> Choices(Part part)
    {
        foreach (var (parent, port, pixel) in Mounts())
        {
            if (parent.Id == part.Id || (part.Parent == parent.Id && part.Mount == port.Id)) continue;
            AssemblyDesign? candidate = null;
            string reason = "";
            try { candidate = design.Move(part.Id, parent.Id, port.Id, default, part.Cargo); }
            catch (ArgumentException error) { reason = WorkshopNames.Reason(design, error.Message); }
            string name = $"{WorkshopNames.Part(design, parent.Id)} / {WorkshopNames.Mount(parent, port)}";
            yield return new(name, pixel, candidate, reason);
        }
    }

    private Slot? Nearest(Vector2 pixel) => targets!.Where(s => s.Pixel.DistanceTo(pixel) <= 17)
        .MinBy(s => s.Pixel.DistanceSquaredTo(pixel));

    private void CaptureBranch(string id)
    {
        var node = bodies[id];
        moving.Add(node, node.Transform);
        foreach (var part in design.Parts)
            if (part.Parent == id) CaptureBranch(part.Id);
    }

    // A loose item can snap onto a deck above ground during a drag.
    private void ShowMount(string id, bool visible)
    {
        if (bodies[id].GetNodeOrNull<Node3D>("Support") is { } support) support.Visible = visible;
        if (bodies[id].GetNodeOrNull<Node3D>("Footprint") is { } shadow) shadow.Visible = visible;
    }

    private void Preview(Vector2 pixel)
    {
        var part = pressed!;
        if (targets == null)
        {
            targets = Choices(part).ToArray();
            CaptureBranch(part.Id);
            ShowMount(part.Id, false);
        }
        var slot = Nearest(pixel);
        // Keep a free preview at its original height by sliding along the orthographic ray.
        var delta = ScreenDelta(pixel - start);
        delta -= camera.Basis.Z * (delta.Y / camera.Basis.Z.Y);
        var shift = slot?.Preview is { } candidate
            ? Pose(candidate.PoseOf(part.Id)) * Pose(design.PoseOf(part.Id)).Inverse()
            : new Transform3D(Basis.Identity, delta);
        foreach (var (node, original) in moving) node.Transform = shift * original;
        if (slot == null) Status("«+» — можно примерить. Наведите на «−», чтобы узнать причину отказа. Esc — отмена.");
        else if (slot.Preview == null) Status(slot.Reason, true);
        else Status($"Отпустите, чтобы примерить на «{slot.Name}»");
        surface.QueueRedraw();
    }

    private void Drop(Vector2 pixel)
    {
        var slot = new Rect2(Vector2.Zero, surface.Size).HasPoint(pixel) ? Nearest(pixel) : null;
        string id = pressed!.Id;
        EndDrag();
        if (slot?.Preview != null)
        {
            Moved?.Invoke(draft with { Design = slot.Preview }, id);
            if (design == slot.Preview) Status($"«{WorkshopNames.Part(design, id)}» → «{slot.Name}»");
        }
        else Status(slot?.Reason ?? "Перенос отменён.", slot != null);
    }

    private void EndDrag()
    {
        foreach (var (node, original) in moving) node.Transform = original;
        if (pressed != null) ShowMount(pressed.Id, true);
        moving.Clear();
        targets = null;
        pressed = null;
        surface.QueueRedraw();
    }

    private void DrawOverlay()
    {
        labelBounds.Clear();
        if (design == null) return;
        if (targets != null)
        {
            foreach (var slot in targets)
            {
                bool allowed = slot.Preview != null;
                Dot(slot.Pixel, allowed ? Teal : Red, true, allowed ? 9 : 6);
                surface.DrawLine(slot.Pixel - new Vector2(3, 0), slot.Pixel + new Vector2(3, 0), Colors.White, 2);
                if (allowed) surface.DrawLine(slot.Pixel - new Vector2(0, 3), slot.Pixel + new Vector2(0, 3), Colors.White, 2);
            }
        }
        else if (layer == Service.Mount)
        {
            foreach (var (part, port, pixel) in Mounts())
            {
                var occupants = design.Parts.Where(p => p.Parent == part.Id && p.Mount == port.Id).ToArray();
                foreach (var child in occupants)
                    Link(Target(part.Id), Target(child.Id), Teal, part.Id == selected || child.Id == selected);
                Dot(pixel, Teal, occupants.Length >= port.Slots, 6);
            }
        }
        else if (layer != null) DrawConnections();
        else DrawCables();
        if (targets == null) DrawLabels();
        if (surface.HasFocus(true))
            surface.DrawRect(new Rect2(Vector2.One, surface.Size - Vector2.One * 2), new Color("ad5200"), false, 2);
        LabelCursor(surface.GetLocalMousePosition());
    }

    private Vector2 Target(string id)
    {
        var body = bodies[id];
        return camera.UnprojectPosition(body.Transform * body.GetAabb().GetCenter());
    }

    private void DrawConnections()
    {
        Color color = new(layer == Service.Power ? "a75100" : layer == Service.Data ? "0068aa" : "75439f");
        var edges = design.Connections.Where(c => c.Service == layer).Select(c => (c.From, c.To)).ToHashSet();
        // Each endpoint pair has one projected line. Preserve both arrowheads for return traffic.
        foreach (var (from, to) in edges.OrderBy(e => e.From == selected || e.To == selected))
        {
            bool both = edges.Contains((to, from));
            if (both && string.CompareOrdinal(from, to) > 0) continue;
            Link(Target(from), Target(to), color, from == selected || to == selected, both);
        }
    }

    // Show a physical line once, even when it carries both directions or several services.
    private void DrawCables()
    {
        var shown = new HashSet<(string, string)>();
        foreach (var c in design.Connections)
        {
            if (design.OnBoard(c.From) && design.OnBoard(c.To)) continue;
            if (!shown.Add(string.CompareOrdinal(c.From, c.To) < 0 ? (c.From, c.To) : (c.To, c.From))) continue;
            var a = bodies[c.From].Position;
            var b = bodies[c.To].Position;
            var mid = (a + b) / 2;
            mid.Y = 0;
            Vector2[] path = [camera.UnprojectPosition(a), camera.UnprojectPosition(mid), camera.UnprojectPosition(b)];
            surface.DrawPolyline(path, AtlasUi.White, 4, true);
            surface.DrawPolyline(path, Ink, 2, true);
        }
    }

    private void DrawLabels()
    {
        if (!bodies.ContainsKey(selected) || tools.Position.X < 60 || surface.Size.Y < 96) return;
        var visible = new Rect2(Vector2.Zero, surface.Size);
        void Tag(string id, bool primary, bool left)
        {
            var point = Target(id);
            if (!visible.HasPoint(point)) return;
            var text = WorkshopNames.Part(design, id);
            if (primary)
            {
                double mass = design.Get(id).Profile.MassKg;
                text += " · " + mass.ToString(mass is < .01 or >= 10000 ? "g3" : "0.##") + " кг";
            }
            const int fontSize = 13;
            var font = primary ? AtlasUi.Bold : AtlasUi.Body;
            var length = font.GetStringSize(text, fontSize: fontSize).X + 20;
            float width = Math.Min(length, primary ? tools.Position.X - 20 : 108);
            float x = left ? 12 : surface.Size.X - width - 12;
            float y = primary ? 9 : surface.Size.Y - 36;
            var box = new Rect2(x, y, width, 27);
            labelBounds[id] = box;
            var end = new Vector2(Mathf.Clamp(point.X, x + 8, x + width - 8), primary ? box.End.Y : y);
            var fill = primary ? fitting ? AtlasUi.Gold : AtlasUi.Deep : AtlasUi.White;
            var stroke = primary && fitting ? new Color("946320") : Teal;
            var elbow = new Vector2(end.X, Mathf.Lerp(end.Y, point.Y, .34f));
            Vector2[] line = [point, elbow, end];
            surface.DrawPolyline(line, AtlasUi.White, 3, true);
            surface.DrawPolyline(line, stroke, 1.5f, true);
            Dot(point, stroke, true, primary ? 5 : 3);
            surface.DrawRect(box, fill);
            surface.DrawRect(box, stroke, false, 1);
            using var lineText = new TextLine
            {
                Width = width - 14, Alignment = HorizontalAlignment.Center,
                TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis
            };
            lineText.AddString(text, font, fontSize);
            lineText.Draw(surface.GetCanvasItem(), box.Position + new Vector2(7, 5), primary && !fitting ? A.White : Ink);
        }

        var peers = layer == null
            ? design.Parts.Where(p => p.Profile.Kind is PartKind.Camera or PartKind.Battery).Select(p => p.Id)
            : LocalLines().Select(Peer).Distinct();
        var labels = peers.Where(id => id != selected && visible.HasPoint(Target(id))).OrderBy(id => Target(id).X).ToArray();
        if (labels.Length > 0)
            Tag(labels[0], false, labels.Length > 1 || Target(labels[0]).X < surface.Size.X / 2);
        if (labels.Length > 1)
            Tag(labels[^1], false, false);
        Tag(selected, true, true);
    }

    private void Dot(Vector2 at, Color color, bool solid, float radius)
    {
        surface.DrawCircle(at, radius + 2, Colors.White, true, -1, true);
        surface.DrawCircle(at, radius, color, solid, solid ? -1 : 2, true);
    }

    private void Link(Vector2 begin, Vector2 end, Color color, bool active, bool both = false)
    {
        var ink = active ? color : color.Lerp(A.Muted, .68f);
        surface.DrawLine(begin, end, A.White, active ? 6 : 3, true);
        surface.DrawLine(begin, end, ink, active ? 3 : 1.5f, true);
        if (layer != Service.Mount && begin.DistanceTo(end) > (both ? 36 : 20))
        {
            void Arrow(Vector2 a, Vector2 b)
            {
                Vector2 dir = a.DirectionTo(b);
                Vector2 tip = b - dir * 8;
                Vector2 side = dir.Orthogonal() * (active ? 6 : 4);
                Vector2 tail = tip - dir * (active ? 10 : 7);
                surface.DrawColoredPolygon([tip, tail + side, tail - side], ink);
            }
            Arrow(begin, end);
            if (both) Arrow(end, begin);
        }
        Dot(begin, ink, true, active ? 4 : 3);
        Dot(end, ink, true, active ? 4 : 3);
    }
}
