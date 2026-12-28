using Godot;

namespace Nrtk;

internal sealed partial class PartSkin
{
    private void Hull(BodyStyle style, FrameKind frame)
    {
        var edge = paint.Lightened(.2f);
        bool open = style == BodyStyle.Open;
        float deck = open ? -.08f : .46f;
        Box(rubber, 0, -.41f, 0, .89f, .18f, .82f);
        Plate(paint, (deck - .4f) * .5f, deck + .4f,
            [new(-.47f, .46f), new(.38f, .46f), new(.49f, .34f), new(.49f, -.34f),
                new(.38f, -.46f), new(-.47f, -.46f)]);
        Box(edge, -.015f, deck + .02f, 0, .92f, .04f, .87f);
        if (open)
        {
            foreach (int s in sides)
            {
                Box(dark, .41f * s, .19f, 0, .055f, .59f, .84f);
                Box(edge, 0, .46f, .42f * s, .95f, .08f, .034f);
                for (int i = -2; i <= 2; i++)
                    Box(steel, .21f * i, .16f, .42f * s, .022f, .6f, .03f);
            }
            Box(steel, 0, .17f, 0, .55f, .63f, .21f);
        }
        foreach (int s in sides)
        {
            if (frame != FrameKind.Legs)
            {
                Box(dark, -.02f, -.28f, .46f * s, .94f, .12f, .08f);
                for (int i = -2; i <= 2; i++)
                {
                    Box(i == 1 ? amber : paint, i * .18f - .03f, deck - .08f, .465f * s,
                        .17f, .15f, .064f);
                    Box(steel, i * .18f - .07f, deck + .002f, .47f * s, .015f, .015f, .017f);
                }
            }
            Box(rubber, .49f, deck - .17f, .279f * s, .018f, .24f, .117f);
            Box(new("fff1b9"), .5f, deck - .17f, .279f * s, .006f, .14f, .074f);
        }
        for (int i = -4; i <= 4; i++)
            Box(rubber, .492f, deck - .17f, .039f * i, .009f, open ? .16f : .41f, .021f);
        if (style == BodyStyle.Enclosed)
        {
            foreach (int side in sides)
            {
                Box(dark, -.035f, .08f, side * .452f, .79f, .42f, .038f);
                for (int i = -1; i <= 1; i++)
                    Box(edge, i * .26f - .035f, .08f, side * .476f, .24f, .34f, .03f);
            }
        }
    }

    private void RunningGear(FrameKind frame, int count)
    {
        bool tracks = frame == FrameKind.Tracks;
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
                for (int i = -8; i <= 8; i++)
                    Box(dark, i * span / 16, -.445f, s * .39f, span / 23, .11f, .22f);
            }
            else Box(steel, 0, y + .19f, s * .31f, .87f, .32f, .09f);
            for (int i = 0; i < perSide; i++)
            {
                float x = perSide == 1 ? 0 : span * (i / (float)(perSide - 1) - .5f);
                void Hub(Color color, float z, float d, float w) =>
                    Drum(color, new(x, y, s * z), diameter * d, w, Vector3.Back);
                Hub(rubber, .39f, 1, .19f);
                Hub(paint.Lightened(.25f), .485f, .67f, .016f);
                Hub(dark, .493f, .51f, .01f);
                Hub(trim, .499f, .22f, .013f);
                if (!tracks)
                    for (int k = 0; k < 12; k++)
                    {
                        float a = k * Mathf.Tau / 12;
                        var center = new Vector3(x, y, s * .39f);
                        float ratio = size.Y / size.X;
                        var tread = new Vector3(Mathf.Cos(a) * ratio, Mathf.Sin(a), 0) * diameter * .48f;
                        Block(dark, center + tread, new(.06f * ratio, .065f, .207f), new Basis(Vector3.Back, a));
                    }
            }
        }
    }

    private void Cargo(KitKind kit)
    {
        if (kit == KitKind.Rescue)
        {
            Box(steel, 0, -.42f, 0, 1, .16f, .8f);
            Box(new("f5deac"), 0, -.22f, 0, .94f, .24f, .73f);
            Box(paint, -.32f, .04f, 0, .23f, .28f, .65f);
            foreach (int s in sides)
            {
                Box(dark, 0, .1f, .42f * s, 1, .09f, .052f);
                foreach (int t in sides)
                    Box(steel, .38f * t, -.16f, .42f * s, .042f, .58f, .052f);
                Box(amber, .225f * s, -.09f, 0, .06f, .05f, .76f);
            }
            return;
        }
        bool tow = kit == KitKind.Tow;
        Box(paint, 0, tow ? .06f : -.41f, 0, 1, .18f, tow ? .79f : 1);
        foreach (int s in sides)
        {
            float y = tow ? .28f : .06f;
            float h = tow ? .38f : .84f;
            float width = tow ? .78f : .98f;
            Box(paint, .46f * s, y, 0, .062f, h, width);
            Box(paint, 0, y, (width / 2 - .033f) * s, .98f, h, .066f);
            Box(trim, 0, .48f, (width / 2 - .033f) * s, 1, .04f, .075f);
            if (tow)
            {
                Drum(rubber, new(-.1f, -.17f, s * .44f), .66f, .11f, Vector3.Back);
                Drum(trim, new(-.1f, -.17f, s * .497f), .33f, .012f, Vector3.Back);
            }
            else for (int i = -2; i <= 2; i++)
                Box(dark, .18f * i, .07f, .485f * s, .033f, .75f, .03f);
        }
    }

    private void Implement(KitKind kit)
    {
        Drum(dark, new(0, -.41f, 0), .77f, .18f);
        if (kit == KitKind.Engineer)
        {
            foreach (int s in sides)
                Beam(paint, new(-.27f, -.33f, s * .23f), new(.28f, .21f, s * .23f), .11f, .12f);
            Drum(amber, new(.28f, .16f, 0), .58f, .89f, Vector3.Back);
            for (int i = -4; i <= 4; i++)
                Drum(steel, new(.28f, .16f, i * .1f), .68f, .033f, Vector3.Back);
        }
        else
        {
            Box(steel, 0, -.14f, 0, .33f, .43f, .35f);
            Box(paint, 0, .22f, 0, .83f, .56f, .92f);
            for (int i = -1; i <= 1; i++)
                Box(dark, .423f, .21f, i * .28f, .04f, .33f, .2f);
            Box(amber, -.28f, .5f, 0, .07f, .012f, .91f);
        }
    }
}
