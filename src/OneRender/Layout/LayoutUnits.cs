namespace OneRender.Layout;

/// <summary>
/// The 1/64 px grid the reference browser keeps layout geometry on. Lengths that come out of a computation are put on this grid before they are added up, so that sums of many such lengths agree with it to the last
/// bit instead of drifting by a fraction of a pixel per line. The grid is a convention; see <c>docs/layout-conventions.md</c>.
/// </summary>
internal static class LayoutUnits
{
    private const double Scale = 64;

    /// <summary>Rounds toward negative infinity to a multiple of 1/64 px.</summary>
    /// <param name="v">A length in px.</param>
    /// <returns>The largest multiple of 1/64 that is not above <paramref name="v"/>.</returns>
    internal static double Floor(double v) => Math.Floor(v * Scale) / Scale;

    /// <summary>
    /// A margin, padding, gap or height written as a length or percentage, cut toward zero to a multiple of 1/64 px. A value a
    /// rounding error short of a step (2.4 × 10 in binary) still reaches it.
    /// </summary>
    /// <param name="v">A length in px; NaN and infinity pass through.</param>
    /// <returns>The length on the grid.</returns>
    internal static double Cut(double v) => Math.Truncate((v * Scale) + Math.CopySign(1e-6, v)) / Scale;

    /// <summary>
    /// The line height a length or percentage <c>line-height</c> gives: the nearest multiple of 1/64 px, halves up. 22.4 px is 1434/64 px.
    /// </summary>
    /// <param name="v">The line height in px.</param>
    /// <returns>The line height on the grid.</returns>
    internal static double LengthLineHeight(double v) => Math.Round(v * Scale, MidpointRounding.AwayFromZero) / Scale;

    /// <summary>
    /// The line height a number <c>line-height</c> gives. The font size is rounded to the nearest 1/64 px, the number is taken as a percentage
    /// in single precision, and their product, in single precision too, is cut to the grid. So 1.5 × 11.9 px is 1143/64 px, where the same
    /// 17.85 px written as a length is 1142/64 px, and 1.4736842105 × 19 px is 28 px although the exact product falls just short of it.
    /// </summary>
    /// <param name="factor">The number.</param>
    /// <param name="fontSize">The used font size in px.</param>
    /// <returns>The line height in px.</returns>
    internal static double NumberLineHeight(double factor, double fontSize)
    {
        float percent = (float)(factor * 100);
        float size = (float)(Math.Round(fontSize * Scale, MidpointRounding.AwayFromZero) / Scale);
        return Floor((float)((float)(percent * size) / 100f));
    }
}
