using Godot;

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
        hint.Text = message ?? layer switch
        {
            Service.Mount when fitting => "Примерка   ·   Заполненные точки заняты, свободные отмечены кольцом.",
            Service.Mount => "Заполненные точки заняты. Перетащите модуль к свободной точке.",
            Service.Power => "Питание  •  от источника к потребителю",
            Service.Data => "Данные  •  от отправителя к получателю",
            Service.Control => "Управление  •  от контроллера к устройству",
            _ when fitting => "Примерка   ·   ПКМ — сдвиг   ·   Колесо — масштаб",
            _ => "ЛКМ — перенос   ·   ПКМ — сдвиг   ·   Колесо — масштаб"
        };
        hint.TooltipText = hint.Text;
        hint.AddThemeColorOverride("font_color", error ? Red : Ink);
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
        if (e is InputEventMouseMotion motion)
        {
            LabelCursor(motion.Position);
            if (pressed != null && (motion.ButtonMask & MouseButtonMask.Left) != 0)
            {
                if (targets != null || start.DistanceTo(motion.Position) > 5)
                    Preview(motion.Position);
            }
            else if ((motion.ButtonMask & (MouseButtonMask.Right | MouseButtonMask.Middle)) != 0)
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
        if (slot == null) Status("Знак «+» означает доступное крепление. Наведите на «−», чтобы узнать причину отказа.");
        else if (slot.Preview == null) Status(slot.Reason, true);
        else Status($"Установить на «{slot.Name}»");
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
                    Link(bodies[part.Id], camera.UnprojectPosition(bodies[child.Id].Position), Teal);
                Dot(pixel, Teal, occupants.Length >= port.Slots, 6);
            }
        }
        else if (layer != null)
        {
            Color color = new(layer == Service.Power ? "b5690b" : layer == Service.Data ? "0068aa" : "75439f");
            foreach (var c in design.Connections)
                if (c.Service == layer) Link(bodies[c.From], camera.UnprojectPosition(bodies[c.To].Position), color);
        }
        else DrawCables();
        if (targets == null) DrawLabels();
        LabelCursor(surface.GetLocalMousePosition());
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
        if (!bodies.ContainsKey(selected) || surface.Size.X < 180 || surface.Size.Y < 96) return;
        var visible = new Rect2(Vector2.Zero, surface.Size);
        Vector2 Target(string id)
        {
            var body = bodies[id];
            return camera.UnprojectPosition(body.Transform * body.GetAabb().GetCenter());
        }
        void Tag(string id, bool primary, bool left)
        {
            var point = Target(id);
            if (!visible.HasPoint(point)) return;
            var text = WorkshopNames.Part(design, id);
            if (primary) text += $" · {design.Get(id).Profile.MassKg:0.##} кг";
            const int fontSize = 13;
            var font = primary ? AtlasUi.Bold : AtlasUi.Body;
            var length = font.GetStringSize(text, fontSize: fontSize).X + 20;
            float width = Math.Min(length, surface.Size.X * (primary ? .69f : .43f));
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
            Dot(point, stroke, true, primary ? 4 : 3);
            surface.DrawRect(box, fill);
            surface.DrawRect(box, stroke, false, 1);
            surface.DrawString(font, box.Position + new Vector2(7, 18), text, HorizontalAlignment.Center,
                width - 14, fontSize, primary && !fitting ? AtlasUi.White : Ink);
        }

        if (layer == null)
        {
            var labels = design.Parts
                .Where(p => p.Id != selected && p.Profile.Kind is PartKind.Camera or PartKind.Battery)
                .Select(p => p.Id)
                .Where(id => visible.HasPoint(Target(id)))
                .OrderBy(id => Target(id).X)
                .ToArray();
            if (labels.Length > 0)
                Tag(labels[0], false, labels.Length > 1 || Target(labels[0]).X < surface.Size.X / 2);
            if (labels.Length > 1)
                Tag(labels[^1], false, false);
        }
        Tag(selected, true, Target(selected).X < surface.Size.X / 2);
    }

    private void Dot(Vector2 at, Color color, bool solid, float radius)
    {
        surface.DrawCircle(at, radius + 2, Colors.White, true, -1, true);
        surface.DrawCircle(at, radius, color, solid, solid ? -1 : 2, true);
    }

    private void Link(Node3D from, Vector2 end, Color color)
    {
        Vector2 begin = camera.UnprojectPosition(from.Position);
        Vector2 dir = begin.DirectionTo(end);
        Vector2 tip = end - dir * 7;
        Vector2 side = dir.Orthogonal() * 5;
        surface.DrawLine(begin, end, Colors.White, 5, true);
        surface.DrawLine(begin, end, color, 2, true);
        if (begin.DistanceTo(end) > 24)
            surface.DrawColoredPolygon([tip, tip - dir * 10 + side, tip - dir * 10 - side], color);
        Dot(begin, color, true, 4);
        Dot(end, color, true, 4);
    }
}
