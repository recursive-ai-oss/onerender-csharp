using System.Numerics;
using OneRender.Style;

namespace OneRender.Painting;

// border-image (CSS Backgrounds 3 §6): nine slices of the source drawn into the border area.
public sealed partial class Painter
{
    // Image units of one unit of the size the slices are measured on.
    private Vector2 _sliceUnit;

    private bool PaintBorderImage(int f, in ComputedValues v, in BoxGeometry g, double top, double right, double bottom, double left, PaintColor cur)
    {
        BorderImageSpec bi = v.BorderImage;
        ImageSpec image = bi.Source;
        if (image.Kind is ImageSourceKind.Filter or ImageSourceKind.CrossFade)
        {
            return false; // a filter() or cross-fade() image as border-image-source is not painted
        }

        ImageInfo info = default;
        bool isUrl = image.Kind == ImageSourceKind.Url;
        if (isUrl && !TryImage(image.Url!, out info, v.ImageOrientationNone, v.Zoom))
        {
            return false;
        }

        if (_scopes + 4 >= MaxScopes)
        {
            return false;
        }

        // §6.2 border-image-outset: the image area grows outward from the border box.
        double ot = Outset(bi.Outset[0], top), orr = Outset(bi.Outset[1], right), ob = Outset(bi.Outset[2], bottom), ol = Outset(bi.Outset[3], left);
        RectF bx = g.Border;
        double ax = bx.X - ol, ay = bx.Y - ot, aw = bx.Width + ol + orr, ah = bx.Height + ot + ob;
        if (!(aw > 0) || !(ah > 0))
        {
            return false;
        }

        bool isPaint = image.Kind == ImageSourceKind.Paint;
        if (isPaint && !TryPaintImage(f, image, aw, ah, in v, out info))
        {
            return false;
        }

        // The image's own size: a gradient has none and takes the border image area (Images 3 §5.3).
        double iw = isUrl && info.Width > 0 ? info.Width : aw, ih = isUrl && info.Height > 0 ? info.Height : ah;

        // An image with a ratio and no size of its own is as large as fits the area; slices are measured on that, and
        // source rectangles go back to the units the host reported.
        _sliceUnit = new Vector2(1, 1);
        if (isUrl && _images is not null && _images.TryGetImageRatio(image.Url!, out double ratio) && ratio > 0 && info.Width > 0 && info.Height > 0)
        {
            double fit = Math.Min(aw / ratio, ah);
            (iw, ih) = (fit * ratio, fit);
            _sliceUnit = new Vector2((float)(info.Width / iw), (float)(info.Height / ih));
        }

        if (isPaint)
        {
            // Slices are measured on the concrete object size; the bitmap may have another resolution.
            _sliceUnit = new Vector2((float)(info.Width / aw), (float)(info.Height / ah));
        }

        // §6.1 border-image-slice
        double st = Slice(bi.Slice[0], ih), sr = Slice(bi.Slice[1], iw), sb = Slice(bi.Slice[2], ih), sl = Slice(bi.Slice[3], iw);

        // §6.3 border-image-width
        double wt = BiWidth(bi.Width[0], top, ah, st), wr = BiWidth(bi.Width[1], right, aw, sr), wb = BiWidth(bi.Width[2], bottom, ah, sb), wl = BiWidth(bi.Width[3], left, aw, sl);
        double fx = wl + wr > aw ? aw / (wl + wr) : 1, fy = wt + wb > ah ? ah / (wt + wb) : 1;
        double fac = Math.Min(fx, fy);
        if (fac < 1)
        {
            wt *= fac;
            wr *= fac;
            wb *= fac;
            wl *= fac;
        }

        // Pieces that meet inside a pixel would let the page show along the seam, so the widths are whole device pixels.
        // A pair that fills its axis keeps filling it.
        bool fullX = wl + wr >= aw - 1e-6, fullY = wt + wb >= ah - 1e-6;
        wt = WholePixels(wt);
        wl = WholePixels(wl);
        wr = fullX ? aw - wl : WholePixels(wr);
        wb = fullY ? ah - wt : WholePixels(wb);

        ImageSampling sampling = SamplingOf(in v);
        int n = 0;
        double mw = aw - wl - wr, mh = ah - wt - wb;
        double smw = iw - sl - sr, smh = ih - st - sb;

        // corners
        Piece(f, n++, image, info, iw, ih, cur, sampling, 0, 0, sl, st, ax, ay, wl, wt);
        Piece(f, n++, image, info, iw, ih, cur, sampling, iw - sr, 0, sr, st, ax + aw - wr, ay, wr, wt);
        Piece(f, n++, image, info, iw, ih, cur, sampling, 0, ih - sb, sl, sb, ax, ay + ah - wb, wl, wb);
        Piece(f, n++, image, info, iw, ih, cur, sampling, iw - sr, ih - sb, sr, sb, ax + aw - wr, ay + ah - wb, wr, wb);

        // edges: tiled along their length by the scale that fits the slice to the border width (§6.5)
        Edge(f, n++, image, info, iw, ih, cur, sampling, sl, 0, smw, st, ax + wl, ay, mw, wt, true, bi.RepeatX);
        Edge(f, n++, image, info, iw, ih, cur, sampling, sl, ih - sb, smw, sb, ax + wl, ay + ah - wb, mw, wb, true, bi.RepeatX);
        Edge(f, n++, image, info, iw, ih, cur, sampling, 0, st, sl, smh, ax, ay + wt, wl, mh, false, bi.RepeatY);
        Edge(f, n++, image, info, iw, ih, cur, sampling, iw - sr, st, sr, smh, ax + aw - wr, ay + wt, wr, mh, false, bi.RepeatY);

        if (bi.Fill)
        {
            // §6.5: the middle is scaled as the top (else bottom) image across and as the left (else right) image down, then tiled.
            double kx = st > 0 && wt > 0 ? wt / st : sb > 0 && wb > 0 ? wb / sb : 1;
            double ky = sl > 0 && wl > 0 ? wl / sl : sr > 0 && wr > 0 ? wr / sr : 1;
            Middle(f, n, image, info, iw, ih, cur, sampling, sl, st, smw, smh, ax + wl, ay + wt, mw, mh, smw * kx, smh * ky, bi.RepeatX, bi.RepeatY);
        }

        return true;
    }

    private static double Outset(Length l, double borderWidth) => l.Kind == LengthKind.Number ? l.Value * borderWidth : Math.Max(0, l.ResolveOr(0, 0));

    private static double Slice(Length l, double dim) =>
        Math.Clamp(l.Kind == LengthKind.Percent ? l.Value / 100 * dim : l.Value, 0, dim);

    private static double BiWidth(Length l, double borderWidth, double basis, double sliceSize) => l.Kind switch
    {
        LengthKind.Number => l.Value * borderWidth,
        LengthKind.Auto => sliceSize,
        _ => Math.Max(0, l.ResolveOr(basis, 0)),
    };

    // Draws source rectangle (sx, sy, sw, sh) of the image scaled into the destination rectangle.
    private void Piece(int f, int index, ImageSpec image, ImageInfo info, double iw, double ih, PaintColor cur, ImageSampling sampling, double sx, double sy, double sw, double sh, double dx, double dy, double dw, double dh)
    {
        if (!(sw > 0) || !(sh > 0) || !(dw > 0) || !(dh > 0))
        {
            return;
        }

        PieceTile(f, index << 10, image, info, iw, ih, cur, sampling, sx, sy, sw, sh, dx, dy, dw, dh);
    }

    private void PieceTile(int f, int idx, ImageSpec image, ImageInfo info, double iw, double ih, PaintColor cur, ImageSampling sampling, double sx, double sy, double sw, double sh, double dx, double dy, double dw, double dh)
    {
        var dest = new RectF(C(dx), C(dy), C(dw), C(dh));
        if (image.Kind is ImageSourceKind.Url or ImageSourceKind.Paint)
        {
            _list.DrawImage(Id2(f, 12, idx), info.Handle, new RectF(C(sx * _sliceUnit.X), C(sy * _sliceUnit.Y), C(sw * _sliceUnit.X), C(sh * _sliceUnit.Y)), dest, sampling);
            return;
        }

        // A gradient is drawn in image space and mapped: scale the source rectangle onto the destination.
        double kx = dw / sw, ky = dh / sh;
        double tx = dx - (sx * kx), ty = dy - (sy * ky);
        if (!double.IsFinite(kx + ky + tx + ty) || Math.Abs(kx) > 1e6 || Math.Abs(ky) > 1e6 || Math.Abs(tx) > 1e8 || Math.Abs(ty) > 1e8)
        {
            return;
        }

        var m = new Matrix3x2((float)kx, 0, 0, (float)ky, (float)tx, (float)ty);
        var srcRect = new RectF(C(sx), C(sy), C(sw), C(sh));
        _list.PushTransform(Id2(f, 13, idx), m);
        _list.PushClipRect(Id2(f, 14, idx), srcRect);
        _scopes += 2;
        Paint paint = MakeGradient(image.Gradient!, 0, 0, iw, ih, cur);
        _list.FillRect(Id2(f, 12, idx), srcRect, paint);
        _list.PopClip();
        _list.PopTransform();
        _scopes -= 2;
    }

    private void Edge(int f, int index, ImageSpec image, ImageInfo info, double iw, double ih, PaintColor cur, ImageSampling sampling, double sx, double sy, double sw, double sh, double dx, double dy, double dw, double dh, bool horizontal, BorderImageRepeatKind mode)
    {
        if (!(sw > 0) || !(sh > 0) || !(dw > 0) || !(dh > 0))
        {
            return;
        }

        // Scale factor from slice thickness to border thickness; the tile length follows from it.
        double scale = horizontal ? dh / sh : dw / sw;
        double tile = (horizontal ? sw : sh) * scale;
        double len = horizontal ? dw : dh;
        if (mode == BorderImageRepeatKind.Stretch || !(tile > 0))
        {
            PieceTile(f, (index << 10), image, info, iw, ih, cur, sampling, sx, sy, sw, sh, dx, dy, dw, dh);
            return;
        }

        if (!Tiles(mode, len, tile, out double start, out double step, out double size, out int count))
        {
            return;
        }

        // A gradient piece has a transform, a clip and a gradient of its own, and hundreds of them along one edge are far more expensive to
        // write than as many tiles, so those count as thirty-two fills each.
        long cost = (long)Math.Max(0, count) * (image.Kind == ImageSourceKind.Gradient && count > 128 ? 32 : 1);
        if (count > 1 && _tileFills + cost > DisplayListLimits.MaxTileFills)
        {
            Diagnostics.Add(DiagnosticKind.LimitExceeded, "too many border-image tiles; an edge is stretched");
            PieceTile(f, (index << 10), image, info, iw, ih, cur, sampling, sx, sy, sw, sh, dx, dy, dw, dh);
            return;
        }

        _tileFills += (int)cost;
        bool clip = mode == BorderImageRepeatKind.Repeat && _scopes < MaxScopes;
        if (clip)
        {
            _list.PushClipRect(Id2(f, 15, index), new RectF(C(dx), C(dy), C(dw), C(dh)));
            _scopes++;
        }

        for (int i = 0; i < count; i++)
        {
            double off = start + (i * step);
            if (horizontal)
            {
                PieceTile(f, (index << 10) | (i + 1), image, info, iw, ih, cur, sampling, sx, sy, sw, sh, dx + off, dy, size, dh);
            }
            else
            {
                PieceTile(f, (index << 10) | (i + 1), image, info, iw, ih, cur, sampling, sx, sy, sw, sh, dx, dy + off, dw, size);
            }
        }

        if (clip)
        {
            _list.PopClip();
            _scopes--;
        }
    }

    private double WholePixels(double width) => Math.Floor((width * _dpr) + 1e-6) / _dpr;

    // Where the tiles of one axis lie in a length (§6.5): false when none fits.
    private static bool Tiles(BorderImageRepeatKind mode, double len, double tile, out double start, out double step, out double size, out int count)
    {
        start = 0;
        step = size = tile;
        count = 1;
        if (mode == BorderImageRepeatKind.Stretch || !(tile > 0))
        {
            step = size = len;
            return true;
        }

        switch (mode)
        {
            case BorderImageRepeatKind.Round:
                count = (int)Math.Clamp(Math.Round(len / tile), 1, MaxEdgeTiles);
                size = step = len / count;
                return true;
            case BorderImageRepeatKind.Space:
                count = (int)Math.Min(MaxEdgeTiles, Math.Floor((len / tile) + 1e-9));
                if (count < 1)
                {
                    return false;
                }

                step = tile + ((len - (count * tile)) / (count + 1));
                start = step - tile;
                return true;
            default:
                // repeat: one tile centered, the others around it, clipped at the ends.
                double first = (len - tile) / 2;
                first -= Math.Ceiling(first / tile) * tile;
                start = first;
                count = (int)Math.Min(MaxEdgeTiles, Math.Ceiling((len - first) / tile));
                return true;
        }
    }

    private void Middle(int f, int index, ImageSpec image, ImageInfo info, double iw, double ih, PaintColor cur, ImageSampling sampling, double sx, double sy, double sw, double sh, double dx, double dy, double dw, double dh, double tileW, double tileH, BorderImageRepeatKind across, BorderImageRepeatKind down)
    {
        if (!(sw > 0) || !(sh > 0) || !(dw > 0) || !(dh > 0))
        {
            return;
        }

        if (!Tiles(across, dw, tileW, out double x0, out double stepX, out double width, out int nx)
            || !Tiles(down, dh, tileH, out double y0, out double stepY, out double height, out int ny))
        {
            return;
        }

        long cost = (long)nx * ny * (image.Kind == ImageSourceKind.Gradient && (long)nx * ny > 128 ? 32 : 1);
        if ((long)nx * ny > 1 && _tileFills + cost > DisplayListLimits.MaxTileFills)
        {
            Diagnostics.Add(DiagnosticKind.LimitExceeded, "too many border-image tiles; the middle is stretched");
            PieceTile(f, index << 10, image, info, iw, ih, cur, sampling, sx, sy, sw, sh, dx, dy, dw, dh);
            return;
        }

        _tileFills += (int)cost;
        bool clip = (across == BorderImageRepeatKind.Repeat || down == BorderImageRepeatKind.Repeat) && _scopes < MaxScopes;
        if (clip)
        {
            _list.PushClipRect(Id2(f, 15, index), new RectF(C(dx), C(dy), C(dw), C(dh)));
            _scopes++;
        }

        int tileIndex = index << 10;
        for (int row = 0; row < ny; row++)
        {
            for (int column = 0; column < nx; column++)
            {
                PieceTile(f, tileIndex++, image, info, iw, ih, cur, sampling, sx, sy, sw, sh, dx + x0 + (column * stepX), dy + y0 + (row * stepY), width, height);
            }
        }

        if (clip)
        {
            _list.PopClip();
            _scopes--;
        }
    }
}
