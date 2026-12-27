using System;
using System.IO;
using OneRender.Image;
using OneRender.TestSupport;
using OneRender.Text;

namespace OneRender.Fuzz;

/// <summary>
/// Hostile <c>sbix</c>, <c>SVG </c>, <c>COLR</c> and <c>CPAL</c> tables. The sbix and SVG targets read the table directly (inputs: a u16 glyph
/// id, then the table); the COLR target splices the input (a u16 length of <c>COLR</c>, then <c>COLR</c>, then <c>CPAL</c>) into a small font and
/// draws a glyph through the full engine to a picture, which also walks the paint graph lowering. Nothing may escape; a returned bitmap or
/// document must lie inside its table.
/// </summary>
internal static class ColorTablesTarget
{
    private static readonly byte[] BaseFont = ColorFontMaker.Colr();

    public static void RunSbix(ReadOnlySpan<byte> data)
    {
        if (data.Length < 2)
        {
            return;
        }

        int glyph = (data[0] << 8) | data[1];
        byte[] table = data[2..].ToArray();
        foreach (double ppem in new[] { 0, 12, 200 })
        {
            if (ColorBitmapGlyphs.TryGetSbix(table, 12, glyph, ppem, out ColorBitmapGlyph g) && (g.Png.Length == 0 || g.Width <= 0 || g.Height <= 0 || g.Ppem <= 0 || g.Png.Length > table.Length))
            {
                throw new InvalidOperationException("an sbix glyph with impossible metrics");
            }
        }
    }

    public static void RunSvg(ReadOnlySpan<byte> data)
    {
        if (data.Length < 2)
        {
            return;
        }

        int glyph = (data[0] << 8) | data[1];
        byte[] table = data[2..].ToArray();
        if (SvgGlyphs.TryGetDocument(table, glyph, out ReadOnlyMemory<byte> doc, out _) && (doc.Length < 4 || doc.Length > table.Length))
        {
            throw new InvalidOperationException("an SVG document outside its table");
        }
    }

    public static void RunColr(ReadOnlySpan<byte> data)
    {
        if (data.Length < 2)
        {
            return;
        }

        int length = Math.Min((data[0] << 8) | data[1], data.Length - 2);
        byte[] colr = data.Slice(2, length).ToArray();
        byte[] cpal = data[(2 + length)..].ToArray();
        byte[] font = ColorFontMaker.SetTables(BaseFont, ("COLR", colr), ("CPAL", cpal.Length >= 12 ? cpal : ColorFontMaker.GetTable(BaseFont, "CPAL")));
        TextFontProvider fonts = FontProviders.CreateDefault();
        if (!fonts.Catalog.AddFont(font))
        {
            return;
        }

        RgbaImage _ = HtmlRender.ToImage(
            "<body style=\"margin:0;font:40px ColrTest\">ABCDEF</body>",
            new HtmlRenderOptions { Width = 260, Height = 60, Fonts = fonts });
    }

    /// <summary>A <c>morx</c> table (any bytes) spliced into a font with no GSUB; text of flags, families, keycaps, skin tones and letters is shaped through the engine. The clusters must tile the text.</summary>
    public static void RunMorx(ReadOnlySpan<byte> data)
    {
        // Long enough that the shaper's 16-entry starting cluster arrays must grow while the table's result is rebuilt.
        const string Text = "A\U0001F1E9\U0001F1EAB\U0001F468\u200D\U0001F469\u200D\U0001F467C1\uFE0F\u20E3\U0001F44D\U0001F3FDDEABCDEABCDEABCDE\U0001F1E9\U0001F1EA";
        byte[] font = ColorFontMaker.SetTables(MorxBase, ("morx", data.ToArray()));
        var catalog = new FontCatalog();
        if (!catalog.AddFont(font, "MorxTest"))
        {
            return;
        }

        ShapedText run = new TextShaper(catalog).Shape(Text, new FontRequest([new FontFamilyName("MorxTest")], 40));
        int at = 0;
        foreach (GlyphCluster c in run.Clusters)
        {
            if (c.TextStart != at || c.TextLength < 0 || c.GlyphStart < 0 || c.GlyphStart + c.GlyphCount > run.GlyphCount)
            {
                throw new InvalidOperationException("clusters that do not tile the text");
            }

            at += c.TextLength;
        }

        if (at != Text.Length || run.GlyphCount > (8 * Text.Length) + 512)
        {
            throw new InvalidOperationException("a run that does not cover its text");
        }
    }

    private static readonly byte[] MorxBase = MorxFontMaker.SampleFont();

    public static int WriteMorxSeeds(string outDir)
    {
        Directory.CreateDirectory(outDir);
        byte[][] tables = MorxFontMaker.SampleTables();
        for (int i = 0; i < tables.Length; i++)
        {
            File.WriteAllBytes(Path.Combine(outDir, "morx-" + i), tables[i]);
        }

        return 0;
    }

    public static int WriteSeeds(string outDir)
    {
        Directory.CreateDirectory(outDir);
        byte[] colr = ColorFontMaker.GetTable(BaseFont, "COLR")!;
        byte[] cpal = ColorFontMaker.GetTable(BaseFont, "CPAL")!;
        using (var ms = new MemoryStream())
        {
            ms.WriteByte((byte)(colr.Length >> 8));
            ms.WriteByte((byte)colr.Length);
            ms.Write(colr);
            ms.Write(cpal);
            File.WriteAllBytes(Path.Combine(outDir, "colr-0"), ms.ToArray());
        }

        byte[] sbix = ColorFontMaker.GetTable(ColorFontMaker.Sbix(), "sbix")!;
        File.WriteAllBytes(Path.Combine(outDir, "sbix-0"), [.. new byte[] { 0, 1 }, .. sbix]);
        byte[] svg = ColorFontMaker.GetTable(ColorFontMaker.Svg(false), "SVG ")!;
        File.WriteAllBytes(Path.Combine(outDir, "svg-0"), [.. new byte[] { 0, 1 }, .. svg]);
        return 0;
    }
}
