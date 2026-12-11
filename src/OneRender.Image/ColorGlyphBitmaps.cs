using System.IO;
using System.Globalization;
using System.IO.Compression;
using System.Text;
using OneFont;
using OneImage;
using OneRender.Painting;
using OneRender.Text;

namespace OneRender.Image;

/// <summary>
/// Decodes the PNG bitmaps of color bitmap fonts (the <c>CBDT</c> glyph images the text service returns as
/// <c>ColorBitmapGlyph</c>) to straight-alpha RGBA pixels. Backends other than the raster one use it to draw those glyphs.
/// </summary>
public static class ColorGlyphBitmaps
{
    /// <summary>Decodes a PNG glyph bitmap.</summary>
    /// <param name="png">The PNG bytes of one glyph image.</param>
    /// <returns>The pixels, 8 bits per channel with straight alpha; <see langword="null"/> when the data is not a decodable image, in which case the glyph is not drawn.</returns>
    public static RgbaImage? Decode(ReadOnlySpan<byte> png)
    {
        try
        {
            OneImage.Image img = OneImage.Image.Load(png.ToArray());
            Rgba32[] px = img.ToArray<Rgba32>();
            byte[] raw = new byte[px.Length * 4];
            for (int i = 0; i < px.Length; i++)
            {
                raw[i * 4] = px[i].R;
                raw[(i * 4) + 1] = px[i].G;
                raw[(i * 4) + 2] = px[i].B;
                raw[(i * 4) + 3] = px[i].A;
            }

            return new RgbaImage(img.Width, img.Height, raw);
        }
        catch (ImageException)
        {
            return null;
        }
    }

    /// <summary>
    /// Gives a colour glyph as pixels at a size, whichever way the font stores it: a <c>CBDT</c> or <c>sbix</c> strike (the one that suits
    /// <paramref name="pixelsPerEm"/>, decoded) or an <c>SVG </c> document (rendered). Colour glyphs made of <c>COLR</c> layers or paint graphs are not
    /// pixels here (a painted run carries them as display list items any backend already draws); a host that draws a glyph on its own surface
    /// asks <see cref="TryRasterize(FontFace, int, double, PaintColor, int)"/> instead, which covers them too.
    /// An external drawer (a GPU renderer, say) asks for a glyph the display list names as a bitmap-font glyph run, caches the picture per
    /// face, glyph and size, and draws it in the box the picture reports, at the glyph's pen position.
    /// </summary>
    /// <param name="face">The font face.</param>
    /// <param name="glyphId">The glyph id.</param>
    /// <param name="pixelsPerEm">Device pixels per em the glyph will be drawn at (font size times the scale to the device).</param>
    /// <returns>The picture and its box, or <see langword="null"/> when the font stores no bitmap or SVG for the glyph or it cannot be decoded.</returns>
    public static ColorGlyphPicture? TryRasterize(FontFace face, int glyphId, double pixelsPerEm)
    {
        ArgumentNullException.ThrowIfNull(face);
        if (ColorBitmapGlyphs.TryGet(face, glyphId, pixelsPerEm, out ColorBitmapGlyph g))
        {
            RgbaImage? img = Decode(g.Png.Span);
            if (img is null)
            {
                return null;
            }

            float em = g.Ppem;
            return new ColorGlyphPicture(img, g.BearingX / em, g.BearingY / em, g.Width / em, g.Height / em);
        }

        return RenderSvgGlyph(face, glyphId, pixelsPerEm);
    }

    /// <summary>
    /// Gives a colour glyph as pixels at a size, for every way a font stores one: a <c>CBDT</c> or <c>sbix</c> strike, an <c>SVG </c> document, or
    /// <c>COLR</c> layers (version 0) or a paint graph (version 1). A <c>COLR</c> glyph is lowered through the code that paints page text and
    /// rasterized, so it matches the same glyph in page text at the same size. Draw the picture as described for
    /// <see cref="TryRasterize(FontFace, int, double)"/>; it is transparent where the glyph paints nothing.
    /// </summary>
    /// <param name="face">The font face.</param>
    /// <param name="glyphId">The glyph id.</param>
    /// <param name="pixelsPerEm">Device pixels per em the glyph will be drawn at; a <c>COLR</c> glyph is limited to 1 to 512.</param>
    /// <param name="foreground">The text colour: the colour of <c>COLR</c> layers and paints that use the foreground (palette entry 0xFFFF). Bitmap and SVG glyphs ignore it.</param>
    /// <param name="paletteIndex">The <c>CPAL</c> palette for <c>COLR</c> glyphs; 0, the font's default, when it is out of range.</param>
    /// <returns>The picture and its box, or <see langword="null"/> when the font stores no colour picture for the glyph or it cannot be drawn.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="face"/> is null.</exception>
    /// <remarks>Any thread; the result is a new picture the caller owns. Cache it per face, glyph, size, colour and palette.</remarks>
    public static ColorGlyphPicture? TryRasterize(FontFace face, int glyphId, double pixelsPerEm, PaintColor foreground, int paletteIndex = 0)
    {
        if (TryRasterize(face, glyphId, pixelsPerEm) is { } picture)
        {
            return picture;
        }

        return RasterizeColr(face, glyphId, pixelsPerEm, foreground, paletteIndex);
    }

    private static ColorGlyphPicture? RasterizeColr(FontFace face, int glyphId, double pixelsPerEm, PaintColor foreground, int paletteIndex)
    {
        if (!(pixelsPerEm > 0) || double.IsNaN(pixelsPerEm))
        {
            return null;
        }

        double ppem = Math.Clamp(pixelsPerEm, 1, 512);
        // The default box is the one an SVG glyph gets; a paint graph with a clip box in the font uses that, which is tight.
        int left = (int)Math.Floor(-0.5 * ppem), top = (int)Math.Ceiling(1.25 * ppem), right = (int)Math.Ceiling(1.5 * ppem), bottom = (int)Math.Floor(-0.5 * ppem);
        PaintColor fg = foreground;
        DisplayList? list = Painter.LowerColorGlyph(face, glyphId, ppem, fg, paletteIndex, 0, 0, out RectF clip);
        if (list is null)
        {
            return null;
        }

        if (clip.Width > 0 && clip.Height > 0 && float.IsFinite(clip.X + clip.Y + clip.Width + clip.Height))
        {
            left = (int)Math.Floor(clip.X);
            right = (int)Math.Ceiling(clip.X + clip.Width);
            bottom = (int)Math.Floor(clip.Y);
            top = (int)Math.Ceiling(clip.Y + clip.Height);
        }

        int w = right - left, h = top - bottom;
        if (w < 1 || h < 1 || w > 4096 || h > 4096)
        {
            return null;
        }

        try
        {
            // Drawn again with the pen position inside the box: x moves right by -left, the baseline down by top.
            list = Painter.LowerColorGlyph(face, glyphId, ppem, fg, paletteIndex, -left, top, out _)!;
            RgbaImage img = DisplayListRasterizer.Render(list, w, h, new RasterOptions { Background = PaintColor.Transparent });
            return new ColorGlyphPicture(img, (float)(left / ppem), (float)(top / ppem), (float)(w / ppem), (float)(h / ppem));
        }
        catch (Exception ex) when (ex is RasterizationException or ArgumentException or DisplayListException)
        {
            return null;
        }
    }

    /// <summary>
    /// Renders one glyph of an OpenType <c>SVG </c> font (<see cref="SvgGlyphs"/>) to pixels. The glyph's element is drawn in font units scaled
    /// to <paramref name="pixelsPerEm"/>, into a box that reaches half an em left of the origin, 1.25 em above it, and 0.5 em below it and
    /// 1.5 em right of it, so ink beyond the em box survives.
    /// </summary>
    /// <param name="face">The font face.</param>
    /// <param name="glyphId">The glyph id.</param>
    /// <param name="pixelsPerEm">Device pixels per em to render at; limited to 1 to 512.</param>
    /// <returns>The picture and its placement, or <see langword="null"/> when the font has no document for the glyph or it cannot be rendered (the glyph is then drawn from its outline, if it has one).</returns>
    public static ColorGlyphPicture? RenderSvgGlyph(FontFace face, int glyphId, double pixelsPerEm)
    {
        ArgumentNullException.ThrowIfNull(face);
        if (!SvgGlyphs.TryGetDocument(face, glyphId, out ReadOnlyMemory<byte> raw, out bool gz))
        {
            return null;
        }

        try
        {
            string source;
            if (gz)
            {
                using var input = new MemoryStream(raw.ToArray());
                using var zip = new GZipStream(input, CompressionMode.Decompress);
                using var output = new MemoryStream();
                var buffer = new byte[8192];
                int n;
                while ((n = zip.Read(buffer, 0, buffer.Length)) > 0)
                {
                    output.Write(buffer, 0, n);
                    if (output.Length > MaxSvgGlyphDocumentBytes)
                    {
                        return null; // a compressed bomb
                    }
                }

                source = Encoding.UTF8.GetString(output.GetBuffer(), 0, (int)output.Length);
            }
            else
            {
                source = Encoding.UTF8.GetString(raw.Span);
            }

            double ppem = Math.Clamp(pixelsPerEm, 1, 512);
            int upem = Math.Max(1, face.UnitsPerEm);
            int w = Math.Max(1, (int)Math.Ceiling(2 * ppem)), h = Math.Max(1, (int)Math.Ceiling(1.75 * ppem));
            string? doc = GlyphDocument(source, glyphId, upem, w, h);
            if (doc is null)
            {
                return null;
            }

            OneImage.Image img = OneImage.Image.Load(Encoding.UTF8.GetBytes(doc), Rasterizer.SvgLoadOptions);
            Rgba32[] px = img.ToArray<Rgba32>();
            byte[] bytes = new byte[px.Length * 4];
            for (int i = 0; i < px.Length; i++)
            {
                bytes[i * 4] = px[i].R;
                bytes[(i * 4) + 1] = px[i].G;
                bytes[(i * 4) + 2] = px[i].B;
                bytes[(i * 4) + 3] = px[i].A;
            }

            // The picture covers w by h device pixels for 2 by 1.75 em: express its box in em, so the caller scales by its own font size.
            return new ColorGlyphPicture(new RgbaImage(img.Width, img.Height, bytes), -0.5f, 1.25f, 2f, 1.75f);
        }
        catch (Exception ex) when (ex is ImageException or InvalidDataException or ArgumentException or InvalidOperationException or FormatException)
        {
            return null;
        }
    }

    private const int MaxSvgGlyphDocumentBytes = 2 * 1024 * 1024;

    // The glyph's element is kept under <defs> and drawn by a <use>, so the document's other glyphs stay out of the picture. The root keeps
    // its own attributes except the size and view box.
    private static string? GlyphDocument(string source, int glyphId, int upem, int w, int h)
    {
        int root = source.IndexOf("<svg", StringComparison.Ordinal);
        if (root < 0)
        {
            return null;
        }

        int end = root + 4;
        char quote = '\0';
        while (end < source.Length)
        {
            char c = source[end];
            if (quote != '\0')
            {
                quote = c == quote ? '\0' : quote;
            }
            else if (c is '"' or '\'')
            {
                quote = c;
            }
            else if (c == '>')
            {
                break;
            }

            end++;
        }

        int close = source.LastIndexOf("</svg>", StringComparison.Ordinal);
        if (end >= source.Length || source[end - 1] == '/' || close < end)
        {
            return null;
        }

        string tag = StripAttributes(source.Substring(root, end - root), ["width", "height", "viewBox"]);
        if (!tag.Contains("xmlns=", StringComparison.Ordinal))
        {
            tag += " xmlns=\"http://www.w3.org/2000/svg\"";
        }

        CultureInfo c0 = CultureInfo.InvariantCulture;
        string view = string.Create(c0, $"{-upem / 2.0:R} {-1.25 * upem:R} {2.0 * upem:R} {1.75 * upem:R}");
        var sb = new StringBuilder();
        sb.Append(tag).Append(string.Create(c0, $" width=\"{w}\" height=\"{h}\" viewBox=\"{view}\">"));
        sb.Append("<defs>").Append(source, end + 1, close - end - 1).Append("</defs>");
        sb.Append(string.Create(c0, $"<use href=\"#glyph{glyphId}\"/></svg>"));
        return sb.ToString();
    }

    private static string StripAttributes(string tag, string[] names)
    {
        foreach (string name in names)
        {
            int from = 0;
            while (true)
            {
                int at = tag.IndexOf(name + "=", from, StringComparison.Ordinal);
                if (at < 0)
                {
                    break;
                }

                bool boundary = at > 0 && char.IsWhiteSpace(tag[at - 1]);
                if (!boundary)
                {
                    from = at + 1;
                    continue;
                }

                int q = at + name.Length + 1;
                if (q >= tag.Length || (tag[q] != '"' && tag[q] != '\''))
                {
                    from = at + 1;
                    continue;
                }

                int closeQ = tag.IndexOf(tag[q], q + 1);
                if (closeQ < 0)
                {
                    break;
                }

                tag = tag.Remove(at, closeQ - at + 1);
                from = at;
            }
        }

        return tag;
    }
}


/// <summary>A colour glyph as pixels (see <see cref="ColorGlyphBitmaps.TryRasterize(FontFace, int, double)"/> and <see cref="ColorGlyphBitmaps.RenderSvgGlyph"/>), with the box it covers relative to the glyph's pen position, in em.</summary>
/// <param name="Image">The pixels, straight alpha.</param>
/// <param name="LeftEm">The picture's left edge relative to the pen position, in em (positive right).</param>
/// <param name="TopEm">The picture's top edge above the baseline, in em (positive up).</param>
/// <param name="WidthEm">The width the picture covers, in em.</param>
/// <param name="HeightEm">The height the picture covers, in em.</param>
public sealed record ColorGlyphPicture(RgbaImage Image, float LeftEm, float TopEm, float WidthEm, float HeightEm);
