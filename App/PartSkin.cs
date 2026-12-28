using Godot;

namespace Nrtk;

internal sealed partial class PartSkin
{
    private static readonly Color dark = new("283437"), trim = new("b4c4bf"), rubber = new("172325"),
        amber = new("ffad36"), glass = new("45d9d6"), steel = new("455553");
    private static readonly int[] sides = [-1, 1];
    private Color paint;

    private void Draw(Build build, Part part)
    {
        var profile = part.Profile;
        var drive = build.Design.Owner(FunctionKind.Drive);
        var flight = build.Flight;
        if (flight != null && (drive == null || !build.Design.Installed(drive.Id) || !build.Design.Installed(part.Id)))
            flight = null;
        var frame = build.Appearance?.Frame ?? FrameKind.Tracks;
        if (flight != null && frame is not (FrameKind.Copter or FrameKind.Helicopter or FrameKind.Wing or FrameKind.Vtol))
            frame = flight.Wing == null ? FrameKind.Copter : flight.Hover == null ? FrameKind.Wing : FrameKind.Vtol;
        var kit = build.Appearance?.Kit;
        var style = build.Appearance?.Style ?? BodyStyle.Standard;
        int count = Math.Clamp(build.Appearance?.Count ?? 0, 0, 32);
        int antennas = frame is FrameKind.Handheld or FrameKind.Tripod or FrameKind.Mast or FrameKind.Array or FrameKind.Trailer
            ? count : 0;
        paint = Color.FromString(profile.Skin, new Color("608494"));

        void Case()
        {
            Box(dark, 0, -.42f, 0, .94f, .16f, .94f);
            Box(paint, 0, -.03f, 0, .98f, .66f, .98f);
            Box(dark, 0, .32f, 0, .95f, .04f, .95f);
            Box(paint, 0, .4f, 0, 1, .12f, 1);
        }

        switch (profile.Kind)
        {
            case PartKind.Platform when flight != null:
                Aircraft(frame, count, style);
                break;
            case PartKind.Platform when frame is FrameKind.Handheld or FrameKind.Tripod or
                FrameKind.Mast or FrameKind.Array or FrameKind.Trailer:
                Station(frame, style);
                break;
            case PartKind.Platform when drive == null:
                Case();
                foreach (int side in sides)
                    Box(trim, 0, .48f, side * .43f, .91f, .04f, .035f);
                for (int i = -3; i <= 3; i++)
                    Box(dark, i * .042f, .47f, 0, .02f, .02f, .39f);
                break;
            case PartKind.Platform:
                Hull(style, frame);
                break;
            case PartKind.Drive when flight != null && part == drive:
                float track = frame is FrameKind.Vtol or FrameKind.Wing ? .13f : .24f;
                Box(paint, 0, .31f, 0, .47f, .38f, 1.72f * track);
                foreach (int side in sides)
                {
                    Box(dark, 0, -.42f, track * side, .59f, .16f, .23f * track);
                    foreach (int end in sides)
                        Beam(trim, new(end * .16f, .35f, side * track * .65f),
                            new(end * .21f, -.42f, side * track), .039f, .047f);
                }
                break;
            case PartKind.Drive:
                RunningGear(frame, count);
                break;
            case PartKind.Camera when profile.Functions.Contains(FunctionKind.Camera)
                && kit is KitKind.Detector or KitKind.Combined:
                Detector(build, antennas, style);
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
                Drum(paint, new(0, .07f, 0), .85f, .11f, Vector3.Right, .73f);
                Box(dark, 0, .07f, 0, .09f, .07f, .72f);
                Drum(amber, new(.08f, .07f, 0), .21f, .27f, Vector3.Right);
                break;
            case PartKind.Camera:
                Drum(dark, new(0, -.42f, 0), .83f, .16f);
                Box(trim, 0, -.25f, 0, .44f, .28f, .53f);
                Box(paint, -.1f, .13f, 0, .78f, .74f, 1);
                bool thermal = profile.Functions.Contains(FunctionKind.Camera) &&
                    build.Sensors.Any(s => s.Channel == SensorChannel.Heat);
                bool dual = thermal && build.Sensors.Any(s => s.Channel == SensorChannel.Visual);
                float lens = dual ? .41f : .67f;
                for (int i = 0; i < (dual ? 2 : 1); i++)
                {
                    float z = dual ? .23f * sides[i] : 0;
                    Drum(dark, new(.35f, .13f, z), lens, .17f, Vector3.Right);
                    Drum(trim, new(.44f, .13f, z), lens * .78f, .06f, Vector3.Right);
                    Drum(thermal && i == 0 ? amber : glass, new(.48f, .13f, z), lens * .61f, .04f, Vector3.Right);
                }
                break;
            // A dedicated radio station has a mast. Relay permission belongs to the scenario.
            case PartKind.Radio when profile.Functions.Contains(FunctionKind.Radio)
                && (kit == KitKind.Relay || build.Design.Parts.All(p => p.Profile.Kind is PartKind.Platform or PartKind.Controller or PartKind.Battery or PartKind.Radio)):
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
                var bulb = new Color("fff7d4");
                for (int i = -1; i <= 1; i++)
                    foreach (int row in sides)
                        Drum(bulb, new(.29f, .15f + row * .145f, i * .28f), .23f, .04f, Vector3.Right);
                break;
            case PartKind.Payload when kit is KitKind.Area or KitKind.Engineer:
                Implement(kit.Value);
                break;
            case PartKind.Payload when kit == KitKind.Drop || (kit == null && flight != null):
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
            case PartKind.Cargo when part.Id == "cargo" && kit is KitKind.Cargo or KitKind.Rescue or KitKind.Tow:
                Cargo(kit.Value);
                break;
            case PartKind.Module when kit == KitKind.Carrier && part.Id == "cradle":
                Box(paint, 0, -.4f, 0, .98f, .2f, 1);
                foreach (int side in sides)
                {
                    Box(dark, 0, 0, .42f * side, 1, .82f, .12f);
                    Box(amber, -.1f, .42f, .42f * side, .44f, .12f, .14f);
                }
                break;
            case PartKind.Module when profile.Suppression != null && kit is KitKind.Combined or KitKind.Jammer:
                Antennas(antennas, style);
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

    public static List<Face> Supports(Build build, Part part, Transform3D parent, Transform3D child)
    {
        var parentKind = build.Design.Get(part.Parent!).Profile.Kind;
        bool suspended = parentKind == PartKind.Winch;
        bool outrigger = build.Appearance == null && build.Flight != null && parentKind == PartKind.Platform
            && part.Profile.Kind != PartKind.Drive;
        bool bracket = outrigger || part.Profile.Suppression != null || build.RemoteNodes?.Parts.Contains(part.Id) == true;
        bool trailer = part.Mount == "tow";
        if (!suspended && !bracket && !trailer && part.Profile.Kind is not (PartKind.Joint or PartKind.Winch)) return [];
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
            var limit = outrigger ? new Vector3(.18f, .37f, .08f) : Vector3.One * .45f;
            var anchor = parent * local.Clamp(-limit, limit);
            if (trailer) width *= .42f;
            support.Beam(steel, anchor, basePoint, width, width);
        }
        return support.faces;
    }
}
