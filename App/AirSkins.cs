using Godot;

namespace Nrtk;

internal sealed partial class PartSkin
{
    private void Aircraft(FrameKind frame, int count, BodyStyle style)
    {
        if (frame is FrameKind.Wing or FrameKind.Vtol)
        {
            Airplane(frame == FrameKind.Vtol, count, style);
            return;
        }
        bool helicopter = frame == FrameKind.Helicopter;
        if (style == BodyStyle.Open)
        {
            Box(dark, 0, -.29f, 0, .44f, .25f, .43f);
            foreach (int s in sides)
                foreach (int t in sides)
                    Box(steel, s * .19f, .08f, t * .18f, .04f, .72f, .04f);
        }
        else
        {
            float length = style == BodyStyle.Enclosed ? .35f : .25f;
            Plate(paint, -.06f, .86f,
                [new(-.24f, .12f), new(-.1f,.23f), new(.16f,.23f), new(length,.12f),
                    new(length,-.12f), new(.16f,-.23f), new(-.1f,-.23f), new(-.24f,-.12f)]);
            Box(dark, length, -.03f, 0, .03f, .28f, .21f);
            Box(amber, length + .015f, .1f, 0, .012f, .097f, .19f);
        }
        Box(paint.Lightened(.12f), 0, .43f, 0, .45f, .14f, .45f);
        if (helicopter)
        {
            Box(paint, -.35f, .11f, 0, .3f, .2f, .09f);
            Box(dark, -.45f, .15f, 0, .09f, .68f, .035f);
            Box(amber, -.45f, .46f, 0, .09f, .06f, .04f);
            Box(paint, -.4f, .18f, 0, .1f, .06f, .37f);
            Rotor(.045f, 0, .43f, .48f, -.48f, false);
            return;
        }
        bool coaxial = style == BodyStyle.Coaxial;
        int arms = count == 0 ? 4 : coaxial ? Math.Max(1, count / 2) : count;
        float r = arms > 6 ? .114f : arms > 4 ? .143f : .162f;
        for (int i = 0; i < arms; i++)
        {
            float angle = (i + .5f) * Mathf.Tau / arms;
            float spread = arms == 4 ? .466f : .49f - r;
            float x = Mathf.Cos(angle) * spread, z = Mathf.Sin(angle) * spread;
            Beam(dark, new(0, -.15f, 0), new(x, -.06f, z), .054f, .18f);
            Beam(paint, new(0, -.03f, 0), new(x, .06f, z), .041f, .09f);
            Rotor(x, z, r, .32f, angle + .46f, style == BodyStyle.Enclosed);
            if (coaxial) Rotor(x, z, r, -.38f, angle - .36f, false);
        }
    }

    private void Rotor(float x, float z, float radius, float y, float angle, bool guard)
    {
        var hub = new Vector3(x, y, z);
        float length = radius * Math.Min(size.X, size.Z);
        Vector3 tip = new(length * Mathf.Cos(angle) / size.X, 0, length * Mathf.Sin(angle) / size.Z);
        Drum(steel, new(x, y / 2, z), radius * .43f, Math.Abs(y));
        if (guard) Drum(dark, hub, radius * 2, .067f, inner: .96f);
        Beam(amber, hub - tip, hub + tip, radius * .13f, .042f);
        Beam(rubber, hub - tip * .86f, hub + tip * .86f, radius * .18f, .054f);
        Drum(trim, hub, radius * .29f, .09f);
    }

    private void Airplane(bool vtol, int count, BodyStyle style)
    {
        bool delta = style == BodyStyle.FlyingWing;
        bool twin = style == BodyStyle.TwinBoom;
        Plate(paint, -.02f, .86f, [new(-.4f,.04f), new(-.19f,.095f), new(.27f,.095f),
            new(.44f,.048f), new(.49f,0), new(.44f,-.048f), new(.27f,-.095f),
            new(-.19f,-.095f), new(-.4f,-.04f)]);
        Box(paint.Lightened(.1f), 0, .45f, 0, .7f, .1f, .2f);
        Box(dark, .39f, .22f, 0, .095f, .28f, .098f);
        if (delta)
        {
            Plate(paint, .04f, .22f, [new(-.36f,.5f), new(-.19f,.5f), new(.42f,0),
                new(-.19f,-.5f), new(-.36f,-.5f)]);
        }
        else
        {
            Plate(paint, .04f, .21f, [new(-.12f,.5f), new(.06f,.5f), new(.24f,0),
                new(.06f,-.5f), new(-.12f,-.5f)]);
            Box(paint, -.405f, .08f, 0, .153f, .16f, twin ? .52f : .338f);
            if (!twin) Box(paint, -.414f, .29f, 0, .13f, .42f, .024f);
        }
        foreach (int s in sides)
        {
            Box(amber, delta ? -.265f : -.02f, .047f, .477f * s, .162f, .244f, .025f);
            if (twin)
            {
                Box(steel, -.213f, -.08f, .197f * s, .49f, .21f, .024f);
                Box(paint, -.41f, .23f, .197f * s, .133f, .51f, .02f);
            }
            if (!vtol) continue;
            Box(steel, .02f, .13f, s * .292f, .658f, .21f, .032f);
            Rotor(.34f, .292f * s, .135f, .37f, s * .72f, false);
            if (count != 3) Rotor(-.3f, .292f * s, .135f, .37f, s * 1.21f, false);
        }
        if (vtol && count == 3) Rotor(-.407f, 0, .124f, .44f, 1.13f, false);
    }
}
