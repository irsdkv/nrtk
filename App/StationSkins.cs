using Godot;

namespace Nrtk;

internal sealed partial class PartSkin
{
    private void Station(FrameKind frame, BodyStyle style)
    {
        if (frame == FrameKind.Handheld)
        {
            bool longBody = size.X > 2 * size.Z;
            Box(rubber, 0, -.35f, 0, .94f, .3f, .98f);
            Box(paint, 0, .105f, 0, 1, .75f, .964f);
            Box(paint.Lightened(.14f), 0, .45f, 0, .96f, .1f, .9f);
            Box(dark, -.04f, .11f, .484f, longBody ? .63f : .48f, .47f, .027f);
            Box(glass.Darkened(.35f), -.08f, .12f, .499f, .35f, .3f, .01f);
            for (int i = -2; i <= 2; i++)
                Box(dark, .497f, .07f + i * .09f, 0, .016f, .04f, .62f);
            foreach (int s in sides)
                Box(rubber, .437f * s, -.03f, 0, .05f, .93f, 1);
            Box(amber, .31f, .28f, .49f, .08f, .12f, .023f);
            return;
        }
        if (frame == FrameKind.Trailer)
        {
            Box(dark, 0, -.05f, 0, 1, .23f, .8f);
            Box(paint, .1f, .267f, 0, .8f, .46f, .79f);
            foreach (int s in sides)
            {
                Drum(rubber, new(-.12f, -.17f, .435f * s), .66f, .12f, Vector3.Back);
                Drum(trim, new(-.12f, -.17f, .495f * s), .34f, .014f, Vector3.Back);
            }
            return;
        }
        if (frame == FrameKind.Tripod)
        {
            for (int i = 0; i < 3; i++)
            {
                float a = i * Mathf.Tau / 3 + .3f;
                var foot = new Vector3(.46f * Mathf.Cos(a), -.46f, .46f * Mathf.Sin(a));
                Beam(steel, new(0, .23f, 0), foot, .044f, .042f);
                Drum(rubber, foot, .082f, .07f);
            }
            Drum(paint, new(0, .24f, 0), .189f, .19f);
        }
        else
        {
            bool array = frame == FrameKind.Array;
            Drum(dark, new(0, -.454f, 0), .84f, .092f);
            Drum(paint, new(0, -.34f, 0), .55f, .15f);
            Drum(steel, new(0, -.02f, 0), array ? .18f : .091f, .66f);
            Drum(amber, new(0, .09f, 0), array ? .208f : .14f, .027f);
            if (array)
                foreach (int s in sides)
                {
                    Beam(dark, new(0, -.13f, 0), new(.34f * s, .3f, 0), .033f, .05f);
                    Beam(dark, new(0, -.13f, 0), new(0, .3f, .34f * s), .033f, .05f);
                }
        }
        if (style == BodyStyle.Dome)
        {
            Drum(paint, new(0, .335f, 0), .83f, .176f);
            Drum(paint.Lightened(.12f), new(0, .454f, 0), .764f, .092f);
        }
        else
        {
            Box(paint, 0, .38f, 0, .58f, .226f, .58f);
            Box(amber, 0, .476f, 0, .607f, .048f, .608f);
            for (int i = -2; i <= 2; i++)
                Box(dark, .061f * i, .39f, .29f, .032f, .113f, .014f);
        }
    }

    private void Detector(Build build, int count, BodyStyle style)
    {
        if (style == BodyStyle.Dome)
        {
            Drum(dark, new(0, -.36f, 0), .98f, .28f);
            Drum(paint, new(0, .055f, 0), .93f, .55f);
            Drum(paint.Lightened(.13f), new(0, .387f, 0), .69f, .13f);
        }
        else if (build.Sensors.Any(s => s.Channel is SensorChannel.Radio or SensorChannel.Radar) || style == BodyStyle.Panel)
            Antennas(count, style);
        else
        {
            Drum(paint, new(0, -.26f, 0), .86f, .48f);
            Drum(rubber, new(0, .14f, 0), .74f, .44f);
            for (int i = -1; i <= 1; i++) Drum(trim, new(0, .14f + i * .14f, 0), .8f, .035f);
            Drum(paint, new(0, .43f, 0), .89f, .14f);
        }
        if (build.Sensors.Any(s => s.Channel is SensorChannel.Heat or SensorChannel.Visual))
        {
            Drum(dark, new(.41f, -.13f, 0), .3f, .12f, Vector3.Right);
            Drum(glass, new(.48f, -.13f, 0), .218f, .03f, Vector3.Right);
        }
    }

    private void Antennas(int count, BodyStyle style)
    {
        Box(dark, 0, -.44f, 0, .98f, .12f, .96f);
        Box(paint, 0, -.23f, 0, 1, .31f, 1);
        count = Math.Max(count, 1);
        for (int i = 0; i < count; i++)
        {
            float angle = Mathf.Tau * i / count;
            float x = count == 1 ? 0 : .33f * Mathf.Cos(angle);
            float z = count == 1 ? 0 : .33f * Mathf.Sin(angle);
            Drum(trim, new(x, -.025f, z), .18f, .12f);
            Drum(dark, new(x, .25f, z), .114f, .48f);
            if (style == BodyStyle.Panel)
                Box(paint.Lightened(.28f), x, .263f, z, .13f, .46f, count == 1 ? .91f : .47f, -angle);
            else Drum(amber, new(x, .469f, z), .13f, .062f);
        }
    }
}
