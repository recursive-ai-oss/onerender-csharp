using RecursiveAI.OneHtml.Css;

namespace OneRender.Style;

/// <summary>
/// Color interpolation as CSS Color 4 §12 describes it, for transitions and animations (default space Oklab, §12.? "interpolating
/// colors in animations") and the helpers gradients share: which components are analogous across spaces, so a <c>none</c> carries
/// forward through a conversion (§12.2), and the allocation-free sRGB ↔ Oklab conversion the animation sampler needs on every frame.
/// </summary>
internal static class ColorInterpolation
{
    // CSS Color 4 §4.4.1: components of different spaces that are analogous. Each returns a group number; equal numbers are analogous.
    // 1-3 red, green, blue; 4-6 x, y, z; 7 lightness; 8 and 9 a and b; 10 chroma or saturation; 11 hue; 12 whiteness; 13 blackness.
    internal static int Group(ColorSpace space, int index) => space switch
    {
        ColorSpace.Srgb or ColorSpace.SrgbLinear or ColorSpace.DisplayP3 or ColorSpace.A98Rgb or ColorSpace.ProphotoRgb or ColorSpace.Rec2020 => 1 + index,
        ColorSpace.XyzD50 or ColorSpace.XyzD65 => 4 + index,
        ColorSpace.Lab or ColorSpace.Oklab => index == 0 ? 7 : 7 + index,
        ColorSpace.Lch or ColorSpace.Oklch => index switch { 0 => 7, 1 => 10, _ => 11 },
        ColorSpace.Hsl => index switch { 0 => 11, 1 => 10, _ => 7 },
        _ => index == 0 ? 11 : 11 + index, // hwb: hue, whiteness, blackness
    };

    /// <summary>
    /// The components of <paramref name="target"/> that are missing after converting a color in <paramref name="source"/> whose missing
    /// components are <paramref name="mask"/> (bit 0 to 2; bit 3, alpha, is kept): the analogous ones, §12.2. The others take a value
    /// from the conversion.
    /// </summary>
    internal static byte Carry(ColorSpace source, byte mask, ColorSpace target)
    {
        if (source == target)
        {
            return mask;
        }

        int result = mask & 8;
        for (int j = 0; j < 3; j++)
        {
            if ((mask & (1 << j)) == 0)
            {
                continue;
            }

            int group = Group(source, j);
            for (int i = 0; i < 3; i++)
            {
                if (Group(target, i) == group)
                {
                    result |= 1 << i;
                }
            }
        }

        return (byte)result;
    }

    // ---- animation: legacy sRGB colors mix in premultiplied sRGB, everything else in Oklab ----

    /// <summary>
    /// The color between two at progress <paramref name="t"/> (not clamped: the result is clamped to what the space can hold). Two legacy
    /// colors (hex, names, comma or plain <c>rgb()</c> without <c>none</c>) mix premultiplied in sRGB; any other pair mixes premultiplied
    /// in Oklab and the result keeps its Oklab components, so it serializes as <c>oklab()</c> (CSS Color 4 §12, §13.3).
    /// </summary>
    internal static ColorValue Lerp(in ColorValue a, in ColorValue b, double t)
    {
        if (a.SpaceCode == 0 && b.SpaceCode == 0 && a.Missing == 0 && b.Missing == 0)
        {
            return LerpSrgb(a, b, t);
        }

        Oklab pa = ToOklab(a);
        Oklab pb = ToOklab(b);
        bool alphaA = (pa.Mask & 8) != 0, alphaB = (pb.Mask & 8) != 0;
        double aa = alphaA ? (alphaB ? 0 : pb.Alpha) : pa.Alpha;
        double ab = alphaB ? (alphaA ? 0 : pa.Alpha) : pb.Alpha;
        double alpha = Math.Clamp(Lerp(aa, ab, t), 0, 1);
        int missing = (alphaA && alphaB) ? 8 : 0;
        Span<double> o = stackalloc double[3];
        for (int i = 0; i < 3; i++)
        {
            bool ma = (pa.Mask & (1 << i)) != 0, mb = (pb.Mask & (1 << i)) != 0;
            if (ma && mb)
            {
                missing |= 1 << i;
                continue;
            }

            double va = ma ? pb[i] : pa[i];
            double vb = mb ? pa[i] : pb[i];
            o[i] = alpha > 0 ? Lerp(va * aa, vb * ab, t) / alpha : Lerp(va, vb, t);
        }

        double l = Math.Clamp(o[0], 0, 1); // CSS Color 4 §9.3: the lightness of oklab() is limited to 0..100%
        (float r, float g, float bl) = OklabToSrgb(l, o[1], o[2]);
        return new ColorValue(r, g, bl, (float)alpha, (byte)((int)ColorSpace.Oklab + 1), (float)l, (float)o[1], (float)o[2], (byte)missing);
    }

    private static double Lerp(double x, double y, double t) => x + ((y - x) * t);

    private static ColorValue LerpSrgb(in ColorValue a, in ColorValue b, double t)
    {
        double aa = a.A, ab = b.A;
        double alpha = Math.Clamp(Lerp(aa, ab, t), 0, 1);
        if (alpha <= 0)
        {
            return new ColorValue(0, 0, 0, 0);
        }

        return new ColorValue(
            Chan(Lerp(a.R * aa, b.R * ab, t) / alpha),
            Chan(Lerp(a.G * aa, b.G * ab, t) / alpha),
            Chan(Lerp(a.B * aa, b.B * ab, t) / alpha),
            (float)alpha);
    }

    private static float Chan(double v) => (float)Math.Clamp(v, 0, 1);

    private struct Oklab
    {
        public double L, A, B, Alpha;
        public byte Mask;

        public readonly double this[int i] => i switch { 0 => L, 1 => A, _ => B };
    }

    private static Oklab ToOklab(in ColorValue c)
    {
        var o = new Oklab { Alpha = c.A, Mask = (byte)(c.Missing & 8) };
        if (c.SpaceCode == 0)
        {
            // A legacy color holds its sRGB channels; a `none` component written in rgb() is already 0 there and not analogous to Oklab.
            SrgbToOklab(c.R, c.G, c.B, out o.L, out o.A, out o.B);
            return o;
        }

        var space = (ColorSpace)(c.SpaceCode - 1);
        switch (space)
        {
            case ColorSpace.Oklab:
                o.L = c.C1;
                o.A = c.C2;
                o.B = c.C3;
                o.Mask = c.Missing;
                break;
            case ColorSpace.Srgb:
                SrgbToOklab(c.C1, c.C2, c.C3, out o.L, out o.A, out o.B);
                break;
            default:
                // Other spaces take the general conversion, which allocates; animating them is not a zero-allocation path.
                CssColor converted = CssColor.Create(space, c.C1, c.C2, c.C3, c.A).ConvertTo(ColorSpace.Oklab);
                o.L = converted.C1;
                o.A = converted.C2;
                o.B = converted.C3;
                o.Mask = (byte)(Carry(space, c.Missing, ColorSpace.Oklab) | (converted.MissingMask & 7));
                break;
        }

        return o;
    }

    // The same matrices and order as OneHtml's conversion (sRGB -> linear -> XYZ D65 -> LMS -> cube root -> Oklab), so the numbers agree.
    private static void SrgbToOklab(double r, double g, double b, out double l, out double a, out double bb)
    {
        double lr = ToLinear(r), lg = ToLinear(g), lb = ToLinear(b);
        double x = (0.41239079926595934 * lr) + (0.357584339383878 * lg) + (0.1804807884018343 * lb);
        double y = (0.21263900587151027 * lr) + (0.715168678767756 * lg) + (0.07219231536073371 * lb);
        double z = (0.01933081871559182 * lr) + (0.11919477979462598 * lg) + (0.9505321522496607 * lb);
        double lc = Math.Cbrt((0.8190224379967030 * x) + (0.3619062600528904 * y) + (-0.1288737815209879 * z));
        double mc = Math.Cbrt((0.0329836539323885 * x) + (0.9292868615863434 * y) + (0.0361446663506424 * z));
        double sc = Math.Cbrt((0.0481771893596242 * x) + (0.2642395317527308 * y) + (0.6335478284694309 * z));
        l = (0.2104542683093140 * lc) + (0.7936177747023054 * mc) + (-0.0040720430116193 * sc);
        a = (1.9779985324311684 * lc) + (-2.4285922420485799 * mc) + (0.4505937096174110 * sc);
        bb = (0.0259040424655478 * lc) + (0.7827717124575296 * mc) + (-0.8086757549230774 * sc);
    }

    // Out-of-gamut results are clipped per channel for painting; the Oklab components stay as mixed, and serialization uses them.
    private static (float R, float G, float B) OklabToSrgb(double l, double a, double b)
    {
        double lc = l + (0.3963377773761749 * a) + (0.2158037573099136 * b);
        double mc = l + (-0.1055613458156586 * a) + (-0.0638541728258133 * b);
        double sc = l + (-0.0894841775298119 * a) + (-1.2914855480194092 * b);
        double lc3 = lc * lc * lc, mc3 = mc * mc * mc, sc3 = sc * sc * sc;
        double x = (1.2268798758459243 * lc3) + (-0.5578149944602171 * mc3) + (0.2813910456659647 * sc3);
        double y = (-0.0405757452148008 * lc3) + (1.1122868032803170 * mc3) + (-0.0717110580655164 * sc3);
        double z = (-0.0763729366746601 * lc3) + (-0.4214933324022432 * mc3) + (1.5869240198367816 * sc3);
        double r = (3.2409699419045226 * x) + (-1.537383177570094 * y) + (-0.4986107602930034 * z);
        double g = (-0.9692436362808796 * x) + (1.8759675015077202 * y) + (0.04155505740717559 * z);
        double bl = (0.05563007969699366 * x) + (-0.20397695888897652 * y) + (1.0569715142428786 * z);
        return (Chan(FromLinear(r)), Chan(FromLinear(g)), Chan(FromLinear(bl)));
    }

    private static double ToLinear(double v)
    {
        double s = v < 0 ? -1 : 1;
        double a = Math.Abs(v);
        return a <= 0.04045 ? v / 12.92 : s * Math.Pow((a + 0.055) / 1.055, 2.4);
    }

    private static double FromLinear(double v)
    {
        double s = v < 0 ? -1 : 1;
        double a = Math.Abs(v);
        return a > 0.0031308 ? s * ((1.055 * Math.Pow(a, 1 / 2.4)) - 0.055) : 12.92 * v;
    }
}
