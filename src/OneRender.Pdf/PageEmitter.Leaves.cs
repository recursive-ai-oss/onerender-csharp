using OneFont;
using System.Numerics;
using OnePdf;
using OneRender.Image;
using OneRender.Painting;
using OneRender.Text;

namespace OneRender.Pdf;

internal sealed partial class PageEmitter
{
    /// <summary>A rectangle, rounded rectangle or path, to be written and then filled or clipped.</summary>
    private readonly ref struct Shape
    {
        private readonly byte _kind;
        private readonly RectF _rect;
        private readonly CornerRadii _radii;
        private readonly ReadOnlySpan<byte> _verbs;
        private readonly ReadOnlySpan<float> _coords;

        public Shape(RectF rect)
        {
            _kind = 0;
            _rect = rect;
            _radii = default;
            _verbs = default;
            _coords = default;
            EvenOdd = false;
        }

        public Shape(RectF rect, CornerRadii radii)
        {
            _kind = 1;
            _rect = rect;
            _radii = radii;
            _verbs = default;
            _coords = default;
            EvenOdd = false;
        }

        public Shape(ReadOnlySpan<byte> verbs, ReadOnlySpan<float> coords, bool evenOdd)
        {
            _kind = 2;
            _rect = default;
            _radii = default;
            _verbs = verbs;
            _coords = coords;
            EvenOdd = evenOdd;
        }

        public bool EvenOdd { get; }

        public void Write(PdfContentBuilder b)
        {
            switch (_kind)
            {
                case 0:
                    b.Rectangle(_rect.X, _rect.Y, _rect.Width, _rect.Height);
                    break;
                case 1:
                    Geo.RoundedRect(b, _rect.X, _rect.Y, _rect.Width, _rect.Height, _radii);
                    break;
                default:
                    Geo.Verbs(b, _verbs, _coords);
                    break;
            }
        }
    }

    private void FillRectItem(in DisplayItem it)
    {
        RectF r = it.Rect;
        if (r.IsEmpty)
        {
            return;
        }

        FillShape(new Shape(r), it.Paint, in it);
    }

    private void FillShape(in Shape shape, in Paint paint, in DisplayItem it)
    {
        if (paint.Kind == PaintKind.Solid)
        {
            if (paint.Color.IsTransparent)
            {
                // Structure anchors (empty table cells) are transparent rectangles: they make the elements around them exist.
                EnsureStructure();
                return;
            }

            BeginLeaf(false, it.RootBounds);
            bool saved = BeginAlpha(paint.Color.A);
            Geo.SetFill(_b, paint.Color);
            shape.Write(_b);
            _b.Fill(shape.EvenOdd);
            EndAlpha(saved);
            return;
        }

        BeginLeaf(false, it.RootBounds);
        _b.Save();
        shape.Write(_b);
        _b.Clip(shape.EvenOdd);
        PaintGradient(it.Gradient, it.LocalBounds);
        _b.Restore();
    }

    // ------------------------------------------------------------------ borders

    private void BorderItem(in DisplayItem it)
    {
        RectF r = it.Rect;
        if (r.IsEmpty)
        {
            return;
        }

        BorderSide top = it.BorderTop, right = it.BorderRight, bottom = it.BorderBottom, left = it.BorderLeft;
        double wt = Math.Max(0, top.Width), wr = Math.Max(0, right.Width), wb = Math.Max(0, bottom.Width), wl = Math.Max(0, left.Width);
        if (wt + wr + wb + wl <= 0)
        {
            return;
        }

        // CSS Backgrounds 3 §5.3: where opposite widths exceed the box the inner corners are brought together in proportion.
        double sx = wl + wr > r.Width && wl + wr > 0 ? r.Width / (wl + wr) : 1;
        double sy = wt + wb > r.Height && wt + wb > 0 ? r.Height / (wt + wb) : 1;
        var geo = new BorderGeometry(r, it.Radii, wt * sy, wr * sx, wb * sy, wl * sx);

        BeginLeaf(false, it.RootBounds);
        if (IsPlainSolid(top, wt) && IsPlainSolid(right, wr) && IsPlainSolid(bottom, wb) && IsPlainSolid(left, wl) && top.Color == right.Color && top.Color == bottom.Color && top.Color == left.Color)
        {
            bool saved = BeginAlpha(top.Color.A);
            Geo.SetFill(_b, top.Color);
            geo.Ring(_b, 0, 1);
            _b.Fill(true);
            EndAlpha(saved);
            return;
        }

        // Four identical dashed or dotted sides are one line round the box, drawn once: cutting it at the diagonals leaves seams.
        if (top == right && top == bottom && top == left && top.Style is BorderStyle.Dashed or BorderStyle.Dotted && wt > 0)
        {
            DrawSide(in geo, -1, top, wt);
            return;
        }

        DrawSide(in geo, 0, top, wt);
        DrawSide(in geo, 1, right, wr);
        DrawSide(in geo, 2, bottom, wb);
        DrawSide(in geo, 3, left, wl);
    }

    private static bool IsPlainSolid(in BorderSide s, double width) => width > 0 && s.Style == BorderStyle.Solid && !s.Color.IsTransparent;

    private readonly struct BorderGeometry
    {
        public readonly RectF Rect;
        public readonly CornerRadii Radii;
        public readonly double Top, Right, Bottom, Left;

        public BorderGeometry(RectF rect, CornerRadii radii, double top, double right, double bottom, double left)
        {
            Rect = rect;
            Radii = radii;
            Top = top;
            Right = right;
            Bottom = bottom;
            Left = left;
        }

        /// <summary>The area between the outline inset by <paramref name="from"/> of the widths and the one inset by <paramref name="to"/>, as two subpaths (fill even-odd).</summary>
        public void Ring(PdfContentBuilder b, double from, double to)
        {
            Edge(b, from);
            Edge(b, to);
        }

        private void Edge(PdfContentBuilder b, double f)
        {
            double t = Top * f, rt = Right * f, bt = Bottom * f, l = Left * f;
            double w = Math.Max(0, Rect.Width - l - rt), h = Math.Max(0, Rect.Height - t - bt);
            Geo.RoundedRect(b, Rect.X + l, Rect.Y + t, w, h, Geo.Inner(Radii, t, rt, bt, l));
        }

        // Past the inner corner along the diagonal when the corner is rounded, or its curve would belong to no side.
        private static double Reach(double rx, double ry, double wx, double wy)
        {
            double k = Math.Min(wx > 0 ? rx / wx : double.PositiveInfinity, wy > 0 ? ry / wy : double.PositiveInfinity);
            return double.IsFinite(k) && k > 1 ? k : 1;
        }

        /// <summary>The part of the ring that belongs to a side: bounded by the diagonals from the outer to the inner corners (§5.3), carried on across a corner's curve.</summary>
        public void SideQuad(PdfContentBuilder b, int side)
        {
            double x = Rect.X, y = Rect.Y, r = Rect.Right, bo = Rect.Bottom;
            double kTl = Reach(Radii.TopLeftX, Radii.TopLeftY, Left, Top), kTr = Reach(Radii.TopRightX, Radii.TopRightY, Right, Top);
            double kBr = Reach(Radii.BottomRightX, Radii.BottomRightY, Right, Bottom), kBl = Reach(Radii.BottomLeftX, Radii.BottomLeftY, Left, Bottom);
            double tlx = x + (kTl * Left), tly = y + (kTl * Top), trx = Math.Max(tlx, r - (kTr * Right)), try_ = y + (kTr * Top);
            double blx = x + (kBl * Left), bly = Math.Max(tly, bo - (kBl * Bottom)), brx = Math.Max(blx, r - (kBr * Right)), bry = Math.Max(try_, bo - (kBr * Bottom));
            switch (side)
            {
                case 0:
                    b.MoveTo(x, y);
                    b.LineTo(r, y);
                    b.LineTo(trx, try_);
                    b.LineTo(tlx, tly);
                    break;
                case 1:
                    b.MoveTo(r, y);
                    b.LineTo(r, bo);
                    b.LineTo(brx, bry);
                    b.LineTo(trx, try_);
                    break;
                case 2:
                    b.MoveTo(r, bo);
                    b.LineTo(x, bo);
                    b.LineTo(blx, bly);
                    b.LineTo(brx, bry);
                    break;
                default:
                    b.MoveTo(x, bo);
                    b.LineTo(x, y);
                    b.LineTo(tlx, tly);
                    b.LineTo(blx, bly);
                    break;
            }

            b.ClosePath();
        }

        /// <summary>The middle line of the ring of a side, as a closed outline (for dashed and dotted sides).</summary>
        public void MiddleLine(PdfContentBuilder b)
        {
            double t = Top * 0.5, rt = Right * 0.5, bt = Bottom * 0.5, l = Left * 0.5;
            double w = Math.Max(0, Rect.Width - l - rt), h = Math.Max(0, Rect.Height - t - bt);
            Geo.RoundedRect(b, Rect.X + l, Rect.Y + t, w, h, Geo.Inner(Radii, t, rt, bt, l));
        }
    }

    private void DrawSide(in BorderGeometry g, int side, in BorderSide s, double width)
    {
        if (!(width > 0) || s.Style is BorderStyle.None or BorderStyle.Hidden || s.Color.IsTransparent)
        {
            return;
        }

        bool topLeft = side is 0 or 3;
        _b.Save();
        if (side >= 0)
        {
            g.SideQuad(_b, side);
            _b.Clip();
        }

        switch (s.Style)
        {
            case BorderStyle.Dashed:
            case BorderStyle.Dotted:
                {
                    bool saved = BeginAlpha(s.Color.A);
                    Geo.SetStroke(_b, s.Color);
                    _b.SetLineWidth(width);
                    if (s.Style == BorderStyle.Dashed)
                    {
                        _b.SetDash([2 * width, width]);
                    }
                    else
                    {
                        _b.SetLineCap(PdfLineCap.Round);
                        _b.SetDash([0, 2 * width]);
                    }

                    g.MiddleLine(_b);
                    _b.Stroke();
                    EndAlpha(saved);
                    break;
                }

            case BorderStyle.DoubleLine when width >= 3:
                FillRing(in g, 0, 1.0 / 3, s.Color);
                FillRing(in g, 2.0 / 3, 1, s.Color);
                break;
            case BorderStyle.Groove:
                BorderShades.Of(s.Color, out PaintColor lightG, out PaintColor darkG);
                FillRing(in g, 0, 0.5, topLeft ? darkG : lightG);
                FillRing(in g, 0.5, 1, topLeft ? lightG : darkG);
                break;
            case BorderStyle.Ridge:
                BorderShades.Of(s.Color, out PaintColor lightR, out PaintColor darkR);
                FillRing(in g, 0, 0.5, topLeft ? lightR : darkR);
                FillRing(in g, 0.5, 1, topLeft ? darkR : lightR);
                break;
            case BorderStyle.Inset:
                BorderShades.Of(s.Color, out PaintColor lightI, out PaintColor darkI);
                FillRing(in g, 0, 1, topLeft ? darkI : lightI);
                break;
            case BorderStyle.Outset:
                BorderShades.Of(s.Color, out PaintColor lightO, out PaintColor darkO);
                FillRing(in g, 0, 1, topLeft ? lightO : darkO);
                break;
            default:
                FillRing(in g, 0, 1, s.Color);
                break;
        }

        _b.Restore();
    }

    private void FillRing(in BorderGeometry g, double from, double to, in PaintColor color)
    {
        bool saved = BeginAlpha(color.A);
        Geo.SetFill(_b, color);
        g.Ring(_b, from, to);
        _b.Fill(true);
        EndAlpha(saved);
    }

    // ------------------------------------------------------------------ shadows

    private void ShadowItem(in DisplayItem it, int index)
    {
        PaintColor c = it.ShadowColor;
        RectF box = it.Rect;
        if (c.IsTransparent || (box.IsEmpty && !it.ShadowInset))
        {
            return;
        }

        if (it.ShadowBlur > 0)
        {
            // PDF has no blur. The soft edge is a small image with an alpha channel, drawn at the raster resolution.
            Island(index, index, "blurred shadow", report: false);
            return;
        }

        float spread = it.ShadowSpread;
        CornerRadii radii = it.Radii;
        BeginLeaf(false, it.RootBounds);
        if (!it.ShadowInset)
        {
            // CSS Backgrounds 3 §7.1: the shape is the border box moved and grown by the spread, drawn only outside the border box.
            double x = box.X + it.ShadowOffsetX - spread, y = box.Y + it.ShadowOffsetY - spread;
            double w = box.Width + (2 * spread), h = box.Height + (2 * spread);
            if (!(w > 0 && h > 0))
            {
                return;
            }

            _b.Save();
            _b.Rectangle(x - 1, y - 1, w + 2, h + 2);
            Geo.RoundedRect(_b, box.X, box.Y, box.Width, box.Height, radii);
            _b.Clip(true);
            bool saved = BeginAlpha(c.A);
            Geo.SetFill(_b, c);
            Geo.RoundedRect(_b, x, y, w, h, spread > 0 ? radii.Outset((float)spread, box.Width, box.Height) : Grow(radii, spread));
            _b.Fill();
            EndAlpha(saved);
            _b.Restore();
            return;
        }

        // §7.2: the padding box minus the offset, shrunk hole is shadow.
        _b.Save();
        Geo.RoundedRect(_b, box.X, box.Y, box.Width, box.Height, radii);
        _b.Clip();
        bool sv = BeginAlpha(c.A);
        Geo.SetFill(_b, c);
        _b.Rectangle(box.X - 1, box.Y - 1, box.Width + 2, box.Height + 2);
        double hx = box.X + it.ShadowOffsetX + spread, hy = box.Y + it.ShadowOffsetY + spread;
        double hw = box.Width - (2 * spread), hh = box.Height - (2 * spread);
        if (hw > 0 && hh > 0)
        {
            Geo.RoundedRect(_b, hx, hy, hw, hh, spread < 0 ? radii.Outset((float)-spread, box.Width, box.Height) : Grow(radii, -spread));
        }

        _b.Fill(true);
        EndAlpha(sv);
        _b.Restore();
    }

    // A non-zero radius changes by the spread and a square corner stays square (§7.1).
    private static CornerRadii Grow(in CornerRadii r, float d)
    {
        static float G(float v, float d) => v > 0 ? Math.Max(0, v + d) : 0;
        return new CornerRadii(G(r.TopLeftX, d), G(r.TopLeftY, d), G(r.TopRightX, d), G(r.TopRightY, d), G(r.BottomRightX, d), G(r.BottomRightY, d), G(r.BottomLeftX, d), G(r.BottomLeftY, d));
    }

    // ------------------------------------------------------------------ images

    private void ImageItem(in DisplayItem it)
    {
        RectF dest = it.ImageDestination;
        if (dest.IsEmpty)
        {
            return;
        }

        (PdfCreatedImage? img, float scaleX, float scaleY) = _s.ImageFor(it.Image, _token);
        if (img is null)
        {
            return;
        }

        RectF src = it.ImageSource;
        double sx = 0, sy = 0, sw = img.Width, sh = img.Height;
        if (!src.IsEmpty)
        {
            (sx, sy, sw, sh) = (src.X * scaleX, src.Y * scaleY, src.Width * scaleX, src.Height * scaleY);
        }

        double kx = dest.Width / sw, ky = dest.Height / sh;
        double fx = dest.X - (sx * kx), fy = dest.Y - (sy * ky), fw = img.Width * kx, fh = img.Height * ky;
        bool partial = sx > 0 || sy > 0 || sw < img.Width || sh < img.Height;
        BeginLeaf(true, it.RootBounds);
        bool saved = BeginAlpha(1f);
        if (!it.IsTiledImage)
        {
            if (partial)
            {
                _b.Save();
                _b.Rectangle(dest.X, dest.Y, dest.Width, dest.Height);
                _b.Clip();
            }

            DrawPicture(img, fx, fy + fh, fw, -fh);
            if (partial)
            {
                _b.Restore();
            }

            EndAlpha(saved);
            return;
        }

        RectF area = it.ImageTileArea;
        double stepX = dest.Width + it.ImageTileGapX, stepY = dest.Height + it.ImageTileGapY;
        if (area.IsEmpty || !(stepX > 0) || !(stepY > 0))
        {
            EndAlpha(saved);
            return;
        }

        int i0 = (int)Math.Floor((area.X - dest.X) / stepX), i1 = (int)Math.Ceiling((area.Right - dest.X) / stepX);
        int j0 = (int)Math.Floor((area.Y - dest.Y) / stepY), j1 = (int)Math.Ceiling((area.Bottom - dest.Y) / stepY);
        double tiles = ((double)i1 - i0 + 1) * ((double)j1 - j0 + 1);
        _b.Save();
        _b.Rectangle(area.X, area.Y, area.Width, area.Height);
        _b.Clip();
        if (tiles > 4096 && (dest.Width < 1 || dest.Height < 1))
        {
            // Tiles under a pixel read as one flat colour: the image stretched once over the area stands for them.
            _s.Diagnostics.Add(DiagnosticKind.LimitExceeded, "too many image tiles under a pixel; the image is stretched over the area");
            double wx = area.Width / sw, wy = area.Height / sh;
            DrawPicture(img, area.X - (sx * wx), area.Y - (sy * wy) + (img.Height * wy), img.Width * wx, -(img.Height * wy));
            _b.Restore();
            EndAlpha(saved);
            return;
        }

        if (tiles > 4096)
        {
            _s.Diagnostics.Add(DiagnosticKind.LimitExceeded, "a tiled image repeats more than 4,096 times; the rest are not drawn");
            i1 = i0 + 63;
            j1 = j0 + 63;
        }

        // A box over many pages repeats on each of them, so the whole document shares one budget.
        int draws = (i1 - i0 + 1) * (j1 - j0 + 1);
        if (_s.ImageTileDraws > MaxImageTileDraws + (MaxImageTileDrawsPerPage * (long)_s.Pages)
            + (MaxImageTileDrawsPerContentPage * (long)_s.ContentPages) - draws)
        {
            _s.Diagnostics.Add(DiagnosticKind.LimitExceeded, "too many image tiles in the document; the later ones are not drawn");
            _b.Restore();
            EndAlpha(saved);
            return;
        }

        _s.ImageTileDraws += draws;
        for (int j = j0; j <= j1; j++)
        {
            for (int i = i0; i <= i1; i++)
            {
                double ox = i * stepX, oy = j * stepY;
                if (partial)
                {
                    _b.Save();
                    _b.Rectangle(dest.X + ox, dest.Y + oy, dest.Width, dest.Height);
                    _b.Clip();
                }

                DrawPicture(img, fx + ox, fy + oy + fh, fw, -fh);
                if (partial)
                {
                    _b.Restore();
                }
            }
        }

        _b.Restore();
        EndAlpha(saved);
    }

    // ------------------------------------------------------------------ text

    private void GlyphRunItem(in DisplayItem it, int index)
    {
        GlyphRunView run = it.GlyphRun;
        ReadOnlySpan<int> ids = run.GlyphIds;
        PaintColor color = run.Color;
        float size = run.FontSize;
        if (ids.IsEmpty || color.IsTransparent || !(size > 0))
        {
            return;
        }

        if (run.Blur > 0)
        {
            Island(index, index, "text shadow", report: false);
            return;
        }

        PdfCreatedFont? font = _s.FontFor(run.Face);
        if (font is null)
        {
            return;
        }

        ReadOnlySpan<float> xs = run.X, ys = run.Y;
        ReadOnlySpan<int> clusters = run.Clusters;
        ReadOnlySpan<char> text = run.Text;
        int glyphCount = run.Face.GlyphCount;
        string source = text.IsEmpty ? " " : text.ToString();
        var glyphs = new PdfShapedGlyph[ids.Length];
        double perEm = 1000.0 / size;
        float baseY = ys[0];
        int spaceGlyph = run.Face.GetGlyphIndex(32);
        bool notdefSeen = false;
        for (int i = 0; i < ids.Length; i++)
        {
            double advance;
            if (i + 1 < ids.Length)
            {
                advance = (xs[i + 1] - xs[i]) * perEm;
            }
            else
            {
                advance = run.Face.GetAdvance(ids[i]) * 1000.0 / Math.Max(1, run.Face.UnitsPerEm);
            }

            int gid = (uint)ids[i] < (uint)glyphCount ? ids[i] : 0;
            if (gid == 0)
            {
                // ISO 14289-1 7.21.8 and ISO 19005-2 6.2.11.8 forbid showing .notdef, and a missing-glyph box is never wanted in any
                // profile: a character no face has keeps its advance but draws nothing (the text stays extractable through /ToUnicode).
                gid = spaceGlyph;
                notdefSeen = true;
                NoteMissingCluster(source, clusters, i);
            }

            int cl = Math.Clamp(clusters[i], 0, source.Length);
            // Spacing of millions of px is off the page whatever its exact value; the writer takes less than 1e7.
            glyphs[i] = new PdfShapedGlyph(gid, cl, Math.Clamp(advance, -MaxShift, MaxShift), 0, Math.Clamp(-(ys[i] - baseY) * perEm, -MaxShift, MaxShift));
        }

        if (notdefSeen && spaceGlyph == 0)
        {
            return;
        }

        BeginLeaf(true, it.RootBounds, text);
        bool saved = BeginAlpha(color.A);
        _b.Save();
        Geo.SetFill(_b, color);
        // The page space is y down; text is drawn upright in a locally flipped space with its origin on the baseline.
        _b.Translate(run.OriginX + xs[0], run.OriginY + baseY);
        _b.Scale(1, -1);
        _b.SetFont(font, size);
        bool bitmaps = ColorBitmapGlyphs.HasBitmaps(run.Face) || AllHaveSvg(run.Face, ids);
        // The builder remembers the text render mode itself and q/Q does not rewind that memory, so a mode left at Invisible would be
        // written into every later text object (PDF 32000-1 9.3.6: Tr persists across BT/ET). Each run sets the mode it needs, and a
        // bitmap run restores Fill below. A color bitmap font has no outlines to paint: its text is written invisibly so it stays
        // selectable and extractable, and each glyph's bitmap is drawn over it.
        // A synthetic bold strokes the outline in the fill color (text render mode 2), as wide as the raster's emboldening.
        bool bold = run.SyntheticBold && !bitmaps;
        if (bold)
        {
            Geo.SetStroke(_b, color);
            _b.SetLineWidth(run.BoldExtra);
        }

        _b.SetTextRenderMode(bitmaps ? PdfTextRenderMode.Invisible : bold ? PdfTextRenderMode.FillStroke : PdfTextRenderMode.Fill);
        _b.DrawGlyphRun(0, 0, glyphs, source);
        _b.Restore();
        if (bitmaps)
        {
            _b.SetTextRenderMode(PdfTextRenderMode.Fill);
            ColorBitmapGlyphItems(in run, ids);
        }

        EndAlpha(saved);
    }

    // Reports the first drawable character of the cluster at glyph i that has no glyph. Controls, joiners and variation selectors are
    // drawn by no font, so they are not missing. The cluster's text ends at the nearest larger cluster value among the neighbouring
    // glyphs (left to right or right to left), which keeps this constant-time per glyph.
    private void NoteMissingCluster(string source, ReadOnlySpan<int> clusters, int i)
    {
        int start = clusters[i];
        int end = source.Length;
        if (i + 1 < clusters.Length && clusters[i + 1] > start)
        {
            end = Math.Min(end, clusters[i + 1]);
        }

        if (i > 0 && clusters[i - 1] > start)
        {
            end = Math.Min(end, clusters[i - 1]);
        }

        for (int k = Math.Max(start, 0); k < end && k < source.Length;)
        {
            int cp = char.IsHighSurrogate(source[k]) && k + 1 < source.Length && char.IsLowSurrogate(source[k + 1]) ? char.ConvertToUtf32(source[k], source[k + 1]) : source[k];
            k += cp > 0xFFFF ? 2 : 1;
            if (cp < 0x20 || (cp >= 0x7F && cp <= 0x9F) || cp == 0x00AD || (cp >= 0x200B && cp <= 0x200F) || (cp >= 0x2028 && cp <= 0x202E)
                || (cp >= 0x2060 && cp <= 0x206F) || (cp >= 0xFE00 && cp <= 0xFE0F) || cp == 0xFEFF || (cp >= 0xE0000 && cp <= 0xE0FFF))
            {
                continue;
            }

            _s.NoteMissingGlyph(cp);
            return;
        }
    }

    // Each glyph of a color bitmap font is its PNG, scaled from the strike's pixels per em to the run's font size and placed by the
    // glyph's bearings: the same placement the raster backend uses.
    private void ColorBitmapGlyphItems(in GlyphRunView run, ReadOnlySpan<int> ids)
    {
        ReadOnlySpan<float> xs = run.X, ys = run.Y;
        for (int i = 0; i < ids.Length; i++)
        {
            if (!ColorBitmapGlyphs.TryGet(run.Face, ids[i], out ColorBitmapGlyph g))
            {
                SvgGlyphItem(in run, ids[i], xs[i], ys[i]);
                continue;
            }

            PdfCreatedImage? img = _s.GlyphImageFor(run.Face, ids[i], in g);
            if (img is null)
            {
                continue;
            }

            double k = run.FontSize / (double)g.Ppem;
            double left = run.OriginX + xs[i] + (g.BearingX * k);
            double top = run.OriginY + ys[i] - (g.BearingY * k);
            double w = g.Width * k, h = g.Height * k;
            DrawPicture(img, left, top + h, w, -h);
        }
    }

    // A run whose every glyph has an SVG document draws as pictures, with its text kept invisible for extraction, as a bitmap run does.
    private static bool AllHaveSvg(FontFace face, ReadOnlySpan<int> ids)
    {
        if (!SvgGlyphs.HasDocuments(face) || ids.Length == 0)
        {
            return false;
        }

        for (int i = 0; i < ids.Length; i++)
        {
            if (!SvgGlyphs.TryGetDocument(face, ids[i], out _, out _))
            {
                return false;
            }
        }

        return true;
    }

    // An SVG glyph is rendered once per face and glyph, at 4 pixels per CSS pixel of the first size it is used at (print resolution), and
    // placed by its box in em.
    private void SvgGlyphItem(in GlyphRunView run, int glyph, float x, float y)
    {
        ColorGlyphPicture? bmp = _s.SvgGlyphFor(run.Face, glyph, run.FontSize * 4.0);
        if (bmp is null)
        {
            return;
        }

        PdfCreatedImage? img = _s.SvgGlyphImageFor(run.Face, glyph, bmp);
        if (img is null)
        {
            return;
        }

        double size = run.FontSize;
        double left = run.OriginX + x + (bmp.LeftEm * size), top = run.OriginY + y - (bmp.TopEm * size);
        double w = bmp.WidthEm * size, h = bmp.HeightEm * size;
        DrawPicture(img, left, top + h, w, -h);
    }
}
