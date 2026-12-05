using OneRender.Style;
using RecursiveAI.OneHtml.Css;

namespace OneRender.Painting;

/// <summary>
/// Interpolation of two gradient stop colors in a named color space (CSS Images 4 §3.5, CSS Color 4 §12): missing components take the
/// other color's value, a hue follows the chosen method and the other components are premultiplied by alpha.
/// </summary>
internal static class GradientInterpolation
{
    /// <summary>The color at <paramref name="t"/> between two stops, as sRGB; <paramref name="space"/> is a OneHtml color space plus one.</summary>
    public static PaintColor Mix(ColorValue a, ColorValue b, byte space, int hueMethod, float t)
    {
        var target = (ColorSpace)(space - 1);
        CssColor ca = In(a, target, out byte maskA);
        CssColor cb = In(b, target, out byte maskB);
        // CSS Color 4 §12.2: a missing alpha takes the other color's alpha.
        bool alphaA = (maskA & 8) != 0, alphaB = (maskB & 8) != 0;
        double alphaFrom = alphaA ? (alphaB ? 0 : cb.Alpha) : ca.Alpha;
        double alphaTo = alphaB ? (alphaA ? 0 : ca.Alpha) : cb.Alpha;
        double aa = alphaFrom * (1 - t), ba = alphaTo * t;
        double alpha = aa + ba;
        if (alpha <= 0)
        {
            return PaintColor.Transparent;
        }

        int hueIndex = target switch
        {
            ColorSpace.Hsl or ColorSpace.Hwb => 0,
            ColorSpace.Lch or ColorSpace.Oklch => 2,
            _ => -1,
        };
        Span<double> o = stackalloc double[3];
        for (int i = 0; i < 3; i++)
        {
            bool ma = (maskA & (1 << i)) != 0;
            bool mb = (maskB & (1 << i)) != 0;
            double va = ma ? (mb ? 0 : Component(cb, i)) : Component(ca, i);
            double vb = mb ? (ma ? 0 : Component(ca, i)) : Component(cb, i);
            o[i] = i == hueIndex ? Hue(va, vb, t, hueMethod) : ((va * aa) + (vb * ba)) / alpha;
        }

        CssColor mixed = CssColor.Create(target, o[0], o[1], o[2], alpha);
        (double r, double g, double bl, double al) = mixed.ConvertTo(ColorSpace.Srgb).ToSrgb();
        // Channels are held on a grid of sixteenths of an 8-bit step, so the last bits of floating-point noise cannot decide which way a
        // value that is exactly halfway between two 8-bit levels rounds: the same color mixed from different stops comes out identical.
        return new PaintColor(Q(r), Q(g), Q(bl), Q(al));
    }

    private static float Q(double v) => (float)(Math.Round(Math.Clamp(v, 0, 1) * 4080) / 4080);

    // The color in the target space, with the components that stay missing: the analogous ones carry through the conversion (CSS Color 4
    // §12.2) and a hue that carries no information after it is missing too (§12.4).
    private static CssColor In(ColorValue c, ColorSpace target, out byte mask)
    {
        if (c.SpaceCode == 0)
        {
            // A legacy function written with `none` keeps its mask.
            CssColor plain = CssColor.Create(ColorSpace.Srgb, c.R, c.G, c.B, c.A);
            // The component bits of an hsl() or hwb() are not rgb: only its alpha counts, the converted channels already hold 0 for `none`.
            mask = (c.Missing & ColorValue.FromHslMask) != 0 ? (byte)(c.Missing & 8) : ColorInterpolation.Carry(ColorSpace.Srgb, c.Missing, target);
            if (target == ColorSpace.Srgb)
            {
                return plain;
            }

            CssColor viaSrgb = plain.ConvertTo(target);
            mask |= (byte)(viaSrgb.MissingMask & 7);
            return viaSrgb;
        }

        var space = (ColorSpace)(c.SpaceCode - 1);
        CssColor source = CssColor.Create(space, c.C1, c.C2, c.C3, c.A);
        if (space == target)
        {
            mask = c.Missing;
            return source;
        }

        CssColor converted = source.ConvertTo(target);
        mask = (byte)(ColorInterpolation.Carry(space, c.Missing, target) | (converted.MissingMask & 7));
        return converted;
    }

    private static double Component(in CssColor c, int i) => i switch { 0 => c.C1, 1 => c.C2, _ => c.C3 };

    // CSS Color 4 §12.4: the hue arc is chosen before the angles are interpolated linearly.
    private static double Hue(double a, double b, double t, int method)
    {
        a = ((a % 360) + 360) % 360;
        b = ((b % 360) + 360) % 360;
        double d = b - a;
        switch (method)
        {
            case 1: // longer
                if (d is > 0 and < 180)
                {
                    a += 360;
                }
                else if (d is > -180 and <= 0)
                {
                    b += 360;
                }

                break;
            case 2: // increasing
                if (b < a)
                {
                    b += 360;
                }

                break;
            case 3: // decreasing
                if (a < b)
                {
                    a += 360;
                }

                break;
            default: // shorter
                if (d > 180)
                {
                    a += 360;
                }
                else if (d < -180)
                {
                    b += 360;
                }

                break;
        }

        return ((a * (1 - t)) + (b * t)) % 360;
    }
}
