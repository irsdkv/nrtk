using Godot;

namespace Nrtk;

internal sealed partial class MapSprite
{
    private sealed record MapLayer(string Anchor, bool Joint, HashSet<string> Parts, MapSprite? Sprite);
    private MapDrawing? shapeDrawing;
    private MapSprite? mapHull;
    private MapLayer[] mapLayers = [];

    private static MapPart Part(MapDrawing drawing, string id)
    {
        foreach (var part in drawing.Parts) if (part.Id == id) return part;
        throw new ArgumentException($"Нет части «{id}».");
    }

    private static bool Directional(MapPart part) => part.Installed &&
        (part.PayloadKinds & (MapPayloadKind.Point | MapPayloadKind.Area)) != 0 &&
        (part.PayloadKinds & (MapPayloadKind.SingleUse | MapPayloadKind.Drop | MapPayloadKind.Clearance |
            MapPayloadKind.Light | MapPayloadKind.Obscurant)) == 0;

    private static Transform3 FrameAt(MapLayer layer, MapDrawing drawing)
    {
        var part = Part(drawing, layer.Anchor);
        return layer.Joint ? part.Pose.Then(new(0, 0, 0, part.JointOffset)) : part.Pose;
    }

    private void CreateLayers(MapDrawing drawing)
    {
        shapeDrawing = drawing;
        var anchors = new Dictionary<string, bool>();
        bool mobile = !drawing.Hover && !drawing.Wing && drawing.Parts.Any(p => p.Kind == PartKind.Drive && p.Installed);
        foreach (var payload in drawing.Parts.Where(Directional))
        {
            bool joint = false;
            for (var node = payload; node.Parent is { } parent;)
            {
                node = Part(drawing, parent);
                if (node.JointAxis != JointAxis.Yaw || !node.Installed) continue;
                anchors[node.Id] = true;
                joint = true;
            }
            // Keep the weapon's own branch separate. A shooter may know its
            // discharge without receiving the parent joint's actual state.
            if ((joint || mobile) && payload.Parent != null) anchors[payload.Id] = false;
        }
        if (anchors.Count == 0) return;
        var model = new SkinModel(drawing);
        var barrels = drawing.Parts.Where(p => Directional(p) && p.Kind == PartKind.Payload &&
            p.PayloadKinds == MapPayloadKind.Point && !model.Flying && !model.Light &&
            model.Appearance?.Kit is not (KitKind.Area or KitKind.Engineer or KitKind.Drop))
            .Select(p => p.Id).ToHashSet();
        var groups = anchors.ToDictionary(a => a.Key, _ => new HashSet<string>());
        var fixedParts = new HashSet<string>();
        foreach (var part in drawing.Parts)
        {
            if (!model.Body(part.Id)) continue;
            string? group = null;
            for (var node = part;;)
            {
                if (anchors.TryGetValue(node.Id, out bool joint) && (!joint || node.Id != part.Id))
                { group = node.Id; break; }
                if (node.Parent is not { } parent) break;
                node = Part(drawing, parent);
            }
            if (group == null) fixedParts.Add(part.Id);
            else groups[group].Add(part.Id);
        }
        using (var frame = Render(model, fixedParts)) mapHull = new(frame);
        var layers = new List<MapLayer>();
        foreach (var (id, joint) in anchors)
        {
            var descriptor = new MapLayer(id, joint, groups[id], null);
            // An empty joint still identifies motion for shape reuse, but has
            // no pixels of its own. Other equipment stays in its existing group.
            if (groups[id].Count == 0) { layers.Add(descriptor); continue; }
            using var frame = Render(model, groups[id], PartSkin.Pose(FrameAt(descriptor, drawing)).AffineInverse(), barrels);
            layers.Add(descriptor with { Sprite = new(frame) });
        }
        mapLayers = [.. layers];
    }

    // The shape is reusable while mounted parts turn. Compare each moving branch
    // in its own local frame; a different installation/size/finish still rebuilds it.
    public bool MatchesGeometry(MapDrawing drawing)
    {
        var a = shapeDrawing;
        if (a == null || a.Id != drawing.Id || a.Version != drawing.Version || a.Appearance != drawing.Appearance ||
            a.Hover != drawing.Hover || a.Wing != drawing.Wing || a.Light != drawing.Light || a.Slots != drawing.Slots ||
            a.PayloadKinds != drawing.PayloadKinds || !a.Channels.SequenceEqual(drawing.Channels) ||
            !a.RemoteParts.SequenceEqual(drawing.RemoteParts) || a.Parts.Length != drawing.Parts.Length) return false;
        for (int i = 0; i < a.Parts.Length; i++)
        {
            var p = a.Parts[i]; var q = drawing.Parts[i];
            if (p.Id != q.Id || p.Name != q.Name || p.Kind != q.Kind || p.LengthM != q.LengthM ||
                p.WidthM != q.WidthM || p.HeightM != q.HeightM || p.Skin != q.Skin ||
                !p.Functions.SequenceEqual(q.Functions) || p.Suppression != q.Suppression ||
                p.Parent != q.Parent || p.Mount != q.Mount || p.Cargo != q.Cargo || p.Installed != q.Installed ||
                p.Towed != q.Towed || p.MountAt != q.MountAt || p.SideDeck != q.SideDeck ||
                p.JointAxis != q.JointAxis || p.PayloadKinds != q.PayloadKinds || p.LaunchCradle != q.LaunchCradle) return false;
            MapLayer? branch = null;
            bool turningJoint = false;
            foreach (var layer in mapLayers)
            {
                if (layer.Parts.Contains(p.Id)) branch = layer;
                if (layer.Joint && layer.Anchor == p.Id) turningJoint = true;
            }
            if (!turningJoint && p.JointOffset != q.JointOffset) return false;
            if (branch == null) { if (p.Pose != q.Pose) return false; }
            else if (!Close(Relative(p.Pose, FrameAt(branch, a)), Relative(q.Pose, FrameAt(branch, drawing)))) return false;
        }
        return true;
    }

    private static Transform3 Relative(Transform3 pose, Transform3 frame)
    {
        var (s, c) = Math.SinCos(frame.Yaw);
        double x = pose.X - frame.X, y = pose.Y - frame.Y;
        return new(c * x + s * y, -s * x + c * y, pose.Z - frame.Z, pose.Yaw - frame.Yaw);
    }

    private static bool Close(Transform3 a, Transform3 b) => Math.Abs(a.X - b.X) < 1e-9 &&
        Math.Abs(a.Y - b.Y) < 1e-9 && Math.Abs(a.Z - b.Z) < 1e-9 && Math.Abs(a.Yaw - b.Yaw) < 1e-9;

    private static Transform3 LayerPose(MapLayer layer, MapDrawing drawing, ReadOnlySpan<MechanismStatus> mechanisms)
    {
        var frame = FrameAt(layer, drawing);
        var node = Part(drawing, layer.Anchor);
        string? first = layer.Joint ? node.Id : node.Parent;
        return first == null ? frame : MapJointPose.Adjust(drawing, frame, first, mechanisms);
    }

    private static bool KnownYaw(MapDrawing drawing, string part, ReadOnlySpan<MechanismStatus> mechanisms,
        bool currentGeometry)
    {
        for (var node = Part(drawing, part); node.Parent is { } parent;)
        {
            node = Part(drawing, parent);
            if (node.JointAxis != JointAxis.Yaw) continue;
            if (currentGeometry) return true;
            foreach (var state in mechanisms)
                if (state.Part == node.Id && state.Joint?.Axis == JointAxis.Yaw) return true;
        }
        return false;
    }

    private static (Vector2 At, double Heading) Placement(MapLayer layer, MapDrawing drawing,
        ReadOnlySpan<MechanismStatus> mechanisms, IReadOnlyDictionary<string, double>? bearings,
        Vector2 at, double heading, float scale, bool currentGeometry)
    {
        var pose = LayerPose(layer, drawing, mechanisms);
        var position = at + new Vector2((float)pose.X, (float)pose.Y).Rotated((float)heading) * scale;
        double turn = heading + pose.Yaw;
        // Actual current geometry or a delivered relevant yaw wins. An initial
        // model alone supplies no mechanical state and cannot suppress a real shot.
        if (!layer.Joint && bearings != null && bearings.TryGetValue(layer.Anchor, out double shot) &&
            !KnownYaw(drawing, layer.Anchor, mechanisms, currentGeometry)) turn = shot;
        return (position, turn);
    }

    public Rect2 DrawMounted(Control canvas, Vector2 at, double heading, float scale, MapDrawing drawing,
        ReadOnlySpan<MechanismStatus> mechanisms, IReadOnlyDictionary<string, double>? bearings, bool currentGeometry,
        float opacity = 1)
    {
        if (mapHull == null) return Draw(canvas, at, heading, scale, opacity);
        var bounds = mapHull.Draw(canvas, at, heading, scale, opacity);
        foreach (var layer in mapLayers)
        {
            if (layer.Sprite == null) continue;
            var pose = Placement(layer, drawing, mechanisms, bearings, at, heading, scale, currentGeometry);
            bounds = bounds.Merge(layer.Sprite.Draw(canvas, pose.At, pose.Heading, scale, opacity));
        }
        return bounds;
    }

    public bool HitMounted(Vector2 cursor, Vector2 at, double heading, float scale, MapDrawing drawing,
        ReadOnlySpan<MechanismStatus> mechanisms, IReadOnlyDictionary<string, double>? bearings, bool currentGeometry)
    {
        if (mapHull == null) return Hit(cursor, at, heading, scale);
        if (mapHull.Hit(cursor, at, heading, scale)) return true;
        foreach (var layer in mapLayers)
        {
            if (layer.Sprite == null) continue;
            var pose = Placement(layer, drawing, mechanisms, bearings, at, heading, scale, currentGeometry);
            if (layer.Sprite.Hit(cursor, pose.At, pose.Heading, scale)) return true;
        }
        return false;
    }
}
