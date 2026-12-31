using Godot;

namespace Nrtk;

// Fixed screen-space parts and severity marks, never a direction or a model footprint.
internal static class MapFaultGlyph
{
    internal static readonly Vector2 Size = new(16, 14);
    internal const float Scale = .85f;

    internal static IEnumerable<Vector2[]> Strokes(VitalsBadge badge)
    {
        if (badge.Part == VitalsPart.Vehicle)
        {
            yield return [new(-6,-4),new(6,-4),new(6,4),new(-6,4),new(-6,-4)];
            yield return [new(-7,-2),new(-7,2)];
            yield return [new(7,-2),new(7,2)];
            yield return [new(-4,-3),new(4,3)];
            yield return [new(-4,3),new(4,-3)];
            yield break;
        }
        switch (badge.Part)
        {
            case VitalsPart.Drive:
                yield return [new(-2,-5),new(1,-4),new(2,-1),new(1,2),new(-2,3),new(-5,2),new(-6,-1),new(-5,-4),new(-2,-5)];
                yield return [new(-5,-1),new(1,-1)];
                yield return [new(-2,-4),new(-2,2)];
                break;
            case VitalsPart.Gun when badge.Kind == VitalsFaultKind.Damaged:
                // A single connected turret/barrel stays readable at native map size.
                yield return [new(-6,3),new(-6,-2),new(-2,-2),new(-2,-3),new(2,-5),new(4,-4),
                    new(4,-3),new(-1,0),new(-1,3),new(-6,3),new(-6,1),new(-2,1)];
                break;
            case VitalsPart.Gun:
                yield return [new(-6,3),new(-6,-1),new(-2,-1),new(-2,3),new(-6,3)];
                if (badge.Kind == VitalsFaultKind.Destroyed)
                {
                    yield return [new(-2,-1),new(0,-3)];
                    yield return [new(2,-4),new(4,-5),new(5,-3),new(3,-2)];
                }
                else yield return [new(-2,-1),new(4,-5),new(5,-3),new(-2,1)];
                break;
            case VitalsPart.Hull:
                if (badge.Kind is VitalsFaultKind.Damaged or VitalsFaultKind.Destroyed)
                {
                    yield return [new(-6,-4),new(-2,-4),new(-3,-1),new(-1,1),new(-3,4),new(-6,4),new(-6,-4)];
                    yield return [new(0,-4),new(2,-4),new(2,4),new(-1,4)];
                }
                else yield return [new(-6,-4),new(2,-4),new(2,4),new(-6,4),new(-6,-4)];
                break;
            case VitalsPart.Module:
                yield return [new(-6,-3),new(1,-3),new(1,3),new(-6,3),new(-6,-3)];
                yield return [new(-4,-5),new(-1,-5),new(-1,-3)];
                break;
            default:
                yield return [new(-6,-3),new(0,-3),new(0,3),new(-6,3),new(-6,-3)];
                yield return [new(-3,-5),new(-3,-3)];
                yield return [new(-3,3),new(-3,5)];
                break;
        }
        switch (badge.Kind)
        {
            case VitalsFaultKind.Destroyed:
                yield return [new(-6,5),new(5,-5)];
                break;
            case VitalsFaultKind.Damaged:
                yield return [new(5,-1),new(5,2)];
                yield return [new(5,4),new(5,4.4f)];
                break;
            case VitalsFaultKind.Temporary:
                yield return [new(4,0),new(6,1),new(7,3),new(6,5),new(4,6),new(2,5),new(1,3),new(2,1),new(4,0)];
                yield return [new(4,1),new(4,3),new(6,3)];
                break;
            default:
                yield return [new(3,0),new(3,-1),new(6,-1),new(7,1),new(5,3)];
                yield return [new(5,5),new(5,5.4f)];
                break;
        }
    }

    internal static void Draw(Control canvas, Vector2 at, VitalsBadge badge, Color tint)
    {
        Color halo = badge.Kind is VitalsFaultKind.Temporary or VitalsFaultKind.Unavailable
            ? new Color(AtlasUi.Ink, .94f) : new Color(AtlasUi.White, .94f);
        foreach (var path in Strokes(badge))
        {
            var points = path.Select(p => p * Scale + at).ToArray();
            canvas.DrawPolyline(points, halo, 3.6f, true);
            canvas.DrawPolyline(points, tint, 1.8f, true);
        }
    }
}
