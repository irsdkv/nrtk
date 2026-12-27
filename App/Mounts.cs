using Godot;

namespace Nrtk;

public partial class AssemblyView
{
    private sealed record Slot(string Name, Vector2 Pixel, AssemblyDesign? Preview, string Reason);
    private Slot[]? targets;
    private Part? pressed;
    private Vector2 start;
    private readonly Dictionary<Node3D, Transform3D> moving = [];

    private void Status(string? message = null, bool error = false)
    {
        hint.Text = message ?? layer switch
        {
            Service.Mount => "Заполненные точки заняты. Перетащите модуль к свободной точке.",
            Service.Power => "Питание  •  от источника к потребителю",
            Service.Data => "Данные  •  от отправителя к получателю",
            Service.Control => "Управление  •  от контроллера к устройству",
            _ => "ЛКМ — перенос   ·   ПКМ — сдвиг   ·   Колесо — масштаб"
        };
        hint.TooltipText = hint.Text;
        hint.AddThemeColorOverride("font_color", error ? Red : Ink);
    }

    private void InputOnView(InputEvent e)
    {
        if (e is InputEventMouseMotion motion)
        {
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
            if (!mouse.Pressed)
            {
                if (targets != null) Drop(mouse.Position);
                else EndDrag();
            }
            else if (Pick(mouse.Position) is string id)
            {
                Selected?.Invoke(id);
                if (id != selected) return;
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
            string name = $"{WorkshopNames.Part(design, parent.Id)} / {WorkshopNames.Mount(port.Id)}";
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

    private void Preview(Vector2 pixel)
    {
        var part = pressed!;
        if (targets == null)
        {
            targets = Choices(part).ToArray();
            CaptureBranch(part.Id);
            bodies[part.Id].GetNodeOrNull<Node3D>("Support")?.Hide();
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
        if (pressed != null) bodies[pressed.Id].GetNodeOrNull<Node3D>("Support")?.Show();
        moving.Clear();
        targets = null;
        pressed = null;
        surface.QueueRedraw();
    }

    private void DrawOverlay()
    {
        if (design == null) return;
        if (bodies.TryGetValue(selected, out var body))
        {
            var pixels = Corners(body).Select(camera.UnprojectPosition);
            var box = new Rect2(pixels.First(), Vector2.Zero);
            foreach (var point in pixels) box = box.Expand(point);
            box = box.Grow(5);
            foreach (int x in new[] { -1, 1 })
            foreach (int y in new[] { -1, 1 })
            {
                Vector2 corner = box.GetCenter() + box.Size * new Vector2(x, y) / 2;
                Vector2[] mark = [corner - new Vector2(10 * x, 0), corner, corner - new Vector2(0, 10 * y)];
                surface.DrawPolyline(mark, Colors.White, 4, true);
                surface.DrawPolyline(mark, Teal, 2, true);
            }
        }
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
