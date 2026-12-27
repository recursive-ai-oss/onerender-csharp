using OneRender.Text;
using Rgba32 = OneImage.Rgba32;

namespace OneRender.Image;

/// <summary>
/// The memory this package keeps for the whole process so that later drawings are faster: working arrays of the effects (filters,
/// masks, shadows, projections), built glyph outlines, parsed fonts, the font provider each thread shares, and hyphenation patterns.
/// All of it can be made again. See <c>docs/memory.md</c>.
/// </summary>
/// <remarks>Every member is safe to use from any thread, also while other threads draw.</remarks>
public static class ImageMemory
{
    private const long DefaultEffectArrayLimit = 48 << 20;

    private static long s_effectArrayLimit = DefaultEffectArrayLimit;
    private static long s_glyphOutlineLimit = GlyphPathCache.MaxBytes;

    /// <summary>
    /// The most bytes of effect working arrays kept between drawings, for each of the three element types (so three times this in all).
    /// An array larger than half of it is not kept. Default 48 MiB (50,331,648), which is also the largest value; 0 keeps none.
    /// Setting it drops the arrays kept now.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">The value is negative or above the default.</exception>
    public static long EffectArrayLimit
    {
        get => Interlocked.Read(ref s_effectArrayLimit);
        set
        {
            ArgumentOutOfRangeException.ThrowIfNegative(value);
            ArgumentOutOfRangeException.ThrowIfGreaterThan(value, DefaultEffectArrayLimit);
            Interlocked.Exchange(ref s_effectArrayLimit, value);
            ClearEffectArrays();
        }
    }

    /// <summary>
    /// The most bytes of built glyph outlines kept, counted approximately. Default 24 MiB (25,165,824), which is also the largest value;
    /// 0 keeps none, and every drawing of text then builds its outlines again. Setting it drops the outlines kept now.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">The value is negative or above the default.</exception>
    public static long GlyphOutlineLimit
    {
        get => Interlocked.Read(ref s_glyphOutlineLimit);
        set
        {
            ArgumentOutOfRangeException.ThrowIfNegative(value);
            ArgumentOutOfRangeException.ThrowIfGreaterThan(value, GlyphPathCache.MaxBytes);
            Interlocked.Exchange(ref s_glyphOutlineLimit, value);
            GlyphPathCache.Clear();
        }
    }

    /// <summary>
    /// Lets go of everything listed on this class, so that the next garbage collection can free it. Call it when the system reports
    /// memory pressure or the application leaves the screen. Pictures drawn afterwards, or at the same time, are the same; the first
    /// ones take longer. A drawing under way keeps what it is using until it ends.
    /// </summary>
    /// <remarks>
    /// What an object the caller holds keeps (a page, a display list, an <see cref="ImageStore"/>, a <see cref="TextFontProvider"/>)
    /// is not touched: it goes when that object is dropped. A provider of <see cref="FontProviders.ForCurrentThread"/> that the caller
    /// has added fonts or settings to is kept. The call collects no garbage itself.
    /// </remarks>
    public static void Trim()
    {
        ClearEffectArrays();
        GlyphPathCache.Clear();
        FontProviders.ReleaseShared();
        Rasterizer.ReleaseSvgFonts();
        SvgSystemFonts.Release();
        SvgElementGeometry.ReleaseFonts();
        PatternHyphenator.ReleaseBuiltInPatterns();
    }

    private static void ClearEffectArrays()
    {
        EffectArrays<byte>.Clear();
        EffectArrays<float>.Clear();
        EffectArrays<Rgba32>.Clear();
    }
}
