using System.Buffers.Binary;
using System.Runtime.CompilerServices;
using OneFont;

namespace OneRender.Text;

/// <summary>
/// The colour glyphs of a face (OpenType <c>COLR</c> with <c>CPAL</c>): version 0 base glyphs made of coloured layer glyphs, each taking its
/// colour from the selected palette or from the text colour, and version 1 paint graphs (see the other part of this class). Tables are read once per face and answer by binary search.
/// </summary>
internal sealed partial class ColorGlyphLayers
{
    private static readonly ConditionalWeakTable<FontFace, ColorGlyphLayers?> Cache = new();

    private readonly ReadOnlyMemory<byte> _colr;
    private readonly ReadOnlyMemory<byte> _cpal;
    private readonly int _baseCount;
    private readonly int _baseOffset;
    private readonly int _layerOffset;
    private readonly int _layerCount;
    private readonly int _entryCount;
    private readonly int _paletteCount;
    private readonly int _colorOffset;
    private readonly int _typesOffset;

    private ColorGlyphLayers(ReadOnlyMemory<byte> colr, ReadOnlyMemory<byte> cpal)
    {
        _colr = colr;
        _cpal = cpal;
        ReadOnlySpan<byte> c = colr.Span;
        _baseCount = BinaryPrimitives.ReadUInt16BigEndian(c[2..]);
        _baseOffset = (int)BinaryPrimitives.ReadUInt32BigEndian(c[4..]);
        _layerOffset = (int)BinaryPrimitives.ReadUInt32BigEndian(c[8..]);
        _layerCount = BinaryPrimitives.ReadUInt16BigEndian(c[12..]);
        ReadV1Header(c);
        ReadOnlySpan<byte> p = cpal.Span;
        int version = BinaryPrimitives.ReadUInt16BigEndian(p);
        _entryCount = BinaryPrimitives.ReadUInt16BigEndian(p[2..]);
        _paletteCount = BinaryPrimitives.ReadUInt16BigEndian(p[4..]);
        _colorOffset = (int)BinaryPrimitives.ReadUInt32BigEndian(p[8..]);
        _typesOffset = version >= 1 && p.Length >= 12 + (2 * _paletteCount) + 12 ? (int)BinaryPrimitives.ReadUInt32BigEndian(p[(12 + (2 * _paletteCount))..]) : 0;
    }

    /// <summary>The layers of a face, or null when it has no usable <c>COLR</c> (version 0 records) and <c>CPAL</c>.</summary>
    public static ColorGlyphLayers? For(FontFace face)
    {
        if (Cache.TryGetValue(face, out ColorGlyphLayers? known))
        {
            return known;
        }

        ColorGlyphLayers? made = null;
        ReadOnlyMemory<byte> colr = face.GetTable("COLR");
        ReadOnlyMemory<byte> cpal = face.GetTable("CPAL");
        if (colr.Length >= 14 && cpal.Length >= 12 && BinaryPrimitives.ReadUInt16BigEndian(colr.Span) <= 1)
        {
            var candidate = new ColorGlyphLayers(colr, cpal);
            if (candidate.Fits())
            {
                made = candidate;
            }
        }

        Cache.AddOrUpdate(face, made);
        return made;
    }

    // Every offset the tables name lies inside them, so reads below cannot run off the end.
    private bool Fits() =>
        _baseOffset >= 0 && _layerOffset >= 0 && _colorOffset >= 0 && _paletteCount > 0
        && (long)_baseOffset + (6L * _baseCount) <= _colr.Length && (long)_layerOffset + (4L * _layerCount) <= _colr.Length
        && 12L + (2L * _paletteCount) <= _cpal.Length && _colorOffset <= _cpal.Length
        && (_typesOffset == 0 || (long)_typesOffset + (4L * _paletteCount) <= _cpal.Length);

    /// <summary>The number of palettes.</summary>
    public int PaletteCount => _paletteCount;

    /// <summary>The number of colours in a palette.</summary>
    public int EntryCount => _entryCount;

    /// <summary>The first palette usable on a light (<paramref name="dark"/> false) or dark background, or 0 when the font marks none.</summary>
    public int FirstPaletteFor(bool dark)
    {
        if (_typesOffset == 0)
        {
            return 0;
        }

        uint want = dark ? 2u : 1u;
        ReadOnlySpan<byte> p = _cpal.Span;
        for (int i = 0; i < _paletteCount; i++)
        {
            if ((BinaryPrimitives.ReadUInt32BigEndian(p[(_typesOffset + (4 * i))..]) & want) != 0)
            {
                return i;
            }
        }

        return 0;
    }

    /// <summary>One colour of a palette as straight RGBA bytes; false when the palette or entry does not exist.</summary>
    public bool TryGetColor(int palette, int entry, out byte r, out byte g, out byte b, out byte a)
    {
        r = g = b = a = 0;
        if ((uint)palette >= (uint)_paletteCount || (uint)entry >= (uint)_entryCount)
        {
            return false;
        }

        ReadOnlySpan<byte> p = _cpal.Span;
        int first = BinaryPrimitives.ReadUInt16BigEndian(p[(12 + (2 * palette))..]);
        int at = _colorOffset + (4 * (first + entry));
        if (at < 0 || at + 4 > p.Length)
        {
            return false;
        }

        b = p[at];
        g = p[at + 1];
        r = p[at + 2];
        a = p[at + 3];
        return true;
    }

    /// <summary>Finds the layers of a base glyph: the index of its first layer record and how many there are.</summary>
    public bool TryGetLayers(int glyph, out int firstLayer, out int count)
    {
        firstLayer = count = 0;
        ReadOnlySpan<byte> c = _colr.Span;
        int lo = 0, hi = _baseCount - 1;
        while (lo <= hi)
        {
            int mid = (lo + hi) >> 1;
            int at = _baseOffset + (6 * mid);
            int id = BinaryPrimitives.ReadUInt16BigEndian(c[at..]);
            if (id == glyph)
            {
                firstLayer = BinaryPrimitives.ReadUInt16BigEndian(c[(at + 2)..]);
                count = BinaryPrimitives.ReadUInt16BigEndian(c[(at + 4)..]);
                return count > 0 && firstLayer + count <= _layerCount;
            }

            if (id < glyph)
            {
                lo = mid + 1;
            }
            else
            {
                hi = mid - 1;
            }
        }

        return false;
    }

    /// <summary>One layer record: the glyph to draw and the palette entry to colour it with (0xFFFF for the text colour).</summary>
    public void GetLayer(int layer, out int glyph, out int paletteEntry)
    {
        ReadOnlySpan<byte> c = _colr.Span;
        int at = _layerOffset + (4 * layer);
        glyph = BinaryPrimitives.ReadUInt16BigEndian(c[at..]);
        paletteEntry = BinaryPrimitives.ReadUInt16BigEndian(c[(at + 2)..]);
    }
}
