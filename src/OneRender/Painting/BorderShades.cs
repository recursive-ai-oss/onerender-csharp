namespace OneRender.Painting;

/// <summary>
/// The two shades of a color that <c>groove</c>, <c>ridge</c>, <c>inset</c> and <c>outset</c> borders are drawn with. CSS Backgrounds 3 §4.2
/// leaves the shades to the user agent; these follow what browsers draw, so a default button border, which is an <c>outset</c> border in
/// <c>ButtonBorder</c> (black in the light scheme), shows as light and dark grey edges rather than as a solid black frame.
/// </summary>
public static class BorderShades
{
    // The shift of the brightest channel (HSV value) from the color to its light or dark shade.
    private const float Shift = 0.33f;

    // A color this dark cannot be darkened visibly: both of its shades are made lighter instead. "Dark" is measured as in Chrome 156, read off a
    // capture of 1040 swatches: the squares of the channels weighted by Rec. 709 luminance (a pure blue of 120 is dark, a pure green of 40 is
    // not) at most 33 squared, in 0 to 255 units.
    private const float DarkLimitSquared = 33f * 33f / (255f * 255f);

    /// <summary>The light and dark shade of <paramref name="color"/>. Alpha is kept.</summary>
    /// <param name="color">The border's own color.</param>
    /// <param name="light">The shade of the edges that face the light (top and left of an <c>outset</c> border).</param>
    /// <param name="dark">The shade of the edges in shadow (bottom and right of an <c>outset</c> border).</param>
    public static void Of(PaintColor color, out PaintColor light, out PaintColor dark)
    {
        float sq = (0.2126f * color.R * color.R) + (0.7152f * color.G * color.G) + (0.0722f * color.B * color.B);
        PaintColor lit = Lighter(color);
        if (sq <= DarkLimitSquared)
        {
            light = Lighter(lit);
            dark = lit;
            return;
        }

        light = lit;
        dark = Darker(color);
    }

    // Raises the brightest channel by the shift (to 1 at most) and scales the others with it, so the hue stays.
    private static PaintColor Lighter(PaintColor c)
    {
        float v = Math.Max(c.R, Math.Max(c.G, c.B));
        if (!(v > 0f))
        {
            return new PaintColor(Shift, Shift, Shift, c.A);
        }

        float k = Math.Min(1f, v + Shift) / v;
        return new PaintColor(c.R * k, c.G * k, c.B * k, c.A);
    }

    private static PaintColor Darker(PaintColor c)
    {
        float v = Math.Max(c.R, Math.Max(c.G, c.B));
        float k = v > 0f ? Math.Max(0f, (v - Shift) / v) : 0f;
        return new PaintColor(c.R * k, c.G * k, c.B * k, c.A);
    }
}
