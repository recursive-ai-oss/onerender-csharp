using System.IO;
using System.Buffers.Binary;
using OneFont;

namespace OneRender.Pdf;

/// <summary>
/// The font tables of one instance of a variable TrueType font, as a static font: simple glyphs written from the instance's outlines,
/// advances and side bearings from the instance, and the header fields that depend on them. A PDF font program has no variation
/// tables, so the embedded file is the instance itself; the shipped font data is not touched.
/// </summary>
internal static class SfntInstance
{
    /// <summary>Whether the face is a variable font at an instance other than its default.</summary>
    public static bool IsNonDefault(FontFace face)
    {
        if (!face.IsVariable)
        {
            return false;
        }

        foreach (float c in face.GetNormalizedCoordinates())
        {
            if (c != 0f)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Replaces the outline, metric and header tables in <paramref name="tables"/> with the instance's. False when the outlines cannot be written (cubic curves).</summary>
    public static bool Replace(FontFace face, List<(string Tag, ReadOnlyMemory<byte> Data)> tables)
    {
        int n = face.GlyphCount;
        if (face.IsCff || n <= 0 || n > 65535)
        {
            return false;
        }

        var glyf = new MemoryStream();
        var loca = new byte[(n + 1) * 4];
        var hmtx = new byte[n * 4];
        var sink = new ContourSink();
        int xMin = int.MaxValue, yMin = int.MaxValue, xMax = int.MinValue, yMax = int.MinValue;
        for (int g = 0; g < n; g++)
        {
            BinaryPrimitives.WriteUInt32BigEndian(loca.AsSpan(g * 4), (uint)glyf.Length);
            sink.Reset();
            face.GetOutline(g).Write(sink);
            if (sink.Unsupported)
            {
                return false;
            }

            int lsb = face.GetLeftSideBearing(g);
            if (sink.WriteGlyph(glyf, out int gx0, out int gy0, out int gx1, out int gy1))
            {
                lsb = gx0;
                xMin = Math.Min(xMin, gx0);
                yMin = Math.Min(yMin, gy0);
                xMax = Math.Max(xMax, gx1);
                yMax = Math.Max(yMax, gy1);
            }

            while ((glyf.Length & 3) != 0)
            {
                glyf.WriteByte(0);
            }

            BinaryPrimitives.WriteUInt16BigEndian(hmtx.AsSpan(g * 4), (ushort)Math.Clamp(face.GetAdvance(g), 0, 65535));
            BinaryPrimitives.WriteInt16BigEndian(hmtx.AsSpan((g * 4) + 2), (short)Math.Clamp(lsb, short.MinValue, short.MaxValue));
        }

        BinaryPrimitives.WriteUInt32BigEndian(loca.AsSpan(n * 4), (uint)glyf.Length);
        if (xMin == int.MaxValue)
        {
            xMin = yMin = xMax = yMax = 0;
        }

        for (int i = tables.Count - 1; i >= 0; i--)
        {
            string tag = tables[i].Tag;
            switch (tag)
            {
                case "cvt ":
                case "fpgm":
                case "prep":
                    tables.RemoveAt(i); // the glyph programs they serve are gone
                    break;
                case "glyf":
                    tables[i] = (tag, glyf.ToArray());
                    break;
                case "loca":
                    tables[i] = (tag, loca);
                    break;
                case "hmtx":
                    tables[i] = (tag, hmtx);
                    break;
                case "hhea":
                    {
                        byte[] hhea = tables[i].Data.ToArray();
                        if (hhea.Length >= 36)
                        {
                            BinaryPrimitives.WriteUInt16BigEndian(hhea.AsSpan(34), (ushort)n);
                        }

                        tables[i] = (tag, hhea);
                        break;
                    }

                case "head":
                    {
                        byte[] head = tables[i].Data.ToArray();
                        if (head.Length >= 54)
                        {
                            BinaryPrimitives.WriteInt16BigEndian(head.AsSpan(36), (short)Math.Clamp(xMin, short.MinValue, short.MaxValue));
                            BinaryPrimitives.WriteInt16BigEndian(head.AsSpan(38), (short)Math.Clamp(yMin, short.MinValue, short.MaxValue));
                            BinaryPrimitives.WriteInt16BigEndian(head.AsSpan(40), (short)Math.Clamp(xMax, short.MinValue, short.MaxValue));
                            BinaryPrimitives.WriteInt16BigEndian(head.AsSpan(42), (short)Math.Clamp(yMax, short.MinValue, short.MaxValue));
                            BinaryPrimitives.WriteInt16BigEndian(head.AsSpan(50), 1); // indexToLocFormat: 32-bit offsets
                        }

                        tables[i] = (tag, head);
                        break;
                    }
            }
        }

        return true;
    }

    // Collects the contours of one outline as TrueType points (on-curve flag per point) and writes a simple glyph.
    private sealed class ContourSink : IOutlineSink
    {
        private readonly List<int> _x = [];
        private readonly List<int> _y = [];
        private readonly List<bool> _on = [];
        private readonly List<int> _ends = [];
        private int _contourStart;

        public bool Unsupported { get; private set; }

        public void Reset()
        {
            _x.Clear();
            _y.Clear();
            _on.Clear();
            _ends.Clear();
            _contourStart = 0;
            Unsupported = false;
        }

        private void Add(float x, float y, bool on)
        {
            _x.Add((int)MathF.Round(x));
            _y.Add((int)MathF.Round(y));
            _on.Add(on);
        }

        public void MoveTo(float x, float y)
        {
            CloseContour();
            Add(x, y, true);
        }

        public void LineTo(float x, float y) => Add(x, y, true);

        public void QuadTo(float cx, float cy, float x, float y)
        {
            Add(cx, cy, false);
            Add(x, y, true);
        }

        public void CubicTo(float c1x, float c1y, float c2x, float c2y, float x, float y) => Unsupported = true;

        public void Close() => CloseContour();

        private void CloseContour()
        {
            int count = _x.Count - _contourStart;
            if (count <= 0)
            {
                return;
            }

            // A contour that returns to its first point does not repeat it: TrueType closes the loop itself.
            int last = _x.Count - 1;
            if (count > 1 && _on[last] && _x[last] == _x[_contourStart] && _y[last] == _y[_contourStart])
            {
                _x.RemoveAt(last);
                _y.RemoveAt(last);
                _on.RemoveAt(last);
                count--;
            }

            if (count < 2)
            {
                _x.RemoveRange(_contourStart, count);
                _y.RemoveRange(_contourStart, count);
                _on.RemoveRange(_contourStart, count);
                return;
            }

            _ends.Add(_x.Count - 1);
            _contourStart = _x.Count;
        }

        public bool WriteGlyph(MemoryStream to, out int xMin, out int yMin, out int xMax, out int yMax)
        {
            CloseContour();
            xMin = yMin = xMax = yMax = 0;
            if (_ends.Count == 0)
            {
                return false;
            }

            xMin = int.MaxValue;
            yMin = int.MaxValue;
            xMax = int.MinValue;
            yMax = int.MinValue;
            int points = _ends[^1] + 1;
            for (int i = 0; i < points; i++)
            {
                xMin = Math.Min(xMin, _x[i]);
                xMax = Math.Max(xMax, _x[i]);
                yMin = Math.Min(yMin, _y[i]);
                yMax = Math.Max(yMax, _y[i]);
            }

            byte[] w = new byte[2];
            void I16(int v)
            {
                BinaryPrimitives.WriteInt16BigEndian(w, (short)Math.Clamp(v, short.MinValue, short.MaxValue));
                to.Write(w, 0, 2);
            }

            I16(_ends.Count);
            I16(xMin);
            I16(yMin);
            I16(xMax);
            I16(yMax);
            foreach (int e in _ends)
            {
                I16(e);
            }

            I16(0); // no instructions
            for (int i = 0; i < points; i++)
            {
                to.WriteByte(_on[i] ? (byte)1 : (byte)0); // x and y are 16-bit deltas
            }

            int prev = 0;
            for (int i = 0; i < points; i++)
            {
                I16(_x[i] - prev);
                prev = _x[i];
            }

            prev = 0;
            for (int i = 0; i < points; i++)
            {
                I16(_y[i] - prev);
                prev = _y[i];
            }

            return true;
        }
    }
}
