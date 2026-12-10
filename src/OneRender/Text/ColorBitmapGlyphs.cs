using System.Buffers.Binary;
using OneFont;

namespace OneRender.Text;

/// <summary>
/// One color glyph stored as an embedded PNG in a font's <c>CBDT</c>/<c>CBLC</c> tables (the format of Noto Color Emoji), with the
/// metrics that place it. All lengths are in bitmap pixels of the strike it came from; multiply by <c>fontSize / Ppem</c> to get CSS px.
/// </summary>
/// <param name="Png">The PNG file for the glyph. A view into the font's table; valid as long as the font data is.</param>
/// <param name="Width">The bitmap width in pixels.</param>
/// <param name="Height">The bitmap height in pixels.</param>
/// <param name="BearingX">The distance from the pen position to the bitmap's left edge, in bitmap pixels (positive right).</param>
/// <param name="BearingY">The distance from the baseline to the bitmap's top edge, in bitmap pixels (positive up).</param>
/// <param name="Ppem">The em size of the strike in pixels (the bitmap pixels per em).</param>
public readonly record struct ColorBitmapGlyph(ReadOnlyMemory<byte> Png, int Width, int Height, int BearingX, int BearingY, int Ppem)
{
    /// <summary>The encoding of <see cref="Png"/>: <see cref="ColorBitmapFormat.Png"/> for <c>CBDT</c> glyphs, PNG or JPEG for <c>sbix</c> glyphs. The property keeps its name for compatibility; it holds the encoded image bytes either way.</summary>
    public ColorBitmapFormat Format { get; init; }
}

/// <summary>The encoding of the image bytes of a <see cref="ColorBitmapGlyph"/>.</summary>
public enum ColorBitmapFormat
{
    /// <summary>A PNG file.</summary>
    Png = 0,

    /// <summary>A JPEG (JFIF) file.</summary>
    Jpeg = 1,
}

/// <summary>
/// Reads color bitmap glyphs (OpenType <c>CBLC</c> locations and <c>CBDT</c> data, image formats 17 and 18 with PNG data, and Apple's
/// <c>sbix</c> strikes with PNG or JPEG data) out of a font. Fonts without those tables, and glyphs without a bitmap, simply have none. Every offset is range-checked; a damaged table
/// yields no glyph, never an exception.
/// </summary>
public static class ColorBitmapGlyphs
{
    private const int MaxStrikes = 64;
    private const int MaxSubtables = 1 << 16;

    /// <summary>Tells whether the font has color bitmap tables, so a text backend can skip the per-glyph lookup for ordinary fonts.</summary>
    /// <param name="face">The font face.</param>
    /// <returns>True when both <c>CBDT</c> and <c>CBLC</c> are present, or the font has an <c>sbix</c> table.</returns>
    public static bool HasBitmaps(FontFace face)
    {
        ArgumentNullException.ThrowIfNull(face);
        return (face.HasTable("CBLC") && face.HasTable("CBDT")) || face.HasTable("sbix");
    }

    /// <summary>Finds the bitmap for a glyph in the largest strike that has one.</summary>
    /// <param name="face">The font face.</param>
    /// <param name="glyphId">The glyph id.</param>
    /// <param name="glyph">The bitmap and its metrics when found.</param>
    /// <returns>True when the font has a PNG bitmap for the glyph.</returns>
    public static bool TryGet(FontFace face, int glyphId, out ColorBitmapGlyph glyph)
    {
        return TryGet(face, glyphId, 0, out glyph);
    }

    /// <summary>Finds the bitmap for a glyph in the strike that suits a size: the smallest strike at least as large as the size, else the largest.</summary>
    /// <param name="face">The font face.</param>
    /// <param name="glyphId">The glyph id.</param>
    /// <param name="targetPpem">The size in device pixels per em the glyph is drawn at (font size times the scale to the device). 0 or less picks the largest strike.</param>
    /// <param name="glyph">The bitmap and its metrics when found.</param>
    /// <returns>True when the font has a bitmap for the glyph. <c>CBDT</c> is tried first, then <c>sbix</c>.</returns>
    public static bool TryGet(FontFace face, int glyphId, double targetPpem, out ColorBitmapGlyph glyph)
    {
        ArgumentNullException.ThrowIfNull(face);
        if (TryGet(face.GetTable("CBLC"), face.GetTable("CBDT"), glyphId, targetPpem, out glyph))
        {
            return true;
        }

        return face.HasTable("sbix") && TrySbix(face.GetTable("sbix"), face.GlyphCount, glyphId, targetPpem, 0, out glyph);
    }

    /// <summary>Finds the bitmap for a glyph in the largest strike that has one, from the raw bytes of the two tables.</summary>
    /// <param name="cblc">The <c>CBLC</c> table (bitmap locations).</param>
    /// <param name="cbdt">The <c>CBDT</c> table (bitmap data).</param>
    /// <param name="glyphId">The glyph id.</param>
    /// <param name="glyph">The bitmap and its metrics when found; its <see cref="ColorBitmapGlyph.Png"/> is a view of <paramref name="cbdt"/>.</param>
    /// <returns>True when the tables hold a PNG bitmap for the glyph. Damaged tables never throw; they just have no glyph.</returns>
    public static bool TryGet(ReadOnlyMemory<byte> cblc, ReadOnlyMemory<byte> cbdt, int glyphId, out ColorBitmapGlyph glyph) => TryGet(cblc, cbdt, glyphId, 0, out glyph);

    private static bool Better(int ppem, int best, double target)
    {
        if (best < 0)
        {
            return true;
        }

        if (target <= 0 || best < target)
        {
            return ppem > best;
        }

        return ppem >= target && ppem < best;
    }

    private static bool TryGet(ReadOnlyMemory<byte> cblc, ReadOnlyMemory<byte> cbdt, int glyphId, double target, out ColorBitmapGlyph glyph)
    {
        glyph = default;
        if (glyphId is < 0 or > 0xFFFF)
        {
            return false;
        }

        ReadOnlyMemory<byte> dataMem = cbdt;
        ReadOnlySpan<byte> loc = cblc.Span;
        ReadOnlySpan<byte> data = dataMem.Span;
        if (loc.Length < 8 || data.Length < 4)
        {
            return false;
        }

        uint numSizes = BinaryPrimitives.ReadUInt32BigEndian(loc[4..]);
        if (numSizes > MaxStrikes)
        {
            numSizes = MaxStrikes;
        }

        // The strike with the most pixels per em that holds the glyph, so scaling only ever shrinks the bitmap.
        int bestPpem = -1;
        for (int s = 0; s < numSizes; s++)
        {
            int rec = 8 + (s * 48);
            if (rec + 48 > loc.Length)
            {
                break;
            }

            int ppem = loc[rec + 44];
            int first = BinaryPrimitives.ReadUInt16BigEndian(loc[(rec + 40)..]);
            int last = BinaryPrimitives.ReadUInt16BigEndian(loc[(rec + 42)..]);
            if (!Better(ppem, bestPpem, target) || glyphId < first || glyphId > last)
            {
                continue;
            }

            if (TryStrike(loc, data, dataMem, rec, glyphId, ppem, out ColorBitmapGlyph g))
            {
                glyph = g;
                bestPpem = ppem;
            }
        }

        return bestPpem >= 0;
    }

    private static bool TryStrike(ReadOnlySpan<byte> loc, ReadOnlySpan<byte> data, ReadOnlyMemory<byte> dataMem, int rec, int glyphId, int ppem, out ColorBitmapGlyph glyph)
    {
        glyph = default;
        long arrayOffset = BinaryPrimitives.ReadUInt32BigEndian(loc[rec..]);
        uint count = BinaryPrimitives.ReadUInt32BigEndian(loc[(rec + 8)..]);
        if (count > MaxSubtables)
        {
            return false;
        }

        for (uint i = 0; i < count; i++)
        {
            long e = arrayOffset + (i * 8L);
            if (e + 8 > loc.Length)
            {
                return false;
            }

            int first = BinaryPrimitives.ReadUInt16BigEndian(loc[(int)e..]);
            int last = BinaryPrimitives.ReadUInt16BigEndian(loc[(int)(e + 2)..]);
            if (glyphId < first || glyphId > last)
            {
                continue;
            }

            long sub = arrayOffset + BinaryPrimitives.ReadUInt32BigEndian(loc[(int)(e + 4)..]);
            if (sub + 8 > loc.Length)
            {
                return false;
            }

            int indexFormat = BinaryPrimitives.ReadUInt16BigEndian(loc[(int)sub..]);
            int imageFormat = BinaryPrimitives.ReadUInt16BigEndian(loc[(int)(sub + 2)..]);
            long imageBase = BinaryPrimitives.ReadUInt32BigEndian(loc[(int)(sub + 4)..]);
            int n = glyphId - first;
            long start;
            long end;
            switch (indexFormat)
            {
                case 1: // 32-bit offsets
                    {
                        long o = sub + 8 + (n * 4L);
                        if (o + 8 > loc.Length)
                        {
                            return false;
                        }

                        start = BinaryPrimitives.ReadUInt32BigEndian(loc[(int)o..]);
                        end = BinaryPrimitives.ReadUInt32BigEndian(loc[(int)(o + 4)..]);
                        break;
                    }

                case 3: // 16-bit offsets
                    {
                        long o = sub + 8 + (n * 2L);
                        if (o + 4 > loc.Length)
                        {
                            return false;
                        }

                        start = BinaryPrimitives.ReadUInt16BigEndian(loc[(int)o..]);
                        end = BinaryPrimitives.ReadUInt16BigEndian(loc[(int)(o + 2)..]);
                        break;
                    }

                default:
                    return false;
            }

            if (end <= start)
            {
                return false; // an empty slot: this glyph has no bitmap here
            }

            long at = imageBase + start;
            long length = end - start;
            if (at < 0 || at + length > data.Length)
            {
                return false;
            }

            return ReadImage(data, dataMem, (int)at, (int)length, imageFormat, ppem, out glyph);
        }

        return false;
    }

    private static bool ReadImage(ReadOnlySpan<byte> data, ReadOnlyMemory<byte> dataMem, int at, int length, int imageFormat, int ppem, out ColorBitmapGlyph glyph)
    {
        glyph = default;
        int metrics;
        int height;
        int width;
        int bearingX;
        int bearingY;
        switch (imageFormat)
        {
            case 17: // smallGlyphMetrics (5 bytes) then the PNG length
                metrics = 5;
                if (length < metrics + 4)
                {
                    return false;
                }

                height = data[at];
                width = data[at + 1];
                bearingX = (sbyte)data[at + 2];
                bearingY = (sbyte)data[at + 3];
                break;
            case 18: // bigGlyphMetrics (8 bytes) then the PNG length
                metrics = 8;
                if (length < metrics + 4)
                {
                    return false;
                }

                height = data[at];
                width = data[at + 1];
                bearingX = (sbyte)data[at + 2];
                bearingY = (sbyte)data[at + 3];
                break;
            default:
                return false;
        }

        uint pngLength = BinaryPrimitives.ReadUInt32BigEndian(data[(at + metrics)..]);
        int pngAt = at + metrics + 4;
        if (pngLength == 0 || pngLength > length - metrics - 4 || width == 0 || height == 0 || ppem == 0)
        {
            return false;
        }

        glyph = new ColorBitmapGlyph(dataMem.Slice(pngAt, (int)pngLength), width, height, bearingX, bearingY, ppem);
        return true;
    }

    // ---- sbix (Apple Color Emoji): strikes of PNG or JPEG images, each placed by an origin offset ------------------------------------

    /// <summary>Finds the bitmap for a glyph in an <c>sbix</c> table, from the raw bytes of the table.</summary>
    /// <param name="sbix">The <c>sbix</c> table.</param>
    /// <param name="glyphCount">The number of glyphs in the font (from <c>maxp</c>).</param>
    /// <param name="glyphId">The glyph id.</param>
    /// <param name="targetPpem">The size in device pixels per em; 0 or less picks the largest strike.</param>
    /// <param name="glyph">The bitmap and its metrics when found; a view of <paramref name="sbix"/>.</param>
    /// <returns>True when the table holds a PNG or JPEG for the glyph. Damaged tables never throw; they just have no glyph.</returns>
    public static bool TryGetSbix(ReadOnlyMemory<byte> sbix, int glyphCount, int glyphId, double targetPpem, out ColorBitmapGlyph glyph) =>
        TrySbix(sbix, glyphCount, glyphId, targetPpem, 0, out glyph);

    private static bool TrySbix(ReadOnlyMemory<byte> table, int glyphCount, int glyphId, double target, int depth, out ColorBitmapGlyph glyph)
    {
        glyph = default;
        ReadOnlySpan<byte> t = table.Span;
        if (t.Length < 8 || glyphId < 0 || glyphId >= glyphCount || depth > 2)
        {
            return false;
        }

        uint strikes = BinaryPrimitives.ReadUInt32BigEndian(t[4..]);
        if (strikes > MaxStrikes)
        {
            strikes = MaxStrikes;
        }

        int best = -1;
        for (uint s = 0; s < strikes; s++)
        {
            long so = 8 + (4L * s);
            if (so + 4 > t.Length)
            {
                break;
            }

            long strike = BinaryPrimitives.ReadUInt32BigEndian(t[(int)so..]);
            long entry = strike + 4 + (4L * glyphId);
            if (strike + 4 > t.Length || entry + 8 > t.Length)
            {
                continue;
            }

            int ppem = BinaryPrimitives.ReadUInt16BigEndian(t[(int)strike..]);
            if (ppem == 0 || !Better(ppem, best, target))
            {
                continue;
            }

            long start = strike + BinaryPrimitives.ReadUInt32BigEndian(t[(int)entry..]);
            long end = strike + BinaryPrimitives.ReadUInt32BigEndian(t[(int)(entry + 4)..]);
            if (end - start < 8 || start < 0 || end > t.Length)
            {
                continue; // no image for the glyph in this strike
            }

            int originX = BinaryPrimitives.ReadInt16BigEndian(t[(int)start..]);
            int originY = BinaryPrimitives.ReadInt16BigEndian(t[(int)(start + 2)..]);
            uint kind = BinaryPrimitives.ReadUInt32BigEndian(t[(int)(start + 4)..]);
            ReadOnlyMemory<byte> data = table.Slice((int)start + 8, (int)(end - start - 8));
            if (kind == 0x64757065 && data.Length >= 2)
            {
                // 'dupe': the image of another glyph of the same strike.
                int other = BinaryPrimitives.ReadUInt16BigEndian(data.Span);
                if (other != glyphId && TrySbixStrike(table, glyphCount, other, (int)strike, ppem, out ColorBitmapGlyph dup))
                {
                    glyph = dup;
                    best = ppem;
                }

                continue;
            }

            if (TryImage(data, kind, originX, originY, ppem, out ColorBitmapGlyph g))
            {
                glyph = g;
                best = ppem;
            }
        }

        return best >= 0;
    }

    private static bool TrySbixStrike(ReadOnlyMemory<byte> table, int glyphCount, int glyphId, int strike, int ppem, out ColorBitmapGlyph glyph)
    {
        glyph = default;
        ReadOnlySpan<byte> t = table.Span;
        long entry = strike + 4 + (4L * glyphId);
        if (glyphId >= glyphCount || entry + 8 > t.Length)
        {
            return false;
        }

        long start = strike + (long)BinaryPrimitives.ReadUInt32BigEndian(t[(int)entry..]);
        long end = strike + (long)BinaryPrimitives.ReadUInt32BigEndian(t[(int)(entry + 4)..]);
        if (end - start < 8 || start < 0 || end > t.Length)
        {
            return false;
        }

        return TryImage(table.Slice((int)start + 8, (int)(end - start - 8)), BinaryPrimitives.ReadUInt32BigEndian(t[(int)(start + 4)..]), BinaryPrimitives.ReadInt16BigEndian(t[(int)start..]), BinaryPrimitives.ReadInt16BigEndian(t[(int)(start + 2)..]), ppem, out glyph);
    }

    // 'png ' and 'jpg ' images. The size comes from the image header; the origin offset is the bottom left corner of the image.
    private static bool TryImage(ReadOnlyMemory<byte> data, uint kind, int originX, int originY, int ppem, out ColorBitmapGlyph glyph)
    {
        glyph = default;
        ReadOnlySpan<byte> d = data.Span;
        int w, h;
        ColorBitmapFormat format;
        if (kind == 0x706E6720)
        {
            if (d.Length < 24 || d[0] != 0x89 || d[1] != 0x50)
            {
                return false;
            }

            w = (int)BinaryPrimitives.ReadUInt32BigEndian(d[16..]);
            h = (int)BinaryPrimitives.ReadUInt32BigEndian(d[20..]);
            format = ColorBitmapFormat.Png;
        }
        else if (kind == 0x6A706720)
        {
            if (!JpegSize(d, out w, out h))
            {
                return false;
            }

            format = ColorBitmapFormat.Jpeg;
        }
        else
        {
            return false; // 'tiff' and 'mask' are not drawn
        }

        if (w is <= 0 or > 16384 || h is <= 0 or > 16384)
        {
            return false;
        }

        glyph = new ColorBitmapGlyph(data, w, h, originX, originY + h, ppem) { Format = format };
        return true;
    }

    private static bool JpegSize(ReadOnlySpan<byte> d, out int w, out int h)
    {
        w = h = 0;
        if (d.Length < 4 || d[0] != 0xFF || d[1] != 0xD8)
        {
            return false;
        }

        int i = 2;
        while (i + 4 <= d.Length)
        {
            if (d[i] != 0xFF)
            {
                return false;
            }

            int marker = d[i + 1];
            if (marker == 0xFF)
            {
                i++;
                continue;
            }

            int len = BinaryPrimitives.ReadUInt16BigEndian(d[(i + 2)..]);
            if (marker is >= 0xC0 and <= 0xCF and not (0xC4 or 0xC8 or 0xCC))
            {
                if (i + 9 > d.Length)
                {
                    return false;
                }

                h = BinaryPrimitives.ReadUInt16BigEndian(d[(i + 5)..]);
                w = BinaryPrimitives.ReadUInt16BigEndian(d[(i + 7)..]);
                return true;
            }

            i += 2 + len;
        }

        return false;
    }
}
