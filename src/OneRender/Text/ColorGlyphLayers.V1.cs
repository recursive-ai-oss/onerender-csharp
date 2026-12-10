using System.Buffers.Binary;

namespace OneRender.Text;

// COLR version 1 (OpenType COLR, "Paint tables"): the base glyph list, the layer list, the clip list and bounds-checked field readers.
// A damaged table reads as zeros and never throws; the painter bounds the depth and the number of nodes it follows.
internal sealed partial class ColorGlyphLayers
{
    private int _baseListOffset;
    private int _layerListOffset;
    private int _clipListOffset;

    private void ReadV1Header(ReadOnlySpan<byte> c)
    {
        if (BinaryPrimitives.ReadUInt16BigEndian(c) < 1 || c.Length < 34)
        {
            return;
        }

        _baseListOffset = Offset(BinaryPrimitives.ReadUInt32BigEndian(c[14..]));
        _layerListOffset = Offset(BinaryPrimitives.ReadUInt32BigEndian(c[18..]));
        _clipListOffset = Offset(BinaryPrimitives.ReadUInt32BigEndian(c[22..]));
    }

    private int Offset(uint v) => v == 0 || v >= (uint)_colr.Length ? 0 : (int)v;

    /// <summary>Whether the table has version 1 paint graphs.</summary>
    public bool HasPaints => _baseListOffset != 0;

    /// <summary>Finds the root paint of a base glyph in the base glyph list (binary search); false when the glyph has no paint graph.</summary>
    public bool TryGetPaint(int glyph, out int paint)
    {
        paint = 0;
        if (_baseListOffset == 0)
        {
            return false;
        }

        uint n = U32(_baseListOffset);
        long lo = 0, hi = (long)Math.Min(n, (uint)(_colr.Length / 6)) - 1;
        while (lo <= hi)
        {
            long mid = (lo + hi) >> 1;
            int at = _baseListOffset + 4 + (int)(6 * mid);
            int id = U16(at);
            if (id == glyph)
            {
                uint off = U32(at + 2);
                long abs = (long)_baseListOffset + off;
                if (off == 0 || abs >= _colr.Length)
                {
                    return false;
                }

                paint = (int)abs;
                return true;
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

    /// <summary>The number of paints in the layer list.</summary>
    public int LayerPaintCount => _layerListOffset == 0 ? 0 : (int)Math.Min(U32(_layerListOffset), (uint)(_colr.Length / 4));

    /// <summary>The offset of layer <paramref name="index"/> of the layer list; 0 when out of range or damaged.</summary>
    public int LayerPaint(long index)
    {
        if (_layerListOffset == 0 || index < 0 || index >= LayerPaintCount)
        {
            return 0;
        }

        uint off = U32(_layerListOffset + 4 + (int)(4 * index));
        long abs = (long)_layerListOffset + off;
        return off == 0 || abs >= _colr.Length ? 0 : (int)abs;
    }

    /// <summary>The clip box of a base glyph in font units (y up), when the font gives one.</summary>
    public bool TryGetClip(int glyph, out float x0, out float y0, out float x1, out float y1)
    {
        x0 = y0 = x1 = y1 = 0;
        if (_clipListOffset == 0 || U8(_clipListOffset) != 1)
        {
            return false;
        }

        uint n = Math.Min(U32(_clipListOffset + 1), (uint)(_colr.Length / 7));
        for (uint i = 0; i < n; i++)
        {
            int at = _clipListOffset + 5 + (int)(7 * i);
            if (glyph < U16(at) || glyph > U16(at + 2))
            {
                continue;
            }

            int box = _clipListOffset + U24(at + 4);
            if (box <= _clipListOffset || U8(box) is not (1 or 2))
            {
                return false;
            }

            x0 = I16(box + 1);
            y0 = I16(box + 3);
            x1 = I16(box + 5);
            y1 = I16(box + 7);
            return true;
        }

        return false;
    }

    public int U8(int at) => (uint)at < (uint)_colr.Length ? _colr.Span[at] : 0;

    public int U16(int at) => at >= 0 && at + 2 <= _colr.Length ? BinaryPrimitives.ReadUInt16BigEndian(_colr.Span[at..]) : 0;

    public int I16(int at) => at >= 0 && at + 2 <= _colr.Length ? BinaryPrimitives.ReadInt16BigEndian(_colr.Span[at..]) : 0;

    public int U24(int at) => at >= 0 && at + 3 <= _colr.Length ? (_colr.Span[at] << 16) | (_colr.Span[at + 1] << 8) | _colr.Span[at + 2] : 0;

    public uint U32(int at) => at >= 0 && at + 4 <= _colr.Length ? BinaryPrimitives.ReadUInt32BigEndian(_colr.Span[at..]) : 0;

    /// <summary>An F2Dot14 value (2 integer bits, 14 fraction bits).</summary>
    public float F2Dot14(int at) => I16(at) / 16384f;

    /// <summary>A 16.16 fixed value.</summary>
    public float Fixed(int at) => at >= 0 && at + 4 <= _colr.Length ? BinaryPrimitives.ReadInt32BigEndian(_colr.Span[at..]) / 65536f : 0f;

    /// <summary>The absolute offset of a table named by a 24-bit offset stored at <paramref name="at"/> and relative to <paramref name="origin"/>; 0 when absent or out of range.</summary>
    public int Sub24(int at, int origin)
    {
        int o = U24(at);
        long abs = (long)origin + o;
        return o == 0 || abs >= _colr.Length ? 0 : (int)abs;
    }
}
