using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Buffers.Binary;
using OneFont;

namespace OneRender.TestSupport;

/// <summary>Edits the table directory of an OpenType font and builds small colour test fonts (COLR 0 and 1, CPAL, sbix, SVG).</summary>
public static class ColorFontMaker
{
    /// <summary>Replaces, adds or (with null data) removes tables of a font file, rebuilding the table directory.</summary>
    /// <param name="font">An sfnt font file.</param>
    /// <param name="edits">The tables to set, by four-character tag.</param>
    /// <returns>The edited font file.</returns>
    public static byte[] SetTables(byte[] font, params (string Tag, byte[]? Data)[] edits)
    {
        ArgumentNullException.ThrowIfNull(font);
        int n = BinaryPrimitives.ReadUInt16BigEndian(font.AsSpan(4));
        var tables = new SortedDictionary<string, byte[]>(StringComparer.Ordinal);
        for (int i = 0; i < n; i++)
        {
            int at = 12 + (16 * i);
            string tag = System.Text.Encoding.ASCII.GetString(font, at, 4);
            int off = (int)BinaryPrimitives.ReadUInt32BigEndian(font.AsSpan(at + 8));
            int len = (int)BinaryPrimitives.ReadUInt32BigEndian(font.AsSpan(at + 12));
            tables[tag] = font.AsSpan(off, len).ToArray();
        }

        foreach ((string tag, byte[]? data) in edits)
        {
            if (data is null)
            {
                tables.Remove(tag);
            }
            else
            {
                tables[tag] = data;
            }
        }

        int count = tables.Count;
        int pow = 1, log = 0;
        while (pow * 2 <= count)
        {
            pow *= 2;
            log++;
        }

        using var ms = new MemoryStream();
        Span<byte> hdr = stackalloc byte[12];
        font.AsSpan(0, 4).CopyTo(hdr);
        BinaryPrimitives.WriteUInt16BigEndian(hdr[4..], (ushort)count);
        BinaryPrimitives.WriteUInt16BigEndian(hdr[6..], (ushort)(pow * 16));
        BinaryPrimitives.WriteUInt16BigEndian(hdr[8..], (ushort)log);
        BinaryPrimitives.WriteUInt16BigEndian(hdr[10..], (ushort)((count * 16) - (pow * 16)));
        ms.Write(hdr);
        int offset = 12 + (16 * count);
        var dir = new List<byte[]>();
        foreach ((string tag, byte[] data) in tables)
        {
            var rec = new byte[16];
            System.Text.Encoding.ASCII.GetBytes(tag, rec);
            uint sum = 0;
            for (int i = 0; i < data.Length; i += 4)
            {
                uint w = 0;
                for (int k = 0; k < 4; k++)
                {
                    w = (w << 8) | (i + k < data.Length ? data[i + k] : (byte)0);
                }

                sum = unchecked(sum + w);
            }

            BinaryPrimitives.WriteUInt32BigEndian(rec.AsSpan(4), sum);
            BinaryPrimitives.WriteUInt32BigEndian(rec.AsSpan(8), (uint)offset);
            BinaryPrimitives.WriteUInt32BigEndian(rec.AsSpan(12), (uint)data.Length);
            dir.Add(rec);
            offset += (data.Length + 3) & ~3;
        }

        foreach (byte[] rec in dir)
        {
            ms.Write(rec);
        }

        foreach (byte[] data in tables.Values)
        {
            ms.Write(data);
            for (int pad = data.Length; (pad & 3) != 0; pad++)
            {
                ms.WriteByte(0);
            }
        }

        return ms.ToArray();
    }

    /// <summary>The bytes of one table of a font file, or null.</summary>
    /// <param name="font">An sfnt font file.</param>
    /// <param name="tag">The table tag.</param>
    /// <returns>The table.</returns>
    public static byte[]? GetTable(byte[] font, string tag)
    {
        ArgumentNullException.ThrowIfNull(font);
        int n = BinaryPrimitives.ReadUInt16BigEndian(font.AsSpan(4));
        for (int i = 0; i < n; i++)
        {
            int at = 12 + (16 * i);
            if (System.Text.Encoding.ASCII.GetString(font, at, 4) == tag)
            {
                return font.AsSpan((int)BinaryPrimitives.ReadUInt32BigEndian(font.AsSpan(at + 8)), (int)BinaryPrimitives.ReadUInt32BigEndian(font.AsSpan(at + 12))).ToArray();
            }
        }

        return null;
    }

    /// <summary>A rectangle outline in font units.</summary>
    /// <param name="x0">Left.</param>
    /// <param name="y0">Bottom.</param>
    /// <param name="x1">Right.</param>
    /// <param name="y1">Top.</param>
    /// <returns>The outline.</returns>
    public static GlyphOutline Box(float x0, float y0, float x1, float y1)
    {
        var b = new GlyphOutlineBuilder();
        b.MoveTo(x0, y0);
        b.LineTo(x0, y1);
        b.LineTo(x1, y1);
        b.LineTo(x1, y0);
        b.Close();
        return b.ToOutline();
    }

    /// <summary>
    /// A font of 1000 units per em with glyphs that are full-advance boxes: <c>A</c> a version 0 colour glyph (blue left half, red right half,
    /// then a quarter-height strip in the text colour), <c>B</c> a version 1 glyph with a horizontal linear gradient, <c>C</c> a radial gradient
    /// under a scale transform, <c>D</c> a sweep gradient, <c>E</c> a version 1 glyph of a green box composited over a yellow left half (multiply unless another mode is asked for), and
    /// <c>F</c> a plain box (no colour data). Palette 0 is blue, red, green, yellow.
    /// </summary>
    /// <param name="compositeMode">The COLR composite mode of glyph <c>E</c>; 23 is multiply.</param>
    /// <returns>A font file.</returns>
    public static byte[] Colr(int compositeMode = 23)
    {
        var fb = new FontBuilder(1000) { FamilyName = "ColrTest" };
        int whole = fb.AddGlyph(Box(0, 0, 1000, 800), 1000); // 1
        int left = fb.AddGlyph(Box(0, 0, 500, 800), 1000); // 2
        int right = fb.AddGlyph(Box(500, 0, 1000, 800), 1000); // 3
        int strip = fb.AddGlyph(Box(0, 0, 1000, 200), 1000); // 4
        int a = fb.AddGlyph(Box(0, 0, 1000, 800), 1000); // 5 A
        int b = fb.AddGlyph(Box(0, 0, 1000, 800), 1000); // 6 B
        int c = fb.AddGlyph(Box(0, 0, 1000, 800), 1000); // 7 C
        int d = fb.AddGlyph(Box(0, 0, 1000, 800), 1000); // 8 D
        int e = fb.AddGlyph(Box(0, 0, 1000, 800), 1000); // 9 E
        int f = fb.AddGlyph(Box(0, 0, 1000, 800), 1000); // 10 F
        fb.Map('A', a);
        fb.Map('B', b);
        fb.Map('C', c);
        fb.Map('D', d);
        fb.Map('E', e);
        fb.Map('F', f);
        fb.Map(' ', fb.AddGlyph(null, 500));
        byte[] font = fb.Build();

        // CPAL version 0: one palette of four colours, stored B G R A.
        byte[] cpal = Concat(U16(0), U16(4), U16(1), U16(4), U32(14), U16(0), [255, 0, 0, 255, 0, 0, 255, 255, 0, 160, 0, 255, 0, 220, 255, 255]);
        // Version 0 records: A is three layers.
        byte[] v0 = Concat(U16(0), U16(1), U32(14), U32(20), U16(3), U16(a), U16(0), U16(3), U16(left), U16(0), U16(right), U16(1), U16(strip), U16(0xFFFF));
        byte[] colr = BuildColr1(v0, b, c, d, e, whole, left, compositeMode);
        return SetTables(font, ("CPAL", cpal), ("COLR", colr));
    }

    // Paint table pieces: a fixed part with 24-bit offsets to children appended after it.
    private static byte[] Node(byte[] fixedPart, params (int Patch, byte[] Child)[] children)
    {
        var result = new List<byte>(fixedPart);
        foreach ((int patch, byte[] child) in children)
        {
            int at = result.Count;
            result[patch] = (byte)(at >> 16);
            result[patch + 1] = (byte)(at >> 8);
            result[patch + 2] = (byte)at;
            result.AddRange(child);
        }

        return [.. result];
    }

    private static byte[] BuildColr1(byte[] v0, int b, int c, int d, int e, int whole, int left, int compositeMode)
    {
        // A color line: pad, stops (offset, palette index, alpha).
        static byte[] Line(int extend, params (float O, int Pal, float A)[] stops)
        {
            var l = new List<byte> { (byte)extend };
            l.AddRange(U16(stops.Length));
            foreach ((float o, int pal, float al) in stops)
            {
                l.AddRange(F14(o));
                l.AddRange(U16(pal));
                l.AddRange(F14(al));
            }

            return [.. l];
        }

        byte[] bluered = Line(0, (0f, 0, 1f), (1f, 1, 1f));
        // B: PaintGlyph(whole box) filled with a linear gradient blue to red from x=0 to x=1000.
        byte[] linear = Node(Concat([4, 0, 0, 0], I16(0), I16(0), I16(1000), I16(0), I16(0), I16(1000)), (1, bluered));
        byte[] pb = Node(Concat([10, 0, 0, 0], U16(whole)), (1, linear));
        // C: a radial gradient (green centre to yellow edge, radius 500 at (500, 400)) under a PaintTranslate by (0, 0).
        byte[] greenYellow = Line(0, (0f, 2, 1f), (1f, 3, 1f));
        byte[] radial = Node(Concat([6, 0, 0, 0], I16(500), I16(400), U16(0), I16(500), I16(400), U16(500)), (1, greenYellow));
        byte[] translate = Node(Concat([14, 0, 0, 0], I16(0), I16(0)), (1, radial));
        byte[] pc = Node(Concat([10, 0, 0, 0], U16(whole)), (1, translate));
        // D: sweep gradient around (500, 400), blue to red over a full turn (start -1.0 = 0 degrees ... end 0.0 + 1 bias = 360 degrees).
        byte[] sweep = Node(Concat([8, 0, 0, 0], I16(500), I16(400), F14(-1f), F14(0.99994f)), (1, bluered));
        byte[] pd = Node(Concat([10, 0, 0, 0], U16(whole)), (1, sweep));
        // E: layers [left box in blue, right box in red] composited with COMPOSITE_MULTIPLY of a green solid over them.
        byte[] solidGreen = Concat([2], U16(2), F14(1f));
        byte[] solidYellow = Concat([2], U16(3), F14(1f));
        byte[] gAll = Node(Concat([10, 0, 0, 0], U16(whole)), (1, solidGreen));
        byte[] gYellowLeft = Node(Concat([10, 0, 0, 0], U16(left)), (1, solidYellow));
        byte[] pe = Node(Concat([32, 0, 0, 0, (byte)compositeMode, 0, 0, 0]), (1, gAll), (5, gYellowLeft));

        // Lists. The base glyph list holds A..E's graphs for B..E (A has only version 0 records).
        var paints = new List<byte[]> { pb, pc, pd, pe };
        int[] glyphs = [b, c, d, e];
        int headerSize = 34;
        int baseListAt = headerSize;
        int baseListSize = 4 + (6 * glyphs.Length);
        int layerListAt = baseListAt + baseListSize;
        int layerListSize = 4; // none
        int clipListAt = layerListAt + layerListSize;
        int clipListSize = 5 + 7 + 9;
        int paintsAt = clipListAt + clipListSize;
        var body = new List<byte>();
        body.AddRange(U32(glyphs.Length));
        int running = paintsAt;
        var blob = new List<byte>();
        for (int i = 0; i < glyphs.Length; i++)
        {
            body.AddRange(U16(glyphs[i]));
            body.AddRange(U32((uint)(running - baseListAt)));
            blob.AddRange(paints[i]);
            running += paints[i].Length;
        }

        body.AddRange(U32(0)); // layer list: no layers
        // Clip list: one clip for glyph b..e, box (0, -100) to (1000, 900).
        body.Add(1);
        body.AddRange(U32(1));
        body.AddRange(U16(b));
        body.AddRange(U16(e));
        body.Add(0);
        body.Add(0);
        body.Add(12); // offset 24 to the box: after this record (5 + 7 bytes into the list)
        body.Add(1);
        body.AddRange(I16(0));
        body.AddRange(I16(-100));
        body.AddRange(I16(1000));
        body.AddRange(I16(900));
        body.AddRange(blob);

        // Header (version 1): the version 0 records are placed after the lists.
        int v0At = headerSize + body.Count;
        byte[] baseRecords = v0.AsSpan(14, 6).ToArray();
        byte[] layerRecords = v0.AsSpan(20).ToArray();
        byte[] head = Concat(U16(1), U16(1), U32((uint)v0At), U32((uint)(v0At + baseRecords.Length)), U16(3), U32((uint)baseListAt), U32((uint)layerListAt), U32((uint)clipListAt), U32(0), U32(0));
        return Concat(head, [.. body], baseRecords, layerRecords);
    }

    private static byte[] U16(int v) => [(byte)(v >> 8), (byte)v];

    private static byte[] I16(int v) => U16(v & 0xFFFF);

    private static byte[] U32(long v) => [(byte)(v >> 24), (byte)(v >> 16), (byte)(v >> 8), (byte)v];

    private static byte[] F14(float v) => I16((int)MathF.Round(v * 16384f));

    private static byte[] Concat(params byte[][] parts)
    {
        var l = new List<byte>();
        foreach (byte[] p in parts)
        {
            l.AddRange(p);
        }

        return [.. l];
    }

    /// <summary>A PNG of one solid colour.</summary>
    /// <param name="width">Width in pixels.</param>
    /// <param name="height">Height in pixels.</param>
    /// <param name="r">Red.</param>
    /// <param name="g">Green.</param>
    /// <param name="b">Blue.</param>
    /// <returns>The PNG file.</returns>
    public static byte[] SolidPng(int width, int height, byte r, byte g, byte b)
    {
        var raw = new List<byte>();
        for (int y = 0; y < height; y++)
        {
            raw.Add(0);
            for (int x = 0; x < width; x++)
            {
                raw.AddRange([r, g, b, 255]);
            }
        }

        using var z = new MemoryStream();
        using (var zs = new ZLibStream(z, CompressionLevel.Optimal, leaveOpen: true))
        {
            zs.Write([.. raw]);
        }

        using var ms = new MemoryStream();
        ms.Write([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]);
        Chunk(ms, "IHDR", Concat(U32((uint)width), U32((uint)height), [8, 6, 0, 0, 0]));
        Chunk(ms, "IDAT", z.ToArray());
        Chunk(ms, "IEND", []);
        return ms.ToArray();
    }

    private static void Chunk(MemoryStream ms, string type, byte[] data)
    {
        ms.Write(U32((uint)data.Length));
        byte[] td = Concat(System.Text.Encoding.ASCII.GetBytes(type), data);
        ms.Write(td);
        ms.Write(U32(Crc32(td)));
    }

    private static uint Crc32(byte[] data)
    {
        uint crc = 0xFFFFFFFF;
        foreach (byte x in data)
        {
            crc ^= x;
            for (int k = 0; k < 8; k++)
            {
                crc = (crc & 1) != 0 ? (crc >> 1) ^ 0xEDB88320 : crc >> 1;
            }
        }

        return ~crc;
    }

    /// <summary>
    /// A font whose glyph <c>A</c> is an sbix bitmap in two strikes: 20 pixels per em (a red 20 by 20 PNG, origin offset 0, 0) and 160
    /// pixels per em (a blue 160 by 160 PNG), plus a glyph-less outline table. The glyph's advance is one em.
    /// </summary>
    /// <returns>A font file.</returns>
    public static byte[] Sbix()
    {
        var fb = new FontBuilder(1000) { FamilyName = "SbixTest" };
        int a = fb.AddGlyph(Box(0, 0, 1000, 800), 1000);
        fb.Map('A', a);
        fb.Map(' ', fb.AddGlyph(null, 500));
        byte[] font = fb.Build();
        int glyphCount = fb.GlyphCount;
        byte[] Strike(int ppem, byte[] png)
        {
            // header: ppem, ppi, offsets[glyphCount + 1]; glyph a has data.
            int headerLen = 4 + (4 * (glyphCount + 1));
            var offsets = new uint[glyphCount + 1];
            byte[] gdata = Concat(I16(0), I16(0), System.Text.Encoding.ASCII.GetBytes("png "), png);
            uint at = (uint)headerLen;
            for (int i = 0; i <= glyphCount; i++)
            {
                offsets[i] = i <= a ? at : at + (uint)gdata.Length;
            }

            var l = new List<byte>();
            l.AddRange(U16(ppem));
            l.AddRange(U16(72));
            foreach (uint o in offsets)
            {
                l.AddRange(U32(o));
            }

            l.AddRange(gdata);
            return [.. l];
        }

        byte[] s20 = Strike(20, SolidPng(20, 20, 255, 0, 0));
        byte[] s160 = Strike(160, SolidPng(160, 160, 0, 0, 255));
        byte[] sbix = Concat(U16(1), U16(1), U32(2), U32(16), U32(16 + s20.Length), s20, s160);
        return SetTables(font, ("sbix", sbix));
    }

    /// <summary>
    /// A font whose glyph <c>A</c> (id 1) has an <c>SVG </c> document: a blue box, 1000 by 800 units, standing on the baseline (font units, y down),
    /// stored gzip-compressed when <paramref name="compress"/> is true. Its outline is a box too, so a renderer that ignores the table paints it in the text colour.
    /// </summary>
    /// <param name="compress">Whether to store the document gzip-compressed.</param>
    /// <returns>A font file.</returns>
    public static byte[] Svg(bool compress = false)
    {
        var fb = new FontBuilder(1000) { FamilyName = "SvgTest" };
        int a = fb.AddGlyph(Box(0, 0, 1000, 800), 1000);
        fb.Map('A', a);
        fb.Map(' ', fb.AddGlyph(null, 500));
        byte[] font = fb.Build();
        string doc = "<?xml version=\"1.0\"?><svg xmlns=\"http://www.w3.org/2000/svg\" viewBox=\"0 -1000 1000 1200\"><g id=\"glyph" + a + "\"><rect x=\"0\" y=\"-800\" width=\"1000\" height=\"800\" fill=\"#0000ff\"/></g></svg>";
        byte[] bytes = System.Text.Encoding.UTF8.GetBytes(doc);
        if (compress)
        {
            using var ms = new MemoryStream();
            using (var gz = new GZipStream(ms, CompressionLevel.Optimal, leaveOpen: true))
            {
                gz.Write(bytes);
            }

            bytes = ms.ToArray();
        }

        // Header: version, offset to the list (10); list: one entry with the document at offset 14 from the list start.
        byte[] svg = Concat(U16(0), U32(10), U32(0), U16(1), U16(a), U16(a), U32(14), U32(bytes.Length), bytes);
        return SetTables(font, ("SVG ", svg));
    }
}
