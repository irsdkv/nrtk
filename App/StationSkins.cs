using Godot;

namespace Nrtk;

internal sealed partial class PartSkin
{
    private void Station(FrameKind frame, BodyStyle style, Build? build = null)
    {
        int count = Math.Clamp(build?.Appearance?.Count ?? 0, 0, 32);
        if (frame == FrameKind.Handheld)
        {
            FieldCase(style, count, build?.Appearance?.Kit);
            return;
        }
        if (frame == FrameKind.Trailer)
        {
            StationTrailer();
            return;
        }

        bool array = frame == FrameKind.Array;
        bool tripod = frame == FrameKind.Tripod;
        if (tripod)
        {
            for (int i = 0; i < 3; i++)
            {
                float a = i * Mathf.Tau / 3 + .34f;
                var foot = new Vector3(.447f * Mathf.Cos(a), -.474f, .447f * Mathf.Sin(a));
                var hub = new Vector3(0, .22f, 0);
                var clamp = hub.Lerp(foot, .61f);
                Beam(dark, hub, clamp, .061f, .061f);
                Beam(trim, clamp, foot, .041f, .039f);
                Beam(steel, new(0, -.12f, 0), clamp, .026f, .021f);
                Beam(paint, hub.Lerp(foot, .51f), clamp, .081f, .075f);
                Drum(rubber, foot, .098f, .052f);
            }
            Drum(steel, new(0, -.015f, 0), .059f, .36f);
            Drum(paint, new(0, .202f, 0), .22f, .103f);
        }
        else
        {
            Plate(dark, -.457f, .086f, [new(-.42f,.29f), new(-.26f,.43f), new(.26f,.43f), new(.42f,.29f),
                new(.42f,-.29f), new(.26f,-.43f), new(-.26f,-.43f), new(-.42f,-.29f)]);
            Drum(paint, new(0, -.385f, 0), .59f, .088f);
            Drum(steel, new(0, -.237f, 0), array ? .285f : .19f, .225f);
            Drum(trim, new(0, .02f, 0), array ? .16f : .103f, .36f);
            Drum(rubber, new(0, -.13f, 0), array ? .31f : .22f, .045f);
            foreach (int s in sides)
            {
                Beam(paint, new(.32f * s, -.4f, 0), new(0, -.21f, 0), .069f, .05f);
                if (array) Beam(dark, new(0, -.1f, 0), new(0, .214f, .321f * s), .046f, .05f);
            }
        }

        // A slack cable runs between the column clamps, clear of the removable units.
        Beam(rubber, new(0, .18f, -.062f), new(.09f, .06f, -.132f), .023f, .023f);
        Beam(rubber, new(.09f, .06f, -.132f), new(.116f, -.075f, -.116f), .023f, .023f);
        Beam(rubber, new(.116f, -.075f, -.116f), new(0, -.137f, -.018f), .023f, .023f);
        Drum(dark, new(0, .192f, 0), .326f, .069f);
        Drum(amber, new(0, .22f, 0), .335f, .016f);
        if (style == BodyStyle.Dome)
        {
            Drum(steel, new(0, .259f, 0), .712f, .078f);
            Drum(paint, new(0, .351f, 0), .86f, .137f);
            Drum(paint.Lightened(.12f), new(0, .445f, 0), .807f, .057f);
            Drum(paint.Lightened(.21f), new(0, .484f, 0), .701f, .032f);
            if (array)
                for (int i = 0; i < 12; i++)
                {
                    float a = i * Mathf.Tau / 12;
                    Box(dark, .421f * Mathf.Cos(a) * Math.Min(1, size.Z / size.X), .35f,
                        .421f * Mathf.Sin(a) * Math.Min(1, size.X / size.Z), .034f, .088f, .096f, -a);
                }
            else Drum(steel, new(0, .345f, 0), .868f, .028f);
            return;
        }

        if (array && style == BodyStyle.Panel)
        {
            Plate(paint, .346f, .248f, [new(-.3f,.43f), new(.3f,.43f), new(.48f,.2f), new(.48f,-.2f),
                new(.3f,-.43f), new(-.3f,-.43f), new(-.48f,-.2f), new(-.48f,.2f)]);
            Box(rubber, 0, .343f, -.43f, .54f, .185f, .026f);
            for (int i = -3; i <= 3; i++)
                Box(paint, i * .071f, .343f, -.445f, .027f, .186f, .019f);
        }
        else
        {
            Box(steel, 0, .35f, 0, .54f, .26f, .524f);
            if (style == BodyStyle.Panel)
            {
                int panels = Math.Max(1, count);
                for (int i = 0; i < panels; i++)
                {
                    float a = Mathf.Tau * i / panels;
                    float width = panels == 1 ? .79f : Math.Min(.54f, 1.69f / panels);
                    Box(dark, .288f * Mathf.Cos(a), .349f, .288f * Mathf.Sin(a), .155f, .257f, width, -a);
                    Box(paint, .382f * Mathf.Cos(a), .349f, .382f * Mathf.Sin(a), .062f, .218f, width * .9f, -a);
                }
            }
            else
            {
                Box(paint, 0, .341f, 0, .61f, .195f, .551f);
                Box(rubber, 0, .358f, -.284f, .46f, .123f, .027f);
                for (int i = -2; i <= 2; i++)
                    Box(steel, i * .079f, .358f, -.3f, .028f, .123f, .018f);
                if (tripod && (build == null || build.Sensors.Any(s => s.Channel == SensorChannel.Sound)))
                {
                    Box(steel, 0, .31f, -.212f, .91f, .054f, .102f);
                    foreach (int s in sides)
                    {
                        Box(paint, .425f * s, .325f, -.212f, .15f, .151f, .159f);
                        Box(trim, .425f * s, .402f, -.212f, .138f, .018f, .149f);
                    }
                }
            }
        }
        Box(dark, 0, .466f, 0, .638f, .043f, .6f);
        Box(paint.Lightened(.16f), 0, .49f, 0, .61f, .02f, .582f);
    }

    private void FieldCase(BodyStyle style, int count, KitKind? kit)
    {
        bool slim = size.X > 2 * size.Z;
        Plate(paint, -.01f, .88f, [new(-.48f,.34f), new(-.392f,.45f), new(.392f,.45f), new(.48f,.34f),
            new(.48f,-.34f), new(.392f,-.45f), new(-.392f,-.45f), new(-.48f,-.34f)]);
        Box(steel, 0, .435f, 0, .8f, .108f, .824f);
        Box(paint.Lightened(.1f), 0, .487f, 0, .76f, .026f, .78f);
        Box(rubber, 0, -.451f, 0, .79f, .098f, .868f);
        foreach (int s in sides)
        {
            Box(rubber, s * .43f, 0, 0, .13f, .94f, .818f);
            Box(paint, s * .453f, .015f, 0, .089f, .765f, .74f);
            Box(steel, s * .385f, .061f, .414f, .041f, .846f, .093f);
            for (int i = -2; i <= 2; i++)
                Box(rubber, s * .495f, .028f + i * .112f, 0, .01f, .053f, .524f);
        }
        Box(rubber, 0, .053f, .462f, .69f, .638f, .043f);
        if (style == BodyStyle.Panel || kit == KitKind.Jammer)
        {
            for (int i = -4; i <= 4; i++)
                Box(paint, .064f * i, .062f, .481f, .037f, .55f, .031f);
            Box(amber, .252f, .052f, .494f, .037f, .257f, .01f);
            return;
        }
        if (size.X < .18f)
        {
            Box(new("233c42"), -.09f, .065f, .485f, .438f, .491f, .019f);
            Box(new("75b4ac"), -.09f, .084f, .495f, .39f, .342f, .005f);
            for (int i = 0; i < 4; i++)
                Box(dark, -.216f + i * .067f, .038f, .498f, .039f, .158f, .004f);
            Drum(steel, new(.223f, .065f, .475f), .425f, .025f, Vector3.Back);
            Drum(amber, new(.223f, .065f, .49f), .274f, .016f, Vector3.Back);
            return;
        }
        Box(steel, -.1f, .068f, .48f, .43f, .508f, .018f);
        Box(new("10373e"), -.1f, .068f, .49f, .38f, .427f, .009f);
        Box(trim, -.184f, .211f, .494f, .155f, .021f, .009f);
        bool large = size.X > .3f;
        for (int i = 0; i < 6; i++)
        {
            float h = large ? .09f + .1f * (1 + Mathf.Cos(i * 2.8f)) : .046f + .033f * (i + 1);
            Box(large ? amber : glass, -.23f + i * .05f, -.08f + h / 2, .495f, .028f, h, .009f);
        }
        if (count > 1 || !slim)
            for (int row = -1; row <= 1; row++)
                foreach (int s in sides)
                    Box(row == 1 && s == 1 ? amber : trim, .222f + s * .042f, .063f + row * .157f,
                        .488f, .064f, .094f, .022f);
        else
        {
            Box(amber, .222f, .212f, .484f, .105f, .089f, .021f);
            for (int i = 0; i < 3; i++)
                Box(paint.Lightened(.26f), .222f, .038f - i * .087f, .484f, .133f, .033f, .022f);
        }
        foreach (int s in sides)
            Box(trim, s * .306f, -.185f, .483f, .021f, .041f, .014f);
    }

    private void StationTrailer()
    {
        Box(dark, 0, -.05f, 0, 1, .23f, .8f);
        Box(paint, 0, .255f, 0, .96f, .421f, .765f);
        Box(paint.Lightened(.12f), 0, .471f, 0, .974f, .058f, .79f);
        foreach (int s in sides)
        {
            Drum(rubber, new(-.12f, -.09f, .435f * s), .82f, .094f, Vector3.Back);
            Drum(trim, new(-.12f, -.09f, .485f * s), .474f, .02f, Vector3.Back);
            Drum(dark, new(-.12f, -.09f, .495f * s), .26f, .009f, Vector3.Back);
            Box(steel, -.12f, .374f, .439f * s, .176f, .085f, .122f);
            for (int i = 0; i < 3; i++)
            {
                float x = .079f + .15f * i;
                Box(rubber, x, .236f, s * .387f, .14f, .331f, .013f);
                Box(paint, x, .236f, s * .398f, .125f, .25f, .019f);
                Box(trim, x, .281f, s * .409f, .049f, .047f, .014f);
            }
            Box(amber, -.426f, .226f, s * .39f, .045f, .137f, .026f);
            Box(steel, .369f, -.28f, .319f * s, .034f, .406f, .044f);
            Box(dark, .369f, -.478f, .319f * s, .052f, .044f, .092f);
        }
    }

    private void Detector(Build build, int count, BodyStyle style)
    {
        bool optics = build.Sensors.Any(s => s.Channel is SensorChannel.Heat or SensorChannel.Visual);
        if (style == BodyStyle.Dome)
        {
            Drum(dark, new(0, -.36f, 0), .98f, .28f);
            Drum(paint, new(0, .055f, 0), .93f, .55f);
            Drum(paint.Lightened(.13f), new(0, .387f, 0), .69f, .13f);
        }
        else if (build.Sensors.Any(s => s.Channel is SensorChannel.Radio or SensorChannel.Radar))
            Antennas(count, style);
        else
        {
            Drum(paint, new(0, -.26f, 0), .86f, .48f);
            Drum(rubber, new(0, .14f, 0), .74f, .44f);
            for (int i = -1; i <= 1; i++) Drum(trim, new(0, .14f + i * .14f, 0), .8f, .035f);
            Drum(paint, new(0, .43f, 0), .89f, .14f);
        }
        if (!optics) return;
        Drum(rubber, new(.399f, -.1f, 0), .526f, .155f, Vector3.Right);
        Drum(trim, new(.471f, -.1f, 0), .389f, .04f, Vector3.Right);
        Drum(glass.Darkened(.25f), new(.494f, -.1f, 0), .306f, .012f, Vector3.Right);
    }

    private void Antennas(int count, BodyStyle style)
    {
        Box(dark, 0, -.44f, 0, .98f, .12f, .96f);
        Box(paint, 0, -.23f, 0, .852f, .31f, 1);
        count = Math.Max(1, count);
        for (int i = 0; i < count; i++)
        {
            float angle = Mathf.Tau * i / count;
            float x = count == 1 ? 0 : .304f * Mathf.Cos(angle);
            float z = count == 1 ? 0 : .304f * Mathf.Sin(angle);
            Drum(trim, new(x, -.025f, z), .18f, .12f);
            Drum(dark, new(x, .25f, z), .114f, .48f);
            if (style == BodyStyle.Panel)
                Box(paint.Lightened(.28f), x, .263f, z, .13f, .46f, count == 1 ? .91f : .47f, -angle);
            else Drum(amber, new(x, .469f, z), .13f, .062f);
        }
    }
}
