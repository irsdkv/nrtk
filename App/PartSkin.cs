using Godot;

namespace Nrtk;

// Pick the profile box. Neither decorative details nor supports add interaction volume.
internal static class PartSkin
{
    public static Node3D Create(Build build, Part part)
    {
        var profile = part.Profile;
        var drive = build.Design.Owner(FunctionKind.Drive);
        var flight = build.Flight;
        if (flight != null && (drive == null || !build.Design.Installed(drive.Id) || !build.Design.Installed(part.Id)))
            flight = null;
        var body = new Node3D();
        var paint = Finish(Color.FromString(profile.Skin, new Color("608494")));
        var dark = Finish(new Color("283437"));
        var trim = Finish(new Color("b4c4bf"), 0.35f);
        var rubber = Finish(new Color("172325"));
        var amber = Finish(new Color("ffad36"));
        var glass = Finish(new Color("45d9d6"), 0.25f);

        void Box(Material material, float x, float y, float z, float length, float height, float width, float yaw = 0)
            => body.AddChild(new MeshInstance3D
            {
                Mesh = new BoxMesh { Size = new(length, height, width), Material = material },
                Position = new(x, y, z), Rotation = new(0, yaw, 0)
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

        void Rotor(float x, float z)
        {
            // Use the shorter horizontal dimension to keep the guard circular.
            float sx = (float)Math.Min(1, profile.WidthM / profile.LengthM);
            float sz = (float)Math.Min(1, profile.LengthM / profile.WidthM);
            body.AddChild(new MeshInstance3D
            {
                Mesh = new TorusMesh { InnerRadius = .125f, OuterRadius = .142f, Rings = 32, RingSegments = 8, Material = dark },
                Position = new(x, .11f, z), Scale = new(sx, 4, sz)
            });
            Drum(dark, new(x, .01f, z), .09f, .46f);
            Box(dark, x, .11f, z, .021f * sx, .06f, .265f * sz);
            Box(amber, x, .25f, z, .26f * sx, .05f, .026f * sz);
            Box(rubber, x, .25f, z, .21f * sx, .06f, .028f * sz);
            Drum(trim, new(x, .295f, z), .057f, .12f);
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
            case PartKind.Platform when flight != null:
                bool wing = flight.Wing != null;
                float spine = wing ? .27f : .41f;
                Box(dark, 0, -.24f, 0, .9f, .52f, spine * .94f);
                Box(paint, 0, .22f, 0, .97f, .56f, spine);
                Box(amber, .49f, .17f, 0, .02f, .17f, spine * .6f);
                foreach (int side in sides)
                {
                    if (wing)
                    {
                        Box(paint, .04f, .01f, .28f * side, .31f, .29f, .44f);
                        Box(trim, .17f, .17f, .28f * side, .044f, .05f, .44f);
                        Box(amber, .04f, .17f, .46f * side, .31f, .05f, .038f);
                        Box(dark, -.41f, -.01f, .13f * side, .16f, .18f, .145f);
                        Box(paint, -.41f, .25f, .19f * side, .16f, .5f, .025f);
                        if (flight.Hover != null)
                        {
                            Box(dark, 0, -.1f, .35f * side, .7f, .25f, .07f);
                            foreach (int end in sides) Rotor(.35f * end, .35f * side);
                        }
                    }
                    else
                    {
                        foreach (int end in sides)
                        {
                            Box(paint, .25f * end, -.12f, .25f * side, .31f, .26f, .063f, -end * side * Mathf.Pi / 4);
                            Rotor(.35f * end, .35f * side);
                        }
                    }
                }
                break;
            case PartKind.Platform when drive == null:
                Case();
                foreach (int side in sides)
                    Box(trim, 0, .48f, side * .43f, .91f, .04f, .035f);
                for (int i = -3; i <= 3; i++)
                    Box(dark, i * .042f, .47f, 0, .02f, .02f, .39f);
                break;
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
            case PartKind.Drive when flight != null && part == drive:
                Box(paint, 0, .31f, 0, .56f, .38f, .43f);
                foreach (int side in sides)
                {
                    Box(dark, 0, -.42f, .27f * side, .72f, .16f, .06f);
                    foreach (int end in sides)
                        Box(trim, end * .21f, -.03f, side * .23f, .05f, .75f, .13f);
                }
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
            case PartKind.Camera when profile.Functions.Contains(FunctionKind.Camera)
                && build.Sensors is [{ Channel: SensorChannel.Sound }]:
                Drum(paint, new(0, -.39f, 0), .95f, .22f);
                Drum(dark, new(0, .04f, 0), .66f, .66f);
                for (int i = -2; i <= 2; i++)
                    Drum(trim, new(0, .04f + i * .115f, 0), .74f, .045f);
                Drum(paint, new(0, .41f, 0), .76f, .14f);
                Drum(rubber, new(0, .48f, 0), .44f, .04f);
                break;
            case PartKind.Camera when profile.Functions.Contains(FunctionKind.Camera)
                && build.Sensors is [{ Channel: SensorChannel.Radio }]:
                Drum(dark, new(0, -.42f, 0), .83f, .16f);
                Box(trim, 0, -.13f, 0, .21f, .43f, .14f);
                body.AddChild(new MeshInstance3D
                {
                    Mesh = new TorusMesh { InnerRadius = .31f, OuterRadius = .43f, Rings = 32, RingSegments = 8, Material = paint },
                    Position = new(0, .07f, 0), RotationDegrees = new(0, 0, 90)
                });
                Box(dark, 0, .07f, 0, .09f, .07f, .72f);
                Drum(amber, new(.08f, .07f, 0), .21f, .27f, Vector3.Right);
                break;
            case PartKind.Camera:
                Drum(dark, new(0, -.42f, 0), .83f, .16f);
                Box(trim, 0, -.25f, 0, .44f, .28f, .53f);
                Box(paint, -.1f, .13f, 0, .78f, .74f, 1);
                Drum(dark, new(.35f, .13f, 0), .68f, .17f, Vector3.Right);
                Drum(trim, new(.44f, .13f, 0), .54f, .06f, Vector3.Right);
                Drum(glass, new(.48f, .13f, 0), .41f, .04f, Vector3.Right);
                break;
            // A dedicated radio station has a mast. Relay permission belongs to the scenario.
            case PartKind.Radio when profile.Functions.Contains(FunctionKind.Radio)
                && build.Design.Parts.All(p => p.Profile.Kind is PartKind.Platform or PartKind.Controller or PartKind.Battery or PartKind.Radio):
                Box(paint, 0, -.34f, 0, .98f, .32f, .98f);
                Drum(dark, new(0, -.13f, 0), .59f, .14f);
                Drum(trim, new(0, .21f, 0), .15f, .58f);
                foreach (int side in sides)
                {
                    Box(dark, side * .19f, .22f, 0, .38f, .07f, .08f);
                    Box(paint, side * .4f, .22f, 0, .14f, .49f, .27f);
                }
                break;
            case PartKind.Radio:
                Box(paint, 0, -.32f, 0, .98f, .36f, .98f);
                foreach (int side in sides)
                {
                    Drum(dark, new(0, -.08f, side * .28f), .24f, .12f);
                    Drum(trim, new(0, .24f, side * .28f), .08f, .52f);
                }
                break;
            case PartKind.Payload when profile.Functions.Contains(FunctionKind.Payload)
                && build.Effect.Impact.Zone is { Light: > 0 }:
                Drum(dark, new(0, -.42f, 0), .65f, .16f);
                Box(trim, 0, -.2f, 0, .23f, .32f, .48f);
                Box(paint, -.06f, .15f, 0, .48f, .7f, .97f);
                Box(amber, .19f, .15f, 0, .09f, .66f, .95f);
                Box(dark, .24f, .15f, 0, .08f, .61f, .9f);
                var bulb = Finish(new Color("fff7d4"));
                bulb.ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded;
                for (int i = -1; i <= 1; i++)
                    foreach (int row in sides)
                        Drum(bulb, new(.29f, .15f + row * .145f, i * .28f), .23f, .04f, Vector3.Right);
                break;
            case PartKind.Payload when flight != null:
                Box(dark, 0, -.36f, 0, .84f, .28f, .46f);
                Box(paint, 0, -.1f, 0, .86f, .45f, .57f);
                foreach (int side in sides)
                    Box(dark, .27f * side, -.1f, 0, .09f, .49f, .59f);
                Box(amber, 0, .13f, 0, .27f, .02f, .15f);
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
            case PartKind.Module when profile.Suppression != null:
                Box(dark, 0, -.44f, 0, .88f, .12f, .88f);
                Box(paint, 0, -.25f, 0, 1, .26f, 1);
                foreach (int side in sides)
                    foreach (int end in sides)
                    {
                        float x = side * .31f, z = end * .31f;
                        Drum(trim, new(x, -.05f, z), .24f, .14f);
                        Drum(dark, new(x, .23f, z), .12f, .42f);
                        Drum(amber, new(x, .47f, z), .12f, .06f);
                    }
                break;
            case PartKind.Module when build.RemoteNodes?.Parts.Contains(part.Id) == true:
                Box(dark, 0, -.42f, 0, .92f, .16f, .92f);
                Box(paint, 0, -.19f, 0, 1, .3f, 1);
                if (part.Cargo)
                {
                    Box(dark, 0, .19f, 0, .9f, .46f, .9f);
                    foreach (int side in sides)
                        Box(amber, side * .26f, .22f, 0, .09f, .56f, .93f);
                }
                else
                {
                    Drum(dark, new(0, .12f, 0), .2f, .32f);
                    Drum(trim, new(0, .31f, 0), .77f, .1f);
                    Drum(paint, new(0, .43f, 0), .66f, .14f);
                }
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
    public static void Attach(Build build, Part part, Node3D parent, Node3D child)
    {
        bool suspended = build.Design.Get(part.Parent!).Profile.Kind == PartKind.Winch;
        bool bracket = part.Profile.Suppression != null || build.RemoteNodes?.Parts.Contains(part.Id) == true;
        if (!suspended && !bracket && part.Profile.Kind is not (PartKind.Joint or PartKind.Winch)) return;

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
