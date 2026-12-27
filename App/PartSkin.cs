using Godot;

namespace Nrtk;

// Pick the profile box. Neither decorative details nor supports add interaction volume.
internal static class PartSkin
{
    public static Node3D Create(PartProfile profile)
    {
        var body = new Node3D();
        var paint = Finish(Color.FromString(profile.Skin, new Color("608494")));
        var dark = Finish(new Color("283437"));
        var trim = Finish(new Color("b4c4bf"), 0.35f);
        var rubber = Finish(new Color("172325"));
        var amber = Finish(new Color("ffad36"));
        var glass = Finish(new Color("45d9d6"), 0.25f);

        void Box(Material material, float x, float y, float z, float length, float height, float width)
            => body.AddChild(new MeshInstance3D
            {
                Mesh = new BoxMesh { Size = new(length, height, width), Material = material },
                Position = new(x, y, z)
            });

        // Cylinder axis defaults to Y. Use the scaled dimensions to keep wheels and lenses round.
        void Drum(Material material, Vector3 center, float diameter, float height, Vector3 axis = default)
        {
            float radius = diameter / 2;
            var drum = new MeshInstance3D
            {
                Mesh = new CylinderMesh
                {
                    TopRadius = radius, BottomRadius = radius,
                    Height = height, RadialSegments = 20, Rings = 0, Material = material
                },
                Position = center
            };
            if (axis == Vector3.Back)
            {
                drum.RotationDegrees = new(90, 0, 0);
                drum.Scale = new((float)Math.Min(.2, profile.HeightM / profile.LengthM), 1, 1);
            }
            else if (axis == Vector3.Right)
            {
                drum.RotationDegrees = new(0, 0, 90);
                drum.Scale = new(1, 1, (float)Math.Min(1, profile.HeightM / profile.WidthM));
            }
            body.AddChild(drum);
        }

        void Case()
        {
            Box(dark, 0, -.42f, 0, .94f, .16f, .94f);
            Box(paint, 0, -.03f, 0, .98f, .66f, .98f);
            Box(dark, 0, .32f, 0, .95f, .04f, .95f);
            Box(paint, 0, .4f, 0, 1, .12f, 1);
        }

        int[] sides = [-1, 1];
        switch (profile.Kind)
        {
            case PartKind.Platform:
                Box(dark, 0, -.34f, 0, .93f, .32f, .92f);
                Box(paint, 0, .08f, 0, .96f, .58f, .98f);
                Box(dark, 0, .4f, 0, .94f, .06f, .92f);
                Box(paint, 0, .46f, 0, .98f, .08f, 1);
                foreach (int side in sides)
                {
                    Box(dark, 0, -.2f, side * .48f, 1, .15f, .04f);
                    Box(dark, .484f, .06f, side * .32f, .032f, .36f, .2f);
                    Box(trim, .5f, .06f, side * .32f, .004f, .23f, .16f);
                    Box(amber, .5f, .06f, side * .43f, .005f, .23f, .04f);
                    for (int i = -2; i <= 2; i++)
                        Box(trim, i * .2f, .08f, side * .49f, .015f, .12f, .015f);
                }
                for (int i = -3; i <= 3; i++)
                    Box(dark, .482f, .07f, i * .041f, .01f, .32f, .025f);
                break;
            case PartKind.Drive:
                Box(paint, 0, .07f, 0, .85f, .8f, .66f);
                foreach (int side in sides)
                {
                    Box(rubber, 0, 0, side * .39f, .8f, .96f, .18f);
                    for (int i = -2; i <= 2; i++)
                    {
                        Drum(rubber, new(i * .2f, 0, side * .39f), .97f, .2f, Vector3.Back);
                        Drum(paint, new(i * .2f, 0, side * .49f), .69f, .02f, Vector3.Back);
                        Drum(dark, new(i * .2f, 0, side * .5f), .44f, .01f, Vector3.Back);
                        Drum(trim, new(i * .2f, 0, side * .51f), .19f, .02f, Vector3.Back);
                    }
                    for (int i = -7; i <= 7; i++)
                        Box(dark, i * .057f, -.44f, side * .39f, .036f, .12f, .22f);
                }
                break;
            case PartKind.Camera:
                Drum(dark, new(0, -.42f, 0), .83f, .16f);
                Box(trim, 0, -.25f, 0, .44f, .28f, .53f);
                Box(paint, -.1f, .13f, 0, .78f, .74f, 1);
                Drum(dark, new(.35f, .13f, 0), .68f, .17f, Vector3.Right);
                Drum(trim, new(.44f, .13f, 0), .54f, .06f, Vector3.Right);
                Drum(glass, new(.48f, .13f, 0), .41f, .04f, Vector3.Right);
                break;
            case PartKind.Radio:
                Box(paint, 0, -.32f, 0, .98f, .36f, .98f);
                foreach (int side in sides)
                {
                    Drum(dark, new(0, -.08f, side * .28f), .24f, .12f);
                    Drum(trim, new(0, .24f, side * .28f), .08f, .52f);
                }
                break;
            case PartKind.Payload:
                Drum(dark, new(0, -.39f, 0), .93f, .22f);
                Drum(trim, new(0, -.24f, 0), .78f, .09f);
                Box(paint, -.18f, .12f, 0, .64f, .64f, .86f);
                Box(paint, -.18f, .46f, 0, .6f, .08f, .8f);
                for (int i = -2; i <= 2; i++)
                    Box(dark, -.34f + i * .042f, .5f, .1f, .018f, .01f, .43f);
                Box(trim, -.04f, .5f, -.2f, .18f, .01f, .23f);
                Box(dark, -.18f, .36f, 0, .67f, .06f, .87f);
                Box(dark, .28f, .1f, 0, .35f, .38f, .42f);
                Box(amber, .47f, .1f, 0, .06f, .42f, .46f);
                Box(rubber, .5f, .1f, 0, .01f, .24f, .31f);
                break;
            case PartKind.Joint:
            case PartKind.Winch:
                Drum(dark, new(0, -.4f, 0), 1, .2f);
                Drum(paint, new(0, 0, 0), .75f, .6f);
                Drum(trim, new(0, .4f, 0), .92f, .2f);
                break;
            default:
                Case();
                if (profile.Kind is PartKind.Battery or PartKind.Cargo)
                {
                    foreach (int side in sides)
                        Box(dark, side * .3f, 0, 0, .09f, .98f, 1);
                    Box(amber, 0, .47f, 0, .26f, .04f, .35f);
                }
                else
                {
                    for (int i = -2; i <= 2; i++)
                        Box(dark, i * .11f, .47f, .06f, .054f, .035f, .56f);
                    Box(glass, .38f, .47f, -.29f, .065f, .03f, .19f);
                    if (profile.Kind == PartKind.Generator)
                        foreach (int side in sides)
                        {
                            Box(amber, side * .37f, 0, 0, .085f, 1, 1);
                            for (int i = -2; i <= 2; i++)
                                Box(dark, 0, -.03f + i * .1f, side * .49f, .45f, .047f, .02f);
                        }
                }
                break;
        }
        return body;
    }

    // A support belongs to the incoming physical mount. Nested supports follow their load during a drag.
    public static void Attach(Node3D parent, PartKind parentKind, Node3D child, PartKind kind)
    {
        bool suspended = parentKind == PartKind.Winch;
        if (!suspended && kind is not (PartKind.Joint or PartKind.Winch)) return;

        var support = new Node3D { Name = "Support", Transform = child.Transform.AffineInverse() };
        child.AddChild(support);
        var steel = Finish(new Color("455553"), .25f);
        void Beam(Vector3 a, Vector3 b, float width, Material material)
        {
            var delta = b - a;
            if (delta.IsZeroApprox()) return;
            var up = Math.Abs(delta.Normalized().Y) > .99f ? Vector3.Forward : Vector3.Up;
            support.AddChild(new MeshInstance3D
            {
                Transform = new(Basis.LookingAt(delta, up), (a + b) / 2),
                Mesh = new BoxMesh { Size = new(width, width, delta.Length()), Material = material }
            });
        }

        if (suspended)
        {
            var pivot = parent.Position + Vector3.Up * parent.Scale.Y * .35f;
            var tip = new Vector3(child.Position.X, pivot.Y, child.Position.Z);
            Beam(pivot, tip, .085f, steel);
            Beam(tip, child.Position, .025f, Finish(new Color("1b2929")));
        }
        else
        {
            var basePoint = child.Position - Vector3.Up * child.Scale.Y * .4f;
            var local = parent.Transform.AffineInverse() * basePoint;
            var anchor = parent.Transform * local.Clamp(-Vector3.One * .45f, Vector3.One * .45f);
            Beam(anchor, basePoint, .115f, steel);
        }
    }

    private static StandardMaterial3D Finish(Color color, float metal = 0.05f) =>
        new() { AlbedoColor = color, Metallic = metal, Roughness = .67f };
}
