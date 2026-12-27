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

    private readonly Dictionary<(FontFace Face, int Glyph, int Ppem, double Width, double Height, int OffsetX, int OffsetY), RgbaImage> _colorGlyphScaled = [];

    // Area average of premultiplied pixels: each target pixel takes every source pixel it covers, weighted by the covered fraction. Target
    // pixel 0 starts (ox, oy) target pixels before the picture and the picture is w by h target pixels, so a part of a target pixel that lies
    // outside the picture counts as transparent.
    private static RgbaImage BoxDownscale(RgbaImage src, int tw, int th, double w0, double h0, double ox, double oy)
    {
        byte[] outPx = new byte[tw * th * 4];
        double kx = src.Width / w0, ky = src.Height / h0;
        byte[] sp = src.Pixels;
        for (int y = 0; y < th; y++)
        {
            double y0 = (y - oy) * ky, y1 = y0 + ky;
            for (int x = 0; x < tw; x++)
            {
                double x0 = (x - ox) * kx, x1 = x0 + kx;
                double r = 0, g = 0, b = 0, a = 0;
                for (int sy = Math.Max(0, (int)Math.Floor(y0)); sy < Math.Min(src.Height, (int)Math.Ceiling(y1)); sy++)
                {
                    double wy = Math.Min(sy + 1, y1) - Math.Max(sy, y0);
                    for (int sx = Math.Max(0, (int)Math.Floor(x0)); sx < Math.Min(src.Width, (int)Math.Ceiling(x1)); sx++)
                    {
                        double w = wy * (Math.Min(sx + 1, x1) - Math.Max(sx, x0));
                        int p = ((sy * src.Width) + sx) * 4;
                        double al = sp[p + 3] / 255.0 * w;
                        r += sp[p] * al;
                        g += sp[p + 1] * al;
                        b += sp[p + 2] * al;
                        a += al;
                    }
                }

                int o = ((y * tw) + x) * 4;
                if (a > 0)
                {
                    outPx[o] = (byte)Math.Clamp((int)Math.Round(r / a), 0, 255);
                    outPx[o + 1] = (byte)Math.Clamp((int)Math.Round(g / a), 0, 255);
                    outPx[o + 2] = (byte)Math.Clamp((int)Math.Round(b / a), 0, 255);
                    outPx[o + 3] = (byte)Math.Clamp((int)Math.Round(a / (kx * ky) * 255), 0, 255);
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
            double wide = dst.Width * scale, high = dst.Height * scale;
            Brush brush;
            if (wide >= 0.5 && high >= 0.5 && (img.Width >= 2 * wide || img.Height >= 2 * high))
            {
                // Unrotated, the average is taken straight onto the device pixels, so the glyph's ink stays inside the pixels it covers;
                // scaling to a whole size first and sampling that again would smear it by up to a pixel.
                bool aligned = _ctm.M12 == 0f && _ctm.M21 == 0f && _ctm.M11 > 0f && _ctm.M22 > 0f;
                double devX = (dst.X * _ctm.M11) + _ctm.M31, devY = (dst.Y * _ctm.M22) + _ctm.M32;
                int ox = aligned ? (int)Math.Round((devX - Math.Floor(devX)) * 16) : 0, oy = aligned ? (int)Math.Round((devY - Math.Floor(devY)) * 16) : 0;
                if (aligned)
                {
                    wide = dst.Width * _ctm.M11;
                    high = dst.Height * _ctm.M22;
                }
                else
                {
                    wide = Math.Max(1, Math.Round(wide));
                    high = Math.Max(1, Math.Round(high));
                }

                int tw = (int)Math.Ceiling(wide + (ox / 16.0)), th = (int)Math.Ceiling(high + (oy / 16.0));
                if (!_colorGlyphScaled.TryGetValue((face, ids[i], g.Ppem, wide, high, ox, oy), out RgbaImage? small))
                {
                    small = BoxDownscale(img, tw, th, wide, high, ox / 16.0, oy / 16.0);
                    _colorGlyphScaled[(face, ids[i], g.Ppem, wide, high, ox, oy)] = small;
                }

                Matrix3x2 toDevice = aligned
                    ? new Matrix3x2(1, 0, 0, 1, (float)Math.Floor(devX), (float)Math.Floor(devY))
                    : new Matrix3x2(dst.Width / small.Width, 0, 0, dst.Height / small.Height, dst.X, dst.Y) * _ctm;
                if (aligned)
                {
                    dst = new RectF((float)((Math.Floor(devX) - _ctm.M31) / _ctm.M11), (float)((Math.Floor(devY) - _ctm.M32) / _ctm.M22), small.Width / _ctm.M11, small.Height / _ctm.M22);
                }

                brush = new ImageSamplerBrush(small, default, ToSurface(toDevice), smooth: true, _off);
            }
            else
            {
                Matrix3x2 srcToLocal = new(dst.Width / img.Width, 0, 0, dst.Height / img.Height, dst.X, dst.Y);
                brush = new ImageSamplerBrush(img, default, ToSurface(srcToLocal * _ctm), smooth: true, _off);
            }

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
        Brush brush = new ImageSamplerBrush(bmp.Image, default, ToSurface(srcToLocal * _ctm), smooth: true, _off);
        DrawPath(brush, Shapes.Rect(dst), IntersectionRule.NonZero, Math.Clamp(run.Color.A, 0f, 1f));
        return true;
    }
}
