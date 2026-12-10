using System.Numerics;
using OneFont;
using OneRender.Painting;
using OneRender.Text;
using Brush = OneImage.Drawing.Brush;
using IntersectionRule = OneImage.Drawing.IntersectionRule;

namespace OneRender.Image;

internal sealed partial class Rasterizer
{
    // Decoded color bitmaps by face and glyph; null records a glyph the font has no usable bitmap for.
    private readonly Dictionary<(FontFace Face, int Glyph, int Ppem), RgbaImage?> _colorGlyphs = [];

    private readonly Dictionary<(FontFace Face, int Glyph, int Ppem, int Width, int Height), RgbaImage> _colorGlyphScaled = [];

    // Area average of premultiplied pixels: each target pixel takes every source pixel it covers, weighted by the covered fraction.
    private static RgbaImage BoxDownscale(RgbaImage src, int tw, int th)
    {
        byte[] outPx = new byte[tw * th * 4];
        double kx = (double)src.Width / tw, ky = (double)src.Height / th;
        byte[] sp = src.Pixels;
        for (int y = 0; y < th; y++)
        {
            double y0 = y * ky, y1 = y0 + ky;
            for (int x = 0; x < tw; x++)
            {
                double x0 = x * kx, x1 = x0 + kx;
                double r = 0, g = 0, b = 0, a = 0, wsum = 0;
                for (int sy = (int)y0; sy < Math.Min(src.Height, (int)Math.Ceiling(y1)); sy++)
                {
                    double wy = Math.Min(sy + 1, y1) - Math.Max(sy, y0);
                    for (int sx = (int)x0; sx < Math.Min(src.Width, (int)Math.Ceiling(x1)); sx++)
                    {
                        double w = wy * (Math.Min(sx + 1, x1) - Math.Max(sx, x0));
                        int p = ((sy * src.Width) + sx) * 4;
                        double al = sp[p + 3] / 255.0 * w;
                        r += sp[p] * al;
                        g += sp[p + 1] * al;
                        b += sp[p + 2] * al;
                        a += al;
                        wsum += w;
                    }
                }

                int o = ((y * tw) + x) * 4;
                if (a > 0 && wsum > 0)
                {
                    outPx[o] = (byte)Math.Clamp((int)Math.Round(r / a), 0, 255);
                    outPx[o + 1] = (byte)Math.Clamp((int)Math.Round(g / a), 0, 255);
                    outPx[o + 2] = (byte)Math.Clamp((int)Math.Round(b / a), 0, 255);
                    outPx[o + 3] = (byte)Math.Clamp((int)Math.Round(a / wsum * 255), 0, 255);
                }
            }
        }

        return new RgbaImage(tw, th, outPx);
    }

    // A run in a color bitmap font (CBDT/CBLC, as Noto Color Emoji): each glyph is its PNG, scaled from the strike's pixels per em to
    // the run's font size and placed by the glyph's bearings. The bitmap carries its own colors, so the text color's hue does not apply, but its
    // alpha does, as in Chrome: a translucent text color fades the glyph.
    private void DrawColorBitmapGlyphs(in DisplayItem it)
    {
        GlyphRunView run = it.GlyphRun;
        if (run.Blur > 0f)
        {
            return; // a blurred shadow of a color bitmap is not drawn
        }

        FontFace face = run.Face;
        ReadOnlySpan<int> ids = run.GlyphIds;
        ReadOnlySpan<float> xs = run.X, ys = run.Y;
        for (int i = 0; i < ids.Length; i++)
        {
            // The strike for the size the glyph is drawn at on the device (sbix fonts have several; CBDT fonts use their largest).
            if (!ColorBitmapGlyphs.TryGet(face, ids[i], run.FontSize * ScaleOf(_ctm), out ColorBitmapGlyph g))
            {
                continue;
            }

            if (!_colorGlyphs.TryGetValue((face, ids[i], g.Ppem), out RgbaImage? img))
            {
                img = ColorGlyphBitmaps.Decode(g.Png.Span);
                _colorGlyphs[(face, ids[i], g.Ppem)] = img;
            }

            if (img is null)
            {
                continue;
            }

            float k = run.FontSize / g.Ppem;
            float left = run.OriginX + xs[i] + (g.BearingX * k);
            float top = run.OriginY + ys[i] - (g.BearingY * k);
            // The PNG may be a different size than the metrics say; the metrics decide the box, the pixels fill it.
            var dst = new RectF(left, top, g.Width * k, g.Height * k);
            // A strike is far larger than the glyph is drawn (109 px per em against 16 px text): averaging the covered pixels first
            // keeps the picture smooth where sampling a few of them would give hard stair steps.
            float scale = ScaleOf(_ctm);
            int tw = Math.Max(1, (int)Math.Round(dst.Width * scale)), th = Math.Max(1, (int)Math.Round(dst.Height * scale));
            if (img.Width >= 2 * tw || img.Height >= 2 * th)
            {
                if (!_colorGlyphScaled.TryGetValue((face, ids[i], g.Ppem, tw, th), out RgbaImage? small))
                {
                    small = BoxDownscale(img, tw, th);
                    _colorGlyphScaled[(face, ids[i], g.Ppem, tw, th)] = small;
                }

                img = small;
            }

            Matrix3x2 srcToLocal = new(dst.Width / img.Width, 0, 0, dst.Height / img.Height, dst.X, dst.Y);
            Brush brush = new ImageSamplerBrush(img, default, srcToLocal * _ctm, smooth: true);
            DrawPath(brush, Shapes.Rect(dst), IntersectionRule.NonZero, Math.Clamp(run.Color.A, 0f, 1f));
        }
    }

    private readonly Dictionary<(FontFace Face, int Glyph, int Ppem), ColorGlyphPicture?> _svgGlyphs = [];

    // A glyph of an SVG font, rendered at the size it is drawn at on the device and placed by its box in em. False when the font has no
    // document for the glyph, so the caller draws its outline.
    private bool DrawSvgGlyph(in GlyphRunView run, FontFace face, int glyph, float x, float y)
    {
        double ppem = run.FontSize * ScaleOf(_ctm);
        int key = (int)Math.Clamp(Math.Ceiling(ppem), 1, 512);
        if (!_svgGlyphs.TryGetValue((face, glyph, key), out ColorGlyphPicture? bmp))
        {
            bmp = ColorGlyphBitmaps.RenderSvgGlyph(face, glyph, key);
            _svgGlyphs[(face, glyph, key)] = bmp;
        }

        if (bmp is null)
        {
            return false;
        }

        float size = run.FontSize;
        var dst = new RectF(run.OriginX + x + (bmp.LeftEm * size), run.OriginY + y - (bmp.TopEm * size), bmp.WidthEm * size, bmp.HeightEm * size);
        Matrix3x2 srcToLocal = new(dst.Width / bmp.Image.Width, 0, 0, dst.Height / bmp.Image.Height, dst.X, dst.Y);
        Brush brush = new ImageSamplerBrush(bmp.Image, default, srcToLocal * _ctm, smooth: true);
        DrawPath(brush, Shapes.Rect(dst), IntersectionRule.NonZero, Math.Clamp(run.Color.A, 0f, 1f));
        return true;
    }
}
