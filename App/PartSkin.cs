using Godot;

namespace Nrtk;

internal sealed partial class PartSkin
{
    private static readonly Color dark = new("283437"), trim = new("b4c4bf"), rubber = new("172325"),
        amber = new("ffad36"), glass = new("45d9d6"), steel = new("455553");
    private static readonly int[] sides = [-1, 1];
    private Color paint;

    private void Draw(SkinModel build, SkinPart part)
    {
        var profile = part;
        var drive = build.Owner(FunctionKind.Drive);
        bool flight = build.Flying;
        if (flight && (drive is not { } installedDrive || !build.Installed(installedDrive.Id) || !build.Installed(part.Id)))
            flight = false;
        var frame = build.Appearance?.Frame ?? FrameKind.Tracks;
        if (flight && frame is not (FrameKind.Copter or FrameKind.Helicopter or FrameKind.Wing or FrameKind.Vtol))
            frame = !build.Wing ? FrameKind.Copter : !build.Hover ? FrameKind.Wing : FrameKind.Vtol;
        var kit = build.Appearance?.Kit;
        var style = build.Appearance?.Style ?? BodyStyle.Standard;
        int count = Math.Clamp(build.Appearance?.Count ?? 0, 0, 32);
        int antennas = frame is FrameKind.Handheld or FrameKind.Tripod or FrameKind.Mast or FrameKind.Array or FrameKind.Trailer
            ? count : 0;
        paint = Color.FromString(profile.Skin, new Color("608494"));
        // Match the outer housings to the vehicle. The part's own finish remains
        // visible on the removable cover, terminals and lens housing.
        var hull = Color.FromString(build.Root.Skin, steel);
        var casing = hull.Lerp(paint, .28f);
        bool compact = flight || frame == FrameKind.Handheld;

        void Case()
        {
            Box(dark, 0, -.42f, 0, .94f, .16f, .94f);
            Box(paint, 0, -.03f, 0, .98f, .66f, .98f);
            Box(dark, 0, .32f, 0, .95f, .04f, .95f);
            Box(paint, 0, .4f, 0, 1, .12f, 1);
        }

        // A saved design may still have a shallow landing drive entirely below the cabin.
        if (flight && frame == FrameKind.Helicopter && drive is { } helicopterDrive &&
            build.Pose(helicopterDrive.Id).Z > build.Pose(build.Root.Id).Z)
        {
            if (part.Id == helicopterDrive.Id) { HelicopterDrive(); return; }
            if (part.Kind == PartKind.Platform) { Helicopter(); return; }
        }

        switch (profile.Kind)
        {
            case PartKind.Platform when flight:
                Aircraft(frame, count, style);
                break;
            case PartKind.Platform when frame is FrameKind.Handheld or FrameKind.Tripod or
                FrameKind.Mast or FrameKind.Array or FrameKind.Trailer:
                Station(frame, style, build);
                break;
            case PartKind.Platform when drive == null:
                Case();
                foreach (int side in sides)
                    Box(trim, 0, .48f, side * .43f, .91f, .04f, .035f);
                for (int i = -3; i <= 3; i++)
                    Box(dark, i * .042f, .47f, 0, .02f, .02f, .39f);
                break;
            case PartKind.Platform:
                Hull(style, frame, build);
                break;
            case PartKind.Drive when flight && drive is { } flightDrive && part.Id == flightDrive.Id:
                LandingGear(frame, style);
                break;
            case PartKind.Drive:
                RunningGear(frame, count, build);
                break;
            case PartKind.Controller:
            case PartKind.Battery:
                Electronics(profile.Kind, casing, compact, frame == FrameKind.Handheld);
                break;
            case PartKind.Camera when profile.Functions.Contains(FunctionKind.Camera)
                && kit is KitKind.Detector or KitKind.Combined:
                paint = casing;
                Detector(build, antennas, style);
                break;
            case PartKind.Camera when profile.Functions.Contains(FunctionKind.Camera)
                && build.OnlyChannel(SensorChannel.Sound):
                Drum(paint, new(0, -.39f, 0), .95f, .22f);
                Drum(dark, new(0, .04f, 0), .66f, .66f);
                for (int i = -2; i <= 2; i++)
                    Drum(trim, new(0, .04f + i * .115f, 0), .74f, .045f);
                Drum(paint, new(0, .41f, 0), .76f, .14f);
                Drum(rubber, new(0, .48f, 0), .44f, .04f);
                break;
            case PartKind.Camera when profile.Functions.Contains(FunctionKind.Camera)
                && build.OnlyChannel(SensorChannel.Radio):
                Drum(dark, new(0, -.42f, 0), .83f, .16f);
                Box(trim, 0, -.13f, 0, .21f, .43f, .14f);
                Drum(paint, new(0, .07f, 0), .85f, .11f, Vector3.Right, .73f);
                Box(dark, 0, .07f, 0, .09f, .07f, .72f);
                Drum(amber, new(.08f, .07f, 0), .21f, .27f, Vector3.Right);
                break;
            case PartKind.Camera:
                bool thermal = profile.Functions.Contains(FunctionKind.Camera) &&
                    build.Channel(SensorChannel.Heat);
                bool dual = thermal && build.Channel(SensorChannel.Visual);
                Optics(casing, compact, thermal, dual);
                break;
            // A dedicated radio station has a mast. Relay permission belongs to the scenario.
            case PartKind.Radio when profile.Functions.Contains(FunctionKind.Radio)
                && (kit == KitKind.Relay || build.Parts.All(p => p.Kind is PartKind.Platform or PartKind.Controller or PartKind.Battery or PartKind.Radio)):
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
                Box(dark, 0, -.423f, 0, .91f, .154f, .84f);
                Box(casing, 0, -.29f, 0, .85f, .14f, .81f);
                Box(paint, -.25f, -.21f, 0, .087f, .035f, .53f);
                float aerial = compact ? .27f : .61f;
                foreach (int side in sides)
                {
                    Drum(steel, new(0, -.19f, side * .26f), .18f, .09f);
                    Drum(rubber, new(0, -.16f + aerial / 2, side * .26f), .074f, aerial);
                }
                break;
            case PartKind.Payload when profile.Functions.Contains(FunctionKind.Payload)
                && build.Light:
                Drum(dark, new(0, -.42f, 0), .65f, .16f);
                Box(trim, 0, -.2f, 0, .23f, .32f, .48f);
                Box(paint, -.06f, .15f, 0, .48f, .7f, .97f);
                Box(amber, .19f, .15f, 0, .09f, .66f, .95f);
                Box(dark, .24f, .15f, 0, .08f, .61f, .9f);
                var bulb = new Color("fff7d4");
                for (int i = -1; i <= 1; i++)
                    foreach (int row in sides)
                        Drum(bulb, new(.29f, .15f + row * .145f, i * .28f), .23f, .04f, Vector3.Right);
                break;
            case PartKind.Payload when kit is KitKind.Area or KitKind.Engineer:
                Implement(kit.Value, build);
                break;
            case PartKind.Payload when kit == KitKind.Drop || flight:
                Box(steel, 0, -.437f, 0, .84f, .126f, .51f);
                bool drop = kit == KitKind.Drop;
                Plate(casing, -.25f, .26f, [new(-.41f,.29f), new(.28f,.29f), new(.43f,.16f),
                    new(.43f,-.16f), new(.28f,-.29f), new(-.41f,-.29f)]);
                foreach (int side in sides)
                    Box(dark, .249f * side, -.24f, 0, .064f, .286f, .6f);
                if (drop)
                {
                    // Mark the configured slots on the closed module, not the remaining load in a battle.
                    int slots = build.Slots;
                    for (int i = 0; i < slots; i++)
                        Box(amber, 0, -.106f, .52f * ((i + .5f) / slots - .5f), .236f, .03f, .35f / slots);
                }
                else
                {
                    Box(paint, 0, -.106f, 0, .248f, .032f, .181f);
                    Box(amber, .427f, -.235f, 0, .05f, .125f, .301f);
                }
                break;
            case PartKind.Payload:
                Drum(dark, new(0, -.39f, 0), .91f, .22f);
                Drum(trim, new(0, -.24f, 0), .77f, .09f);
                Plate(casing, .063f, .536f, [new(-.487f,.336f), new(-.408f,.41f), new(.112f,.41f),
                    new(.213f,.245f), new(.213f,-.245f), new(.112f,-.41f), new(-.408f,-.41f),
                    new(-.487f,-.336f)]);
                Box(dark, -.164f, .327f, 0, .59f, .059f, .778f);
                Box(paint, -.164f, .401f, 0, .614f, .097f, .793f);
                for (int i = -2; i <= 2; i++)
                    Box(dark, -.293f + i * .045f, .455f, .072f, .017f, .018f, .458f);
                Box(trim, -.036f, .456f, -.171f, .142f, .025f, .237f);
                Box(steel, .312f, .073f, 0, .267f, .269f, .218f);
                Box(amber, .46f, .073f, 0, .059f, .313f, .257f);
                Box(rubber, .49f, .073f, 0, .02f, .211f, .166f);
                break;
            case PartKind.Cargo when part.Id == "cargo" && kit is KitKind.Cargo or KitKind.Rescue or KitKind.Tow:
                Cargo(kit.Value, build);
                break;
            case PartKind.Module when kit == KitKind.Carrier && part.Id == "cradle":
                Box(casing, 0, -.4f, 0, .98f, .2f, 1);
                foreach (int side in sides)
                {
                    Box(dark, 0, 0, .42f * side, 1, .82f, .12f);
                    Box(amber, -.1f, .42f, .42f * side, .44f, .12f, .14f);
                }
                break;
            case PartKind.Module when profile.Suppression && kit is KitKind.Combined or KitKind.Jammer:
                paint = casing;
                Antennas(antennas, style);
                break;
            case PartKind.Module when profile.Suppression:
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
            case PartKind.Module when build.Remote(part.Id):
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
                if (profile.Kind == PartKind.Cargo)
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
    }

    private void LandingGear(FrameKind frame, BodyStyle style)
    {
        bool wing = frame is FrameKind.Wing or FrameKind.Vtol;
        bool skids = frame == FrameKind.Helicopter || style == BodyStyle.Coaxial;
        float stance = wing ? .118f : skids ? .201f : .165f;
        Box(paint, 0, .399f, 0, .357f, .202f, stance * 1.28f);
        foreach (int side in sides)
        {
            float z = side * stance;
            if (skids)
            {
                Box(dark, -.017f, -.455f, z, .535f, .09f, .029f);
                Beam(dark, new(.242f, -.448f, z), new(.302f, -.331f, z), .028f, .074f);
            }
            foreach (int end in sides)
            {
                float x = end * (wing ? .139f : .186f);
                Beam(paint, new(.126f * end, .417f, z * .46f), new(x, -.442f, z),
                    wing ? .016f : .026f, .033f);
                if (!skids)
                    Box(rubber, x, -.446f, z, wing ? .061f : .084f, .108f, wing ? .026f : .044f);
            }
        }
    }

    private void Electronics(PartKind kind, Color casing, bool compact, bool handheld)
    {
        bool pack = kind == PartKind.Battery;
        float height = handheld ? .184f : compact ? .263f : pack ? .526f : .461f;
        float top = height - .4f;
        Box(dark, 0, -.44f, 0, .902f, .12f, .889f);
        Plate(casing, top - height / 2, height,
            [new(-.437f,.342f), new(-.34f,.444f), new(.345f,.444f), new(.437f,.342f),
                new(.437f,-.342f), new(.345f,-.444f), new(-.34f,-.444f), new(-.437f,-.342f)]);
        Box(casing.Lightened(.15f), 0, top + .02f, 0, .778f, .047f, .751f);
        if (pack)
        {
            foreach (int side in sides)
                Box(dark, side * .246f, top - height / 2, 0, .067f, height + .113f, .908f);
            Box(paint, 0, top + .048f, 0, .207f, .029f, .53f);
            Box(amber, -.434f, top - .094f, 0, .037f, .096f, .145f);
        }
        else
        {
            for (int i = -2; i <= 2; i++)
                Box(dark, i * .11f, top + .048f, .087f, .047f, .019f, .443f);
            Box(paint, 0, top + .052f, -.263f, .503f, .024f, .092f);
            Box(glass, .433f, top - .091f, -.15f, .036f, .095f, .18f);
        }
    }

    private void Optics(Color casing, bool compact, bool thermal, bool dual)
    {
        float y = compact ? -.191f : .04f;
        float height = compact ? .462f : .643f;
        Drum(steel, new(0, -.429f, 0), .743f, .142f);
        if (!compact) Drum(dark, new(0, -.307f, 0), .519f, .163f);
        Plate(casing, y, height, [new(-.431f,.229f), new(-.273f,.448f), new(.279f,.448f),
            new(.279f,-.448f), new(-.273f,-.448f), new(-.431f,-.229f)]);
        Box(paint, -.018f, y + height / 2, 0, .375f, .048f, .451f);
        float lens = dual ? .37f : compact ? .461f : .603f;
        for (int i = 0; i < (dual ? 2 : 1); i++)
        {
            float z = dual ? .22f * sides[i] : 0;
            Drum(rubber, new(.361f, y, z), lens, .179f, Vector3.Right);
            Drum(trim, new(.446f, y, z), lens * .784f, .049f, Vector3.Right);
            Drum(thermal && i == 0 ? amber : glass, new(.479f, y, z), lens * .612f, .042f, Vector3.Right);
        }
    }

    // Supports follow the incoming mount, not the selectable volume of a part.
    public static void Attach(Build build, Part part, Node3D parent, Node3D child)
    {
        var triangles = Supports(build, part, parent.Transform, child.Transform);
        if (triangles.Count == 0) return;
        var support = DrawMesh(triangles);
        support.Name = "Support";
        support.Transform = child.Transform.AffineInverse();
        child.AddChild(support);
    }

    internal static bool SideDeck(Part parent, Port port) =>
        parent.Profile.Kind == PartKind.Platform && port.Id == "deck" && port.Mode == "deck" &&
        port.Services.Contains(Service.Mount) && port.Direction != PortDirection.In &&
        Math.Abs(port.At.Y) > parent.Profile.WidthM / 2;

    public static List<Face> Supports(Build build, Part part, Transform3D parent, Transform3D child) =>
        Supports(new SkinModel(build), new SkinPart(part), parent, child);
    public static List<Face> Supports(MapDrawing drawing, MapPart part, Transform3D parent, Transform3D child) =>
        Supports(new SkinModel(drawing), new SkinPart(part), parent, child);
    internal static List<Face> Supports(SkinModel build, SkinPart part, Transform3D parent, Transform3D child)
    {
        var carrier = build.Get(part.Parent!);
        var parentKind = carrier.Kind;
        bool suspended = parentKind == PartKind.Winch;
        bool outrigger = build.Flying && parentKind == PartKind.Platform && part.Kind != PartKind.Drive;
        bool rail = parentKind == PartKind.Platform && build.Appearance?.Frame is FrameKind.Tracks or FrameKind.Wheels or FrameKind.Legs
            && part.Kind is PartKind.Battery or PartKind.Controller or PartKind.Camera or PartKind.Radio;
        bool bracket = outrigger || rail || part.Suppression || build.Remote(part.Id);
        bool trailer = part.Mount == "tow";
        if (!bracket && part.Kind is PartKind.Generator or PartKind.Cargo or PartKind.Module)
        {
            var at = build.MountAt(part);
            var local = parent.AffineInverse() * child.Origin;
            if (build.SideDeck(part) && -Math.Sign(at.Y) * local.Z > .5f)
                return Shelf(parent, child, at);
        }
        if (!suspended && !bracket && !trailer && part.Kind is not (PartKind.Joint or PartKind.Winch)) return [];
        var support = new PartSkin(Vector3.One);
        float width = .2f * Math.Min(child.Basis.Scale.X, child.Basis.Scale.Z);
        if (suspended)
        {
            var pivot = parent.Origin + Vector3.Up * parent.Basis.Scale.Y * .35f;
            var tip = new Vector3(child.Origin.X, pivot.Y, child.Origin.Z);
            support.Beam(steel, pivot, tip, width, width);
            support.Beam(rubber, tip, child.Origin, width * .28f, width * .28f);
        }
        else
        {
            var basePoint = child.Origin - Vector3.Up * child.Basis.Scale.Y * (trailer ? 0 : .4f);
            var local = parent.AffineInverse() * basePoint;
            var limit = outrigger ? new Vector3(.13f, .22f, .033f) :
                rail ? new Vector3(.337f, .29f, .25f) : Vector3.One * .45f;
            var anchor = parent * local.Clamp(-limit, limit);
            if (trailer) width *= .42f;
            support.Beam(steel, anchor, basePoint, width, width);
        }
        return support.faces;
    }

    // A side socket carries the load on a short cantilever. Its bearing ends just
    // past the centre of the load, with two braces back into the flank.
    private static List<Face> Shelf(Transform3D parent, Transform3D child, Transform3 socket)
    {
        var shelf = new PartSkin(Vector3.One);
        float side = -Math.Sign(socket.Y);
        var outward = parent.Basis.Z.Normalized() * side;
        var along = parent.Basis.X.Normalized();
        float span = Math.Min(child.Basis.Scale.X * .88f, parent.Basis.Scale.X * .6f);
        float gauge = Math.Min(parent.Basis.Scale.Y * .15f, span * .1f);
        var foot = child.Origin - Vector3.Up * (child.Basis.Scale.Y + gauge) / 2;
        var edge = foot + outward * gauge;
        var root = parent * new Vector3(Math.Clamp((float)socket.X / parent.Basis.Scale.X, -.28f, .28f), -.3f, .36f * side);
        var seat = new Vector3(root.X, Math.Clamp(foot.Y, parent.Origin.Y - parent.Basis.Scale.Y * .3f,
            parent.Origin.Y + parent.Basis.Scale.Y * .3f), root.Z);
        shelf.Beam(steel, seat, edge, span, gauge);
        // Raised edges wrap the feet so the fastening is visible from above.
        var size = child.Basis.Scale;
        var axes = child.Basis.Orthonormalized();
        var rim = child.Origin - Vector3.Up * (size.Y * .43f);
        foreach (int end in sides)
        {
            var offset = along * (end * span * .41f);
            shelf.Beam(dark, root + offset, edge + offset, gauge * 1.4f, gauge);
            var rail = rim + axes.X * (end * size.X * .48f);
            shelf.Block(trim, rail, new(size.X * .04f, size.Y * .14f, size.Z), axes);
            shelf.Block(steel, rim + axes.Z * (end * size.Z * .48f),
                new(size.X * .64f, size.Y * .14f, size.Z * .04f), axes);
            var lug = rail - outward * (size.Z * .25f);
            var anchor = seat + along * (end * span * .66f) + Vector3.Up * gauge * 2.4f;
            shelf.Beam(trim, anchor, lug, gauge * 1.65f, gauge * 1.75f);
        }
        return shelf.faces;
    }
}
