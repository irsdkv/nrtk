using Godot;

namespace Nrtk;

internal sealed partial class PartSkin
{
    private void Hull(BodyStyle style, FrameKind frame, Build? build = null)
    {
        bool open = style == BodyStyle.Open;
        bool wheels = frame == FrameKind.Wheels;
        var edge = paint.Lightened(.19f);
        int axles = Math.Clamp((build?.Appearance?.Count ?? 0) / 2, 2, 4);
        float width = frame == FrameKind.Legs ? .32f : open && wheels ? .39f : .445f;
        float deck = open ? -.075f : .39f;

        Box(rubber, 0, -.4f, 0, .87f, .2f, width * 1.8f);
        // Sloped shoulders leave the ends of the running gear visible under the body.
        float nose = open ? .446f : wheels ? .31f : .37f;
        float rim = width - (open ? .012f : .067f);
        Vector3 a = new(-.465f, -.36f, width), b = new(.491f, -.36f, width);
        Vector3 c = new(nose, deck, rim), d = new(-.43f, deck, rim);
        Vector3 Mirror(Vector3 v) => new(v.X, v.Y, -v.Z);
        Quad(paint, a, b, c, d);
        Quad(paint, Mirror(b), Mirror(a), Mirror(d), Mirror(c));
        Quad(paint.Darkened(.2f), Mirror(a), a, d, Mirror(d));
        Quad(edge, b, Mirror(b), Mirror(c), c);
        Quad(paint, d, c, Mirror(c), Mirror(d));
        Quad(dark, a, Mirror(a), Mirror(b), b);

        float hood = open ? .446f : .375f;
        Box(dark, hood, deck - .12f, 0, .088f, .24f, .62f);
        for (int i = -3; i <= 3; i++)
            Box(steel, hood + .048f, deck - .13f, .049f * i, .011f, .18f, .021f);
        foreach (int s in sides)
        {
            Box(new("fff1bb"), hood + .048f, deck - .1f, .243f * s, .011f, .123f, .081f);
            Box(dark, -.02f, -.313f, s * width, .874f, .11f, .069f);
            if (frame == FrameKind.Legs) continue;
            if (open)
            {
                // A light square tube frame, or a pressed sill on a tracked bed.
                Box(edge, 0, .423f, rim * s, .85f, .092f, .039f);
                int spans = wheels ? axles : 4;
                for (int i = 0; i <= spans; i++)
                    Box(paint, .808f * i / spans - .404f, .152f, s * rim, .041f, .54f, .041f);
                if (!wheels) Box(paint, 0, .062f, s * rim, .84f, .24f, .024f);
            }
            else
            {
                float z = (rim + width) * .5f * s;
                Box(dark, -.055f, .02f, z, .735f, .365f, .062f);
                int panels = wheels ? axles : Math.Clamp(Mathf.RoundToInt(size.X * 1.5f), 3, 6);
                float pitch = .724f / panels;
                for (int i = 0; i < panels; i++)
                {
                    float x = -.417f + (i + .5f) * pitch;
                    Box(paint, x, .025f, z + .031f * s, pitch - .014f, .315f, .044f);
                    Box(i == panels - 1 ? amber : edge, x, .128f, z + .054f * s, pitch * .55f, .054f, .012f);
                }
            }
            if (wheels)
            {
                float radius = Math.Min(.47f * size.Y / size.X, .46f / axles);
                for (int i = 0; i < axles; i++)
                {
                    float x = (.454f - radius) * (2f * i / (axles - 1) - 1);
                    float z = (width + .005f) * s;
                    Box(paint, x, -.29f, z, 1.4f * radius, .12f, .082f);
                    foreach (int end in sides)
                        Beam(paint, new(x + end * radius * .66f, -.29f, z),
                            new(x + end * radius, -.447f, z), .082f, .05f);
                }
            }
            Box(amber, .3f, -.204f, (width + .04f) * s, .105f, .082f, .025f);
        }
        if (open)
        {
            // Slats are recessed between two longitudinal supports for the mounted load.
            for (int i = -4; i <= 4; i++)
                Box(paint.Lightened(.11f), .092f * i, -.019f, 0, .078f, .115f, rim * 1.9f);
            foreach (int s in sides)
            {
                Box(steel, 0, .22f, .21f * s, .56f, .56f, .063f);
                Box(paint, .387f * s, .232f, 0, .128f, .52f, .61f);
                Box(edge, .387f * s, .464f, 0, .137f, .072f, .635f);
            }
        }
        else
        {
            Box(edge, -.05f, .431f, 0, .683f, .085f, rim * 1.92f);
            Box(paint, -.05f, .477f, 0, .648f, .031f, rim * 1.78f);
            // Flush inspection hatch on the exposed deck between the sensor and rear pack.
            if (build?.Appearance?.Kit is KitKind.Scout or KitKind.Detector or KitKind.Relay)
            {
                Box(dark, .118f, .486f, 0, .236f, .016f, .38f);
                Box(edge, .118f, .494f, 0, .21f, .008f, .335f);
                Box(steel, .114f, .498f, -.093f, .09f, .004f, .044f);
            }
            foreach (int s in sides)
                for (int i = -2; i <= 2; i++)
                    Box(dark, -.16f + i * .05f, .495f, rim * .59f * s, .029f, .01f, rim * .42f);
        }
    }

    private void RunningGear(FrameKind frame, int count, Build? build = null)
    {
        bool tracks = frame == FrameKind.Tracks;
        var hub = (build == null ? steel : Color.FromString(build.Design.Root.Profile.Skin, steel)).Lightened(.31f);
        int perSide = count >= 2 ? count / 2 : tracks ? Math.Clamp(Mathf.RoundToInt(size.X / size.Y), 4, 8) : 2;
        Box(paint, 0, .31f, 0, .84f, .38f, .62f);
        foreach (int s in sides)
        {
            if (frame == FrameKind.Legs)
            {
                for (int i = 0; i < perSide; i++)
                {
                    float x = perSide == 1 ? 0 : .66f * i / (perSide - 1) - .33f;
                    var knee = new Vector3(x * .56f, .02f, s * .4f);
                    Beam(paint, new(x, .41f, s * .27f), knee, .105f, .12f);
                    Beam(steel, knee, new(x, -.44f, s * .45f), .059f, .069f);
                    Drum(dark, knee, .34f, .11f, Vector3.Back);
                    Drum(amber, knee + new Vector3(0, 0, s * .062f), .16f, .02f, Vector3.Back);
                    Box(rubber, x, -.45f, s * .45f, .12f, .1f, .1f);
                }
                continue;
            }

            float diameter = Math.Min(tracks ? .91f : 1, .97f * size.X / size.Y / perSide);
            float span = 1 - diameter * size.Y / size.X;
            float y = tracks ? 0 : (diameter - 1) * .5f;
            if (tracks)
            {
                Box(rubber, 0, 0, s * .39f, span, .94f, .185f);
                int links = perSide * 3;
                for (int i = 0; i < links; i++)
                {
                    float x = ((i + .5f) / links - .5f) * span;
                    Box(dark, x, -.444f, s * .39f, span * .69f / links, .112f, .22f);
                    Box(steel, x, .411f, s * .39f, span * .66f / links, .13f, .22f);
                }
            }
            else
            {
                Box(steel, 0, y + .19f, s * .31f, .87f, .32f, .09f);
                if (perSide == 2)
                    Box(hub, 0, y + .13f, s * .325f, span * .58f, .45f, .095f);
            }
            for (int i = 0; i < perSide; i++)
            {
                float x = perSide == 1 ? 0 : span * (i / (float)(perSide - 1) - .5f);
                void Hub(Color color, float z, float d, float w) =>
                    Drum(color, new(x, y, s * z), diameter * d, w, Vector3.Back);
                Hub(rubber, .39f, 1, .19f);
                Hub(hub, .484f, tracks ? .68f : .75f, .014f);
                Hub(dark, .492f, .52f, .009f);
                Hub(tracks ? hub : amber, .497f, .27f, .006f);
                if (tracks) continue;
                // Rotate the tread before converting back to the nonuniform local scale.
                var center = new Vector3(x, y, s * .39f);
                float ratio = size.Y / size.X;
                var wheel = Basis.FromScale(new(ratio * diameter, diameter, 1));
                for (int k = 0; k < 14; k++)
                {
                    var radial = wheel * new Basis(Vector3.Back, k * Mathf.Tau / 14);
                    Block(dark, center + radial.X * .473f, new(.047f, .125f, .209f), radial);
                }
            }
        }
    }

    private void Cargo(KitKind kit, Build? build = null)
    {
        var hull = build == null ? steel : Color.FromString(build.Design.Root.Profile.Skin, steel);
        var metal = hull.Lerp(paint, .2f).Lightened(.16f);
        if (kit == KitKind.Rescue)
        {
            Box(steel, 0, -.42f, 0, 1, .16f, .8f);
            Box(new("f5deac"), 0, -.22f, 0, .94f, .24f, .73f);
            Box(paint, -.32f, .04f, 0, .23f, .28f, .65f);
            foreach (int s in sides)
            {
                Box(dark, 0, .1f, .42f * s, 1, .09f, .052f);
                foreach (int t in sides)
                    Box(metal, .38f * t, -.16f, .42f * s, .042f, .58f, .052f);
                Box(amber, .225f * s, -.09f, 0, .06f, .05f, .76f);
            }
            return;
        }

        if (kit == KitKind.Tow)
        {
            Box(metal, 0, .06f, 0, 1, .18f, .79f);
            foreach (int s in sides)
            {
                Box(hull, .46f * s, .28f, 0, .062f, .38f, .78f);
                Box(hull, 0, .28f, .357f * s, .98f, .38f, .066f);
                Box(trim, 0, .48f, .357f * s, 1, .04f, .075f);
                Drum(rubber, new(-.1f, -.17f, s * .44f), .66f, .11f, Vector3.Back);
                Drum(trim, new(-.1f, -.17f, s * .496f), .33f, .008f, Vector3.Back);
            }
            return;
        }

        bool air = build?.Flight != null;
        bool enclosed = !air && build?.Appearance?.Style == BodyStyle.Enclosed;
        Box(dark, 0, -.445f, 0, .98f, .11f, .95f);
        if (air || enclosed || size.X < .52f)
        {
            // A secured case. On enclosed machines leave the front of the deck clear.
            float length = air ? .95f : enclosed ? .7f : .85f;
            float x = enclosed ? -.115f : 0;
            Box(paint, x, -.18f, 0, length, .42f, .82f);
            Box(paint.Lightened(.25f), x, .08f, 0, length + .03f, .1f, .86f);
            foreach (int s in sides)
                Box(steel, x + s * length * .28f, -.121f, 0, .053f, .557f, .88f);
            Box(amber, x, .145f, 0, .14f, .03f, .23f);
            return;
        }

        // Keep sight lines over a divided rack, and use a lower lip on long pallets.
        bool wide = size.Z > size.X;
        bool rack = size.X < .95f && build?.Appearance?.Frame != FrameKind.Tracks;
        bool divided = rack && (wide || size.X < .67f);
        int ribs = wide ? 3 : size.X < 1.3f ? 4 : 6;
        float top = rack ? (divided ? -.16f : .265f) : (wide || size.X > 2 ? .035f : .16f);
        for (int i = 0; i < ribs * 2; i++)
            Box(metal, (i + .5f) * .46f / ribs - .46f, -.338f, 0, .425f / ribs, .105f, .85f);
        foreach (int s in sides)
        {
            float h = top + .39f;
            Box(hull, .464f * s, h / 2 - .39f, 0, .062f, h, .89f);
            Box(metal, 0, top, .438f * s, .987f, .07f, .063f);
            if (!rack) Box(hull, 0, h / 2 - .39f, .43f * s, .96f, h, .045f);
            for (int i = 0; i <= ribs; i++)
                Box(rack ? dark : metal, .91f * i / ribs - .455f, h / 2 - .39f, .452f * s, .031f, h, .055f);
        }
        if (divided)
        {
            // An open carrier with low side rails and upright dividers.
            for (int i = 0; i < 3; i++)
            {
                float x = -.4f + i * .205f;
                Box(hull, x, .012f, 0, .041f, .606f, .798f);
                Box(metal, x, .317f, 0, .056f, .036f, .806f);
            }
            Box(paint, .235f, -.072f, 0, .315f, .43f, .69f);
            Box(new("ffd173"), .235f, .148f, 0, .335f, .048f, .714f);
        }
        else if (rack || size.X > 2 || build?.Appearance is { Frame: FrameKind.Wheels, Count: 8 })
        {
            float length = rack ? .37f : .71f;
            float center = -.398f + length / 2;
            Box(paint, center, -.094f, 0, length, .39f, .73f);
            Box(rack ? amber : hull, center, .105f, 0, length, .046f, .75f);
            foreach (int s in sides)
                Box(dark, center + s * length * .25f, -.073f, 0, .043f, .435f, .767f);
        }
    }

    private void Implement(KitKind kit, Build? build = null)
    {
        Drum(dark, new(0, -.41f, 0), .77f, .18f);
        var metal = build == null ? paint : Color.FromString(build.Design.Root.Profile.Skin, paint).Lerp(paint, .25f);
        if (kit == KitKind.Engineer)
        {
            foreach (int s in sides)
            {
                Beam(metal, new(-.27f, -.33f, s * .23f), new(.28f, .14f, s * .23f), .11f, .14f);
                Beam(trim, new(-.23f, .05f, s * .22f), new(.14f, -.06f, s * .22f), .045f, .06f);
                Box(dark, -.23f, -.115f, s * .22f, .12f, .4f, .085f);
            }
            if (size.X < 1.2f || size.Z > size.X * .69f)
            {
                Block(metal, new(.32f, .06f, 0), new(.13f, .695f, .96f), new Basis(Vector3.Back, -.25f));
                Box(amber, .269f, -.282f, 0, .166f, .101f, .98f);
                for (int i = -2; i <= 2; i++)
                    Beam(steel, new(.315f, -.27f, .185f * i), new(.456f, .357f, .185f * i), .033f, .058f);
            }
            else
            {
                float diameter = Math.Min(.64f, .35f * size.X / size.Y);
                Drum(amber, new(.275f, .145f, 0), .89f * diameter, .89f, Vector3.Back);
                for (int i = -4; i <= 4; i++)
                    Drum(steel, new(.275f, .145f, i * .1f), diameter, .033f, Vector3.Back);
            }
            return;
        }

        // The area effect uses one enclosed module, independent of the charge count.
        Box(steel, 0, -.14f, 0, .33f, .43f, .35f);
        Plate(metal, .21f, .52f, [new(-.42f, .45f), new(.28f, .45f), new(.43f, .29f),
            new(.43f, -.29f), new(.28f, -.45f), new(-.42f, -.45f)]);
        foreach (int s in sides)
            Box(dark, -.06f, .22f, .452f * s, .48f, .26f, .026f);
        Box(amber, -.26f, .48f, 0, .07f, .03f, .91f);
    }
}
