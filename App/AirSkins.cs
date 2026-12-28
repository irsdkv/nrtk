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
        if (frame == FrameKind.Helicopter)
        {
            Helicopter();
            Blades(.064f, 0, .43f, new(.29f, .43f), .255f);
            return;
        }

        bool open = style is BodyStyle.Open or BodyStyle.Coaxial;
        if (open)
        {
            Box(dark, 0, -.34f, 0, .43f, .25f, .32f);
            foreach (int s in sides)
                foreach (int t in sides)
                    Box(steel, s * .16f, .07f, t * .13f, .04f, .68f, .04f);
        }
        else
        {
            Plate(paint, -.08f, .79f,
                [new(-.24f,.1f), new(-.1f,.18f), new(.18f,.17f), new(.34f,.09f),
                    new(.34f,-.09f), new(.18f,-.17f), new(-.1f,-.18f), new(-.24f,-.1f)]);
            Box(dark, .34f, -.08f, 0, .04f, .33f, .17f);
            if (style == BodyStyle.Dome) Drum(paint.Lightened(.22f), new(0, .32f, 0), .34f, .34f);
        }
        Plate(paint.Lightened(.12f), .36f, .21f,
            [new(-.23f,.12f), new(-.16f,.16f), new(.21f,.16f), new(.3f,.08f),
                new(.3f,-.08f), new(.21f,-.16f), new(-.16f,-.16f), new(-.23f,-.12f)]);
        Box(amber, .294f, .35f, 0, .035f, .24f, .16f);

        bool paired = style == BodyStyle.Coaxial;
        int arms = count == 0 ? 4 : paired ? Math.Max(1, count / 2) : count;
        float radius = arms > 6 ? .13f : arms > 4 ? .15f : .18f;
        float spread = arms == 4 ? .443f : arms == 8 ? .39f : .49f - radius;
        for (int i = 0; i < arms; i++)
        {
            float angle = (i + .5f) * Mathf.Tau / arms;
            float x = Mathf.Cos(angle) * spread, z = Mathf.Sin(angle) * spread;
            Beam(dark, new(0, -.15f, 0), new(x, -.02f, z), .057f, .16f);
            Beam(paint, new(0, -.035f, 0), new(x, .085f, z), .039f, .08f);
            Rotor(x, z, radius, .42f, angle + 1.46f, style == BodyStyle.Enclosed);
            if (paired) Rotor(x, z, radius, -.41f, angle + .25f);
        }
    }

    private void Rotor(float x, float z, float radius, float y, float angle, bool guard = false)
    {
        float length = radius * Math.Min(size.X, size.Z);
        var tip = new Vector2(length * Mathf.Cos(angle) / size.X, length * Mathf.Sin(angle) / size.Z);
        if (y > 0)
        {
            // Brace both the full ring and the short guards from the motor below the blades.
            Vector3 Rim(float a) => new(x + length * Mathf.Cos(a) / size.X, y - .06f, z + length * Mathf.Sin(a) / size.Z);
            if (guard) Drum(steel, new(x, y - .06f, z), radius * 2, .058f, inner: .94f);
            foreach (int side in sides)
            {
                float middle = angle + side * Mathf.Pi / 2;
                Beam(steel, new(x, y - .18f, z), Rim(middle), radius * .067f, .034f);
                if (guard) continue;
                for (int i = -2; i < 2; ++i)
                    Beam(steel, Rim(middle + i * .37f), Rim(middle + (i + 1) * .37f), radius * .061f, .028f);
            }
        }
        Blades(x, z, y, tip, radius);
    }

    private void Blades(float x, float z, float y, Vector2 tip, float radius)
    {
        Drum(dark, new(x, y / 2, z), radius * .47f, Math.Abs(y));
        Drum(amber, new(x, y, z), radius * .31f, .13f);
        // A narrow root, broad swept blade and contrasting end remain distinct from the arm below.
        foreach (int side in sides)
        {
            var along = tip * side;
            var across = new Vector2(-along.Y, along.X);
            Vector2 P(float u, float v) => new Vector2(x, z) + along * u + across * v;
            Plate(rubber, y, .055f,
                [P(.08f,.056f), P(.59f,.17f), P(.77f,.15f), P(.81f,-.09f), P(.38f,-.12f), P(.08f,-.056f)]);
            Plate(amber, y, .055f, [P(.77f,.15f), P(.95f,.12f), P(.99f,-.05f), P(.81f,-.09f)]);
        }
    }

    private void Helicopter()
    {
        Plate(paint, -.1f, .72f,
            [new(-.23f,.13f), new(.04f,.26f), new(.26f,.24f), new(.45f,.11f), new(.48f,0),
                new(.45f,-.11f), new(.26f,-.24f), new(.04f,-.26f), new(-.23f,-.13f)]);
        Plate(dark, .19f, .23f,
            [new(.17f,.216f), new(.28f,.208f), new(.442f,.09f), new(.46f,0),
                new(.442f,-.09f), new(.28f,-.208f), new(.17f,-.216f)]);
        Box(paint, -.32f, .04f, 0, .35f, .18f, .08f);
        Box(paint, -.398f, .13f, 0, .084f, .066f, .46f);
        Fin(0);
        Box(dark, -.437f, .25f, -.055f, .044f, .1f, .11f);
        Beam(rubber, new(-.475f, .043f, -.105f), new(-.397f, .458f, -.105f), .03f, .027f);
    }

    private void HelicopterDrive()
    {
        // The struts straddle the cargo bay and the rails stay below the sliding load.
        foreach (int side in sides)
        {
            float z = side * .26f;
            Box(paint, .02f, -.485f, z, .56f, .03f, .042f);
            Beam(paint, new(.297f, -.481f, z), new(.352f, -.437f, z), .041f, .03f);
            foreach (int end in sides)
                Beam(steel, new(end * .169f, -.04f, z * .44f), new(end * .216f, -.48f, z), .031f, .038f);
        }
        Drum(steel, new(.064f, .084f, 0), .18f, .16f);
        Blades(.064f, 0, .43f, new(.29f, .43f), .255f);
    }

    private void Fin(float z)
    {
        Vector3 a = new(-.488f, .09f, z), b = new(-.31f, .09f, z),
            c = new(-.416f, .48f, z), d = new(-.488f, .48f, z);
        var w = Vector3.Back * .014f;
        Quad(paint, a + w, b + w, c + w, d + w);
        Quad(paint, d - w, c - w, b - w, a - w);
        Quad(steel, b - w, c - w, c + w, b + w);
        Quad(steel, d - w, a - w, a + w, d + w);
        Box(amber, -.452f, .48f, z, .074f, .04f, .03f);
    }

    private void Airplane(bool vtol, int count, BodyStyle style)
    {
        bool delta = style == BodyStyle.FlyingWing;
        bool twin = style == BodyStyle.TwinBoom;
        Plate(paint, -.09f, .72f,
            [new(-.43f, .024f), new(-.05f,.076f), new(.24f,.087f), new(.4f,.059f), new(.495f,0),
                new(.4f,-.059f), new(.24f,-.087f), new(-.05f,-.076f), new(-.43f,-.024f)]);
        Plate(paint.Lightened(.13f), .3f, .29f,
            [new(-.225f,.022f), new(.14f,.076f), new(.31f,.056f), new(.393f,0),
                new(.31f,-.056f), new(.14f,-.076f), new(-.225f,-.022f)]);
        Plate(dark, .205f, .176f,
            [new(.32f,.065f), new(.422f,.042f), new(.48f,0), new(.422f,-.042f), new(.32f,-.065f)]);
        if (!delta)
        {
            float span = twin ? .26f : .19f;
            Plate(paint, .08f, .12f, [new(-.49f,span), new(-.413f,span), new(-.29f,0),
                new(-.413f,-span), new(-.49f,-span)]);
        }
        foreach (int s in sides)
        {
            float x = delta ? -.325f : -.065f;
            // Each half is convex, including the swept trailing edge of a flying wing.
            Vector2[] panel = [new(delta ? -.21f : -.14f, 0), new(x-.058f,.48f*s),
                new(x+.05f,.48f*s), new(delta ? .46f : .255f,0)];
            if (s < 0) Array.Reverse(panel);
            Plate(paint, .055f, delta ? .25f : .17f, panel);
            Box(amber, x, .055f, .489f * s, .116f, .19f, .022f);
            Box(steel, x, .055f, .462f * s, .12f, .18f, .016f);
            if (twin)
            {
                Box(steel, -.206f, .012f, .197f * s, .51f, .14f, .025f);
                Fin(.197f * s);
            }
            else if (!delta)
            {
                Beam(paint, new(-.414f, .088f, .094f * s), new(-.45f, .408f, .174f * s), .071f, .04f);
                Box(amber, -.45f, .41f, .174f * s, .074f, .055f, .041f);
            }
            if (!vtol) continue;
            bool three = count == 3;
            Box(steel, three ? .178f : .008f, .13f, s * .28f, three ? .32f : .65f, .21f, .033f);
            Rotor(.326f, .28f * s, .157f, .42f, s * .99f);
            if (!three) Rotor(-.307f, .28f * s, .157f, .42f, s * 1.37f);
        }
        if (vtol && count == 3) Rotor(-.362f, 0, .127f, .43f, 1.35f);
    }
}
