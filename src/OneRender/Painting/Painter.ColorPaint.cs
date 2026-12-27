using System.Numerics;
using OneRender.Layout;
using OneRender.Style;
using OneRender.Text;
using OneRender.Tree;

namespace OneRender.Painting;

// COLR version 1 colour glyphs (OpenType COLR, Paint tables) lowered to ordinary display list items: a transform from font units to the
// page, the glyph outlines as clip paths, fills with solid and gradient paints, groups with blend modes. Backends and external drawers
// need nothing beyond the item kinds they already draw.
public sealed partial class Painter
{
    private const int MaxPaintDepth = 24;
    private const int MaxPaintNodes = 4096;
    private const int MaxPaintStops = 256;

    private int _paintNodes;
    private uint _paintSeq;
    private ulong _paintSeed;
    private PathBuffer? _glyphPath;
    private GradientStop[] _paintStops = new GradientStop[MaxPaintStops * 2 + 4];
    private float[] _paintOffsets = new float[MaxPaintStops];
    private PaintColor[] _paintColors = new PaintColor[MaxPaintStops];
    private ColorGlyphLayers? _paintLayers;
    private OneFont.FontFace? _paintFace;
    private PaintColor _paintForeground;
    private int _paintPalette;
    private PaletteRule? _paintRule;

    private ItemId PaintId() => new(unchecked(_paintSeed + ((ulong)++_paintSeq * 0x9E3779B97F4A7C15UL)));

    // One COLR glyph (version 0 layers or a version 1 paint graph) as a small display list, for hosts that draw a glyph on their own surface.
    // The list is in pixels with the glyph's pen position at (originX, baseline), through the same code that paints page text, so the pixels
    // match. Null when the face has no colour data for the glyph.
    internal static DisplayList? LowerColorGlyph(OneFont.FontFace face, int glyph, double fontSize, PaintColor foreground, int palette, float originX, float baseline, out RectF clipBox)
    {
        clipBox = default;
        ColorGlyphLayers? layers = ColorGlyphLayers.For(face);
        if (layers is null || !(fontSize > 0))
        {
            return null;
        }

        if (palette < 0 || palette >= layers.PaletteCount)
        {
            palette = 0;
        }

        bool paint = layers.HasPaints && layers.TryGetPaint(glyph, out _);
        bool v0 = !paint && layers.TryGetLayers(glyph, out _, out _);
        if (!paint && !v0)
        {
            return null;
        }

        var painter = new Painter { _list = new DisplayList() };
        var run = new GlyphRun(face, fontSize, 0, 1, 0, 0, false);
        if (paint)
        {
            if (layers.TryGetClip(glyph, out float x0, out float y0, out float x1, out float y1))
            {
                float s = (float)fontSize / Math.Max(1, face.UnitsPerEm);
                clipBox = new RectF(x0 * s, y0 * s, (x1 - x0) * s, (y1 - y0) * s);
            }

            painter.TryDrawPaintGraph(ItemId.Of(1, 7, 0), in run, layers, glyph, 0, 0, originX, baseline, foreground, palette, null, 0);
            return painter._list;
        }

        layers.TryGetLayers(glyph, out int first, out int n);
        var ids = new int[1];
        float[] zero = [0f];
        int[] cluster = [0];
        for (int k = 0; k < n; k++)
        {
            layers.GetLayer(first + k, out int layerGlyph, out int entry);
            PaintColor c = entry == 0xFFFF ? foreground : PaletteColor(layers, palette, null, entry, foreground);
            if (c.IsTransparent)
            {
                continue;
            }

            ids[0] = layerGlyph;
            painter._list.DrawGlyphRun(ItemId.Of(1, 8, (ushort)k), face, (float)fontSize, originX, baseline, c, ids, zero, zero, cluster, default, false, 0f, false);
        }

        return painter._list;
    }

    // Draws the paint graph of one base glyph; false when the glyph has none (the caller draws its version 0 layers or its outline).
    private bool TryDrawPaintGraph(ItemId id, in GlyphRun run, ColorGlyphLayers layers, int glyph, float x, float y, float ox, float oy, PaintColor color, int palette, PaletteRule? rule, int gi)
    {
        if (!layers.HasPaints || !layers.TryGetPaint(glyph, out int root) || _scopes + (3 * MaxPaintDepth) + 8 >= MaxScopes)
        {
            return false;
        }

        float upem = Math.Max(1, run.Face.UnitsPerEm);
        float s = (float)run.FontSize / upem;
        _paintLayers = layers;
        _paintFace = run.Face;
        _paintForeground = color;
        _paintPalette = palette;
        _paintRule = rule;
        _paintNodes = 0;
        _paintSeq = 0;
        _paintSeed = unchecked((id.Value ^ 0x5E00000000000000UL) + ((ulong)(uint)gi * 0xBF58476D1CE4E5B9UL));

        int before = _scopes;
        _list.PushTransform(PaintId(), new Matrix3x2(s, 0, 0, -s, ox + x, SnapBaseline(oy) + y));
        _scopes++;
        RectF extent;
        if (layers.TryGetClip(glyph, out float cx0, out float cy0, out float cx1, out float cy1))
        {
            extent = new RectF(cx0, cy0, Math.Max(0, cx1 - cx0), Math.Max(0, cy1 - cy0));
            _list.PushClipRect(PaintId(), extent);
            _scopes++;
        }
        else
        {
            extent = new RectF(-upem, -upem, 3 * upem, 3 * upem);
        }

        LowerPaint(root, extent, 0, glyph);
        while (_scopes > before)
        {
            if (_scopes - before == 1)
            {
                _list.PopTransform();
            }
            else
            {
                _list.PopClip();
            }

            _scopes--;
        }

        _paintLayers = null;
        _paintFace = null;
        _paintRule = null;
        return true;
    }

    // One Paint table. `extent` is the area a fill covers, in the current coordinate space (font units under the transforms pushed so far).
    private void LowerPaint(int p, RectF extent, int depth, int baseGlyph)
    {
        ColorGlyphLayers L = _paintLayers!;
        if (p <= 0 || depth > MaxPaintDepth || ++_paintNodes > MaxPaintNodes || extent.IsEmpty)
        {
            return;
        }

        int format = L.U8(p);
        switch (format)
        {
            case 1: // PaintColrLayers
            {
                int n = L.U8(p + 1);
                long first = L.U32(p + 2);
                for (int i = 0; i < n; i++)
                {
                    LowerPaint(L.LayerPaint(first + i), extent, depth + 1, baseGlyph);
                }

                break;
            }

            case 2:
            case 3: // PaintSolid
                FillSolid(extent, L.U16(p + 1), L.F2Dot14(p + 3));
                break;

            case 4:
            case 5:
                FillLinear(p, extent, format == 5);
                break;

            case 6:
            case 7:
                FillRadial(p, extent, format == 7);
                break;

            case 8:
            case 9:
                FillSweep(p, extent, format == 9);
                break;

            case 10: // PaintGlyph
            {
                int child = L.Sub24(p + 1, p);
                int glyph = L.U16(p + 4);
                OneFont.GlyphOutline outline = _paintFace!.GetOutline(glyph);
                if (outline.IsEmpty || _scopes + 2 >= MaxScopes)
                {
                    break;
                }

                PathBuffer path = _glyphPath ??= new PathBuffer();
                path.Clear();
                (_pathSink ??= new PathSink()).Path = path;
                outline.Write(_pathSink);
                (float minX, float minY, float maxX, float maxY) = outline.ControlBox();
                _list.PushClipPath(PaintId(), path);
                _scopes++;
                LowerPaint(child, new RectF(minX, minY, maxX - minX, maxY - minY), depth + 1, baseGlyph);
                _list.PopClip();
                _scopes--;
                break;
            }

            case 11: // PaintColrGlyph
                if (L.TryGetPaint(L.U16(p + 1), out int other) && other != p)
                {
                    LowerPaint(other, extent, depth + 1, baseGlyph);
                }

                break;

            case 12:
            case 13:
            {
                int t = L.Sub24(p + 4, p);
                if (t == 0)
                {
                    break;
                }

                var m = new Matrix3x2(L.Fixed(t), L.Fixed(t + 4), L.Fixed(t + 8), L.Fixed(t + 12), L.Fixed(t + 16), L.Fixed(t + 20));
                Transformed(L.Sub24(p + 1, p), m, extent, depth, baseGlyph);
                break;
            }

            case 14:
            case 15:
                Transformed(L.Sub24(p + 1, p), Matrix3x2.CreateTranslation(L.I16(p + 4), L.I16(p + 6)), extent, depth, baseGlyph);
                break;

            case 16:
            case 17:
                Transformed(L.Sub24(p + 1, p), Matrix3x2.CreateScale(L.F2Dot14(p + 4), L.F2Dot14(p + 6)), extent, depth, baseGlyph);
                break;

            case 18:
            case 19:
                Transformed(L.Sub24(p + 1, p), AroundCenter(Matrix3x2.CreateScale(L.F2Dot14(p + 4), L.F2Dot14(p + 6)), L.I16(p + 8), L.I16(p + 10)), extent, depth, baseGlyph);
                break;

            case 20:
            case 21:
                Transformed(L.Sub24(p + 1, p), Matrix3x2.CreateScale(L.F2Dot14(p + 4)), extent, depth, baseGlyph);
                break;

            case 22:
            case 23:
                Transformed(L.Sub24(p + 1, p), AroundCenter(Matrix3x2.CreateScale(L.F2Dot14(p + 4)), L.I16(p + 6), L.I16(p + 8)), extent, depth, baseGlyph);
                break;

            case 24:
            case 25:
                Transformed(L.Sub24(p + 1, p), Matrix3x2.CreateRotation(L.F2Dot14(p + 4) * MathF.PI), extent, depth, baseGlyph);
                break;

            case 26:
            case 27:
                Transformed(L.Sub24(p + 1, p), AroundCenter(Matrix3x2.CreateRotation(L.F2Dot14(p + 4) * MathF.PI), L.I16(p + 6), L.I16(p + 8)), extent, depth, baseGlyph);
                break;

            case 28:
            case 29:
                Transformed(L.Sub24(p + 1, p), Skew(L.F2Dot14(p + 4), L.F2Dot14(p + 6)), extent, depth, baseGlyph);
                break;

            case 30:
            case 31:
                Transformed(L.Sub24(p + 1, p), AroundCenter(Skew(L.F2Dot14(p + 4), L.F2Dot14(p + 6)), L.I16(p + 8), L.I16(p + 10)), extent, depth, baseGlyph);
                break;

            case 32:
                Composite(L.Sub24(p + 1, p), L.U8(p + 4), L.Sub24(p + 5, p), extent, depth, baseGlyph);
                break;
        }
    }

    // Rotation and skew angles are in units of 180 degrees, counter-clockwise (COLR: PaintRotate, PaintSkew). Skew: yx = tan(y angle), xy = -tan(x angle).
    private static Matrix3x2 Skew(float xAngle, float yAngle) => new(1, MathF.Tan(yAngle * MathF.PI), -MathF.Tan(xAngle * MathF.PI), 1, 0, 0);

    private static Matrix3x2 AroundCenter(Matrix3x2 m, float cx, float cy) => Matrix3x2.CreateTranslation(-cx, -cy) * m * Matrix3x2.CreateTranslation(cx, cy);

    private void Transformed(int child, Matrix3x2 m, RectF extent, int depth, int baseGlyph)
    {
        if (child == 0 || _scopes + 2 >= MaxScopes || !Matrix3x2.Invert(m, out Matrix3x2 inv) || !IsFinite(m))
        {
            return;
        }

        // The fills below cover the same page area as before, which in the child's space is the extent run through the inverse.
        Vector2 a = Vector2.Transform(new Vector2(extent.X, extent.Y), inv);
        Vector2 b = Vector2.Transform(new Vector2(extent.Right, extent.Y), inv);
        Vector2 c = Vector2.Transform(new Vector2(extent.X, extent.Bottom), inv);
        Vector2 d = Vector2.Transform(new Vector2(extent.Right, extent.Bottom), inv);
        float x0 = Math.Min(Math.Min(a.X, b.X), Math.Min(c.X, d.X)), x1 = Math.Max(Math.Max(a.X, b.X), Math.Max(c.X, d.X));
        float y0 = Math.Min(Math.Min(a.Y, b.Y), Math.Min(c.Y, d.Y)), y1 = Math.Max(Math.Max(a.Y, b.Y), Math.Max(c.Y, d.Y));
        if (!float.IsFinite(x0 + x1 + y0 + y1) || Math.Abs(x0) > 1e7f || Math.Abs(x1) > 1e7f || Math.Abs(y0) > 1e7f || Math.Abs(y1) > 1e7f)
        {
            return;
        }

        _list.PushTransform(PaintId(), m);
        _scopes++;
        LowerPaint(child, new RectF(x0, y0, x1 - x0, y1 - y0), depth + 1, baseGlyph);
        _list.PopTransform();
        _scopes--;
    }

    private static bool IsFinite(in Matrix3x2 m) => float.IsFinite(m.M11 + m.M12 + m.M21 + m.M22 + m.M31 + m.M32);

    // PaintComposite (COLR; the operators are those of W3C Compositing 1). Blend modes and plus map to group blend modes. The Porter-Duff
    // operators that keep one side only where the other is, or is not, mask it with the other side's alpha.
    private void Composite(int source, int mode, int backdrop, RectF extent, int depth, int baseGlyph)
    {
        if (mode == 0 || _scopes + 6 >= MaxScopes)
        {
            return;
        }

        switch (mode)
        {
            case 1: // src
                LowerPaint(source, extent, depth + 1, baseGlyph);
                return;
            case 2: // dest
                LowerPaint(backdrop, extent, depth + 1, baseGlyph);
                return;
            case 4: // dest-over
                LowerPaint(source, extent, depth + 1, baseGlyph);
                LowerPaint(backdrop, extent, depth + 1, baseGlyph);
                return;
            case 5: // src-in
                Masked(source, backdrop, false, extent, depth, baseGlyph);
                return;
            case 6: // dest-in
                Masked(backdrop, source, false, extent, depth, baseGlyph);
                return;
            case 7: // src-out
                Masked(source, backdrop, true, extent, depth, baseGlyph);
                return;
            case 8: // dest-out
                Masked(backdrop, source, true, extent, depth, baseGlyph);
                return;
            case 9: // src-atop: the backdrop outside the source plus the source inside the backdrop
            case 10: // dest-atop: the two the other way round
            case 11: // xor: each outside the other
                _list.PushGroup(PaintId(), 1f);
                _scopes++;
                Masked(mode == 10 ? source : backdrop, mode == 10 ? backdrop : source, true, extent, depth, baseGlyph);
                _list.PushGroup(PaintId(), 1f, BlendMode.PlusLighter);
                _scopes++;
                Masked(mode == 10 ? backdrop : source, mode == 10 ? source : backdrop, mode == 11, extent, depth, baseGlyph);
                _list.PopGroup();
                _scopes--;
                _list.PopGroup();
                _scopes--;
                return;
        }

        BlendMode blend = mode switch
        {
            12 => BlendMode.PlusLighter,
            13 => BlendMode.Screen,
            14 => BlendMode.Overlay,
            15 => BlendMode.Darken,
            16 => BlendMode.Lighten,
            17 => BlendMode.ColorDodge,
            18 => BlendMode.ColorBurn,
            19 => BlendMode.HardLight,
            20 => BlendMode.SoftLight,
            21 => BlendMode.Difference,
            22 => BlendMode.Exclusion,
            23 => BlendMode.Multiply,
            24 => BlendMode.Hue,
            25 => BlendMode.Saturation,
            26 => BlendMode.Color,
            27 => BlendMode.Luminosity,
            _ => BlendMode.Normal,
        };

        _list.PushGroup(PaintId(), 1f);
        _scopes++;
        LowerPaint(backdrop, extent, depth + 1, baseGlyph);
        _list.PushGroup(PaintId(), 1f, blend);
        _scopes++;
        LowerPaint(source, extent, depth + 1, baseGlyph);
        _list.PopGroup();
        _scopes--;
        _list.PopGroup();
        _scopes--;
    }

    // Draws one side of a composite where the other side's alpha is (src-in, dest-in) or is not (src-out, dest-out).
    private void Masked(int paint, int by, bool outside, RectF extent, int depth, int baseGlyph)
    {
        _list.PushMask(PaintId());
        _list.PushMaskLayer(PaintId(), MaskLayerMode.Alpha, MaskCompositeOp.Add);
        _scopes += 2;
        LowerPaint(by, extent, depth + 1, baseGlyph);
        _list.PopMaskLayer();
        if (outside)
        {
            // Mask layers combine as coverage: an opaque layer composited source-out over the other side leaves one minus its alpha.
            _list.PushMaskLayer(PaintId(), MaskLayerMode.Alpha, MaskCompositeOp.Subtract);
            _list.FillRect(PaintId(), extent, OneRender.Painting.Paint.FromColor(new PaintColor(0, 0, 0, 1f)));
            _list.PopMaskLayer();
        }

        _scopes--;
        LowerPaint(paint, extent, depth + 1, baseGlyph);
        _list.PopMask();
        _scopes--;
    }

    // ---- fills

    private PaintColor StopColor(int paletteIndex, float alpha)
    {
        PaintColor c = paletteIndex == 0xFFFF ? _paintForeground : PaletteColor(_paintLayers!, _paintPalette, _paintRule, paletteIndex, _paintForeground);
        return new PaintColor(c.R, c.G, c.B, Math.Clamp(c.A * alpha, 0f, 1f));
    }

    private void FillSolid(RectF extent, int paletteIndex, float alpha)
    {
        PaintColor c = StopColor(paletteIndex, alpha);
        if (!c.IsTransparent)
        {
            _list.FillRect(PaintId(), extent, OneRender.Painting.Paint.FromColor(c));
        }
    }

    // Reads a ColorLine (or VarColorLine) into _paintStops sorted by offset. Returns the stop count; lo and hi are the first and last offsets.
    private int ReadColorLine(int line, bool variable, out int extend, out float lo, out float hi)
    {
        ColorGlyphLayers L = _paintLayers!;
        extend = L.U8(line);
        int n = Math.Min(L.U16(line + 1), MaxPaintStops);
        int stride = variable ? 10 : 6;
        int count = 0;
        for (int i = 0; i < n; i++)
        {
            int at = line + 3 + (i * stride);
            float off = L.F2Dot14(at);
            PaintColor col = StopColor(L.U16(at + 2), L.F2Dot14(at + 4));
            int k = count++;
            while (k > 0 && _paintOffsets[k - 1] > off)
            {
                _paintOffsets[k] = _paintOffsets[k - 1];
                _paintColors[k] = _paintColors[k - 1];
                k--;
            }

            _paintOffsets[k] = off;
            _paintColors[k] = col;
        }

        lo = count > 0 ? _paintOffsets[0] : 0;
        hi = count > 0 ? _paintOffsets[count - 1] : 0;
        return count;
    }

    private void FillLinear(int p, RectF extent, bool variable)
    {
        ColorGlyphLayers L = _paintLayers!;
        int line = L.Sub24(p + 1, p);
        if (line == 0)
        {
            return;
        }

        int n = ReadColorLine(line, variable, out int extend, out float lo, out float hi);
        if (n == 0)
        {
            return;
        }

        float x0 = L.I16(p + 4), y0 = L.I16(p + 6), x1 = L.I16(p + 8), y1 = L.I16(p + 10), x2 = L.I16(p + 12), y2 = L.I16(p + 14);
        // The gradient line runs from p0 to the projection of p1 on the line through p0 perpendicular to p0p2 (COLR, PaintLinearGradient).
        float dx = x1 - x0, dy = y1 - y0, rx = x2 - x0, ry = y2 - y0;
        float nx = -ry, ny = rx;
        float nl = (nx * nx) + (ny * ny);
        float ex, ey;
        if (nl > 1e-12f)
        {
            float k = ((dx * nx) + (dy * ny)) / nl;
            ex = nx * k;
            ey = ny * k;
        }
        else
        {
            ex = dx;
            ey = dy;
        }

        if (((ex * ex) + (ey * ey) < 1e-12f) || hi <= lo)
        {
            _list.FillRect(PaintId(), extent, OneRender.Painting.Paint.FromColor(_paintColors[n - 1]));
            return;
        }

        float ax = x0 + (ex * lo), ay = y0 + (ey * lo), bx = x0 + (ex * hi), by = y0 + (ey * hi);
        int m = BuildStops(n, lo, hi, extend, out bool repeating);
        if (extend == 2)
        {
            bx = ax + ((bx - ax) * 2f);
            by = ay + ((by - ay) * 2f);
        }

        Paint paint = _list.LinearGradient(ax, ay, bx, by, _paintStops.AsSpan(0, m), repeating);
        _list.FillRect(PaintId(), extent, paint);
    }

    // Normalizes the sorted stops to 0..1 into _paintStops; reflect lists them forward and then backward over 0..1 (the line is then doubled).
    private int BuildStops(int n, float lo, float hi, int extend, out bool repeating)
    {
        float span = hi - lo;
        int m = 0;
        for (int i = 0; i < n; i++)
        {
            float o = (_paintOffsets[i] - lo) / span;
            _paintStops[m++] = new GradientStop(extend == 2 ? o * 0.5f : o, _paintColors[i]);
        }

        if (extend == 2)
        {
            for (int i = n - 1; i >= 0; i--)
            {
                float o = (_paintOffsets[i] - lo) / span;
                _paintStops[m++] = new GradientStop(1f - (o * 0.5f), _paintColors[i]);
            }
        }

        repeating = extend != 0;
        return m;
    }

    private void FillRadial(int p, RectF extent, bool variable)
    {
        ColorGlyphLayers L = _paintLayers!;
        int line = L.Sub24(p + 1, p);
        if (line == 0)
        {
            return;
        }

        int n = ReadColorLine(line, variable, out int extend, out float lo, out float hi);
        if (n == 0)
        {
            return;
        }

        float x0 = L.I16(p + 4), y0 = L.I16(p + 6), r0 = L.U16(p + 8), x1 = L.I16(p + 10), y1 = L.I16(p + 12), r1 = L.U16(p + 14);
        if (r0 > r1)
        {
            (x0, x1) = (x1, x0);
            (y0, y1) = (y1, y0);
            (r0, r1) = (r1, r0);
            // The stops run the other way along the same gradient.
            for (int i = 0, j = n - 1; i < j; i++, j--)
            {
                (_paintOffsets[i], _paintOffsets[j]) = (_paintOffsets[j], _paintOffsets[i]);
                (_paintColors[i], _paintColors[j]) = (_paintColors[j], _paintColors[i]);
            }

            for (int i = 0; i < n; i++)
            {
                _paintOffsets[i] = lo + hi - _paintOffsets[i];
            }
        }

        if (hi <= lo || r1 <= 0)
        {
            _list.FillRect(PaintId(), extent, OneRender.Painting.Paint.FromColor(_paintColors[n - 1]));
            return;
        }

        // Offset t of the gradient is the circle of radius r0 + t (r1 - r0); the list's radial gradient has offset 1 at radius R (the
        // outer circle, doubled for reflect). Circles with different centres draw as the outer circle's concentric gradient (docs/color-glyphs.md).
        float rOuter = extend == 2 ? r1 * 2f : r1;
        int m = 0;
        float first = ((r0 + (lo * (r1 - r0))) / rOuter);
        if (extend == 0 && first > 0f)
        {
            _paintStops[m++] = new GradientStop(0f, _paintColors[0]);
        }

        for (int i = 0; i < n; i++)
        {
            float t = _paintOffsets[i];
            float u = (r0 + (t * (r1 - r0))) / rOuter;
            _paintStops[m++] = new GradientStop(Math.Clamp(u, 0f, 1f), _paintColors[i]);
        }

        if (extend == 2)
        {
            for (int i = n - 1; i >= 0; i--)
            {
                float t = _paintOffsets[i];
                float u = (r0 + (t * (r1 - r0))) / rOuter;
                _paintStops[m++] = new GradientStop(Math.Clamp(1f - u, 0f, 1f), _paintColors[i]);
            }
        }

        if (extend == 0 && _paintStops[m - 1].Offset < 1f)
        {
            _paintStops[m++] = new GradientStop(1f, _paintColors[n - 1]);
        }

        Paint paint = _list.RadialGradient(x1, y1, rOuter, rOuter, _paintStops.AsSpan(0, m), extend != 0);
        _list.FillRect(PaintId(), extent, paint);
    }

    private void FillSweep(int p, RectF extent, bool variable)
    {
        ColorGlyphLayers L = _paintLayers!;
        int line = L.Sub24(p + 1, p);
        if (line == 0)
        {
            return;
        }

        int n = ReadColorLine(line, variable, out int extend, out float lo, out float hi);
        if (n == 0)
        {
            return;
        }

        float cx = L.I16(p + 4), cy = L.I16(p + 6);
        // Angles are in units of 180 degrees with a bias of 1.0 (COLR, PaintSweepGradient), counter-clockwise from +x with y up.
        float a0 = (L.F2Dot14(p + 8) + 1f) * 180f, a1 = (L.F2Dot14(p + 10) + 1f) * 180f;
        if (a1 < a0)
        {
            a1 += 360f;
        }

        float sweep = Math.Clamp((a1 - a0) / 360f, 1e-4f, 1000f);
        int m = 0;
        for (int i = 0; i < n; i++)
        {
            _paintStops[m++] = new GradientStop(_paintOffsets[i] * sweep, _paintColors[i]);
        }

        if (extend == 0 && sweep < 1f)
        {
            if (_paintStops[m - 1].Offset < sweep)
            {
                _paintStops[m++] = new GradientStop(sweep, _paintColors[n - 1]);
            }

            _paintStops[m++] = new GradientStop(1f, _paintColors[n - 1]);
        }

        // The list measures clockwise from "up" with y down; font units have y up, so a font angle t is the list angle t + 90 degrees.
        float from = (a0 + 90f) * (MathF.PI / 180f);
        Paint paint = _list.ConicGradient(cx, cy, from, _paintStops.AsSpan(0, m), extend != 0 && sweep < 1f);
        _list.FillRect(PaintId(), extent, paint);
    }

    private PathSink? _pathSink;

    private sealed class PathSink : OneFont.IOutlineSink
    {
        public PathBuffer Path = null!;

        public void MoveTo(float x, float y) => Path.MoveTo(x, y);

        public void LineTo(float x, float y) => Path.LineTo(x, y);

        public void QuadTo(float cx, float cy, float x, float y) => Path.QuadTo(cx, cy, x, y);

        public void CubicTo(float c1x, float c1y, float c2x, float c2y, float x, float y) => Path.CubicTo(c1x, c1y, c2x, c2y, x, y);

        public void Close() => Path.Close();
    }
}
