using System.Buffers.Binary;
using OneFont;

namespace OneRender.Text;

/// <summary>
/// Reads the glyph documents of an OpenType <c>SVG </c> table: SVG documents that draw glyphs in colour (Twemoji-style fonts). A document
/// serves a range of glyph ids; inside it the element with id <c>glyph</c> followed by the glyph id is the glyph's drawing, in font units with
/// y pointing down and the origin at the glyph's pen position. Every offset is range-checked; a damaged table yields no document.
/// </summary>
public static class SvgGlyphs
{
    private const int MaxDocuments = 1 << 16;

    /// <summary>Tells whether the font has an <c>SVG </c> table.</summary>
    /// <param name="face">The font face.</param>
    /// <returns>True when the table is present.</returns>
    public static bool HasDocuments(FontFace face)
    {
        ArgumentNullException.ThrowIfNull(face);
        return face.HasTable("SVG ");
    }

    /// <summary>Finds the document that draws a glyph.</summary>
    /// <param name="face">The font face.</param>
    /// <param name="glyphId">The glyph id.</param>
    /// <param name="document">The document's bytes as stored: plain UTF-8 SVG, or gzip-compressed when <paramref name="compressed"/> is true. A view into the font's table.</param>
    /// <param name="compressed">Whether the document is gzip-compressed (it starts with the gzip signature).</param>
    /// <returns>True when a document covers the glyph.</returns>
    public static bool TryGetDocument(FontFace face, int glyphId, out ReadOnlyMemory<byte> document, out bool compressed)
    {
        ArgumentNullException.ThrowIfNull(face);
        return TryGetDocument(face.GetTable("SVG "), glyphId, out document, out compressed);
    }

    /// <summary>Finds the document that draws a glyph, from the raw bytes of the <c>SVG </c> table.</summary>
    /// <param name="table">The <c>SVG </c> table.</param>
    /// <param name="glyphId">The glyph id.</param>
    /// <param name="document">The document's bytes as stored; a view into <paramref name="table"/>.</param>
    /// <param name="compressed">Whether the document is gzip-compressed.</param>
    /// <returns>True when a document covers the glyph. A damaged table never throws; it has no document.</returns>
    public static bool TryGetDocument(ReadOnlyMemory<byte> table, int glyphId, out ReadOnlyMemory<byte> document, out bool compressed)
    {
        document = default;
        compressed = false;
        ReadOnlySpan<byte> t = table.Span;
        if (t.Length < 10 || glyphId < 0 || glyphId > 0xFFFF)
        {
            return false;
        }

        long list = BinaryPrimitives.ReadUInt32BigEndian(t[2..]);
        if (list + 2 > t.Length)
        {
            return false;
        }

        int n = Math.Min(BinaryPrimitives.ReadUInt16BigEndian(t[(int)list..]), MaxDocuments);
        int lo = 0, hi = n - 1;
        while (lo <= hi)
        {
            int mid = (lo + hi) >> 1;
            long at = list + 2 + (12L * mid);
            if (at + 12 > t.Length)
            {
                return false;
            }

            int start = BinaryPrimitives.ReadUInt16BigEndian(t[(int)at..]);
            int end = BinaryPrimitives.ReadUInt16BigEndian(t[(int)(at + 2)..]);
            if (glyphId < start)
            {
                hi = mid - 1;
            }
            else if (glyphId > end)
            {
                lo = mid + 1;
            }
            else
            {
                long off = list + BinaryPrimitives.ReadUInt32BigEndian(t[(int)(at + 4)..]);
                long len = BinaryPrimitives.ReadUInt32BigEndian(t[(int)(at + 8)..]);
                if (len < 4 || off < 0 || off + len > t.Length)
                {
                    return false;
                }

                document = table.Slice((int)off, (int)len);
                compressed = t[(int)off] == 0x1F && t[(int)off + 1] == 0x8B;
                return true;
            }
        }

        return false;
    }
}
