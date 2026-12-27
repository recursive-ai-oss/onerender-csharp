using System.IO;
using System.Globalization;
using System.Text;
using System.Numerics;
using System.Runtime.Intrinsics;
using OneRender.Painting;
using AlphaComposition = OneImage.AlphaComposition;
using Brush = OneImage.Drawing.Brush;
using Canvas = OneImage.Canvas;
using ImageRect = OneImage.ImageRect;
using IntersectionRule = OneImage.Drawing.IntersectionRule;
using OBlend = OneImage.BlendMode;
using Path = OneImage.Drawing.Path;
using PixelFormat = OneImage.PixelFormat;
using Rgba32 = OneImage.Rgba32;

namespace OneRender.Image;

// Layers: groups, filters, masks, projections. A layer is a canvas the size of the bounds of its content (clipped to the
// surface), not of the whole surface, so a small translucent box costs a small canvas.
internal sealed partial class Rasterizer
{
    private const long MaxProjectedPixels = 1L << 24;
    
    private enum LayerStart
    {
        Opened,
        Nothing,
        TooMuchWork,
    }

    // Fills in the layer part of the saved frame and swaps in a fresh canvas. Nothing: the content has no pixels to show.
    // TooMuchWork: the render's effect budget cannot pay the layer's pixels at the given weight; no frame is saved.
    private LayerStart BeginLayer(int index, in DisplayItem it, ItemKind kind, bool projection, long weight, out int skipTo, float planeDpr = 0f, in Matrix3x2 toPlane = default)
    {
        skipTo = it.MatchIndex;
        if (_clip.IsEmpty)
        {
            return LayerStart.Nothing;
        }

        if (_groups >= MaxOpenGroups)
        {
            _diagnostics?.Add(DiagnosticKind.LimitExceeded, "groups, filters and masks nested more than " + MaxOpenGroups + " deep are not applied");
            return LayerStart.TooMuchWork;
        }

        float outerDpr = _dpr;
        if (planeDpr > 0f)
        {
            _dpr = planeDpr;
        }

        RectI region = RegionOf(index, it.MatchIndex, projection, planeDpr > 0f, toPlane);
        _dpr = outerDpr;
        if (region.IsEmpty)
        {
            return LayerStart.Nothing;
        }

        long px = (long)region.Width * region.Height;
        if (!_budget.TryCharge(px, weight, _diagnostics))
        {
            return LayerStart.TooMuchWork;
        }

        if (_layerPixels + px > MaxLayerPixels)
        {
            _diagnostics?.Add(DiagnosticKind.LimitExceeded, "layers that would use more than " + MaxLayerPixels + " pixels are not applied");
            return LayerStart.TooMuchWork;
        }

        Save(kind);
        ref Frame f = ref _stack[_sp - 1];
        f.Region = region;
        f.Item = index;
        _groups++;
        _layerPixels += px;
        if (projection)
        {
            // The content is drawn flat in its own plane at device scale, then warped.
            _off = (region.X, region.Y);
            if (planeDpr > 0f)
            {
                _dpr = planeDpr;
                _plane = true;
                _planeInv = toPlane;
            }

            _ctm = Matrix3x2.CreateScale(_dpr) * Matrix3x2.CreateTranslation(-region.X, -region.Y);
            _in3D = true;
        }
        else
        {
            _off = (_off.X + region.X, _off.Y + region.Y);
            _ctm *= Matrix3x2.CreateTranslation(-region.X, -region.Y);
        }

        _target = new Canvas(region.Width, region.Height, PixelFormat.Rgba8) { SrcOverArithmetic = OneImage.SrcOverArithmetic.Shift };
        _width = region.Width;
        _height = region.Height;
        _visible = new RectF(_off.X / _dpr, _off.Y / _dpr, _width / _dpr, _height / _dpr);

        // The enclosing clip applies once, when the finished layer is composited; inside only new clips count.
        _clip = default;
        return LayerStart.Opened;
    }

    // A scope whose effect is not paid for is drawn straight into the layer around it. The frame only gives its pop something to restore.
    private void DrawWithoutLayer() => Save(ItemKind.PushClipRect);

    private bool EndWithoutLayer()
    {
        if (_sp == 0 || _stack[_sp - 1].Kind != ItemKind.PushClipRect)
        {
            return false;
        }

        Restore();
        return true;
    }

    // The pixels (in the current target) that the items of [index + 1, match) can touch.
    private RectI RegionOf(int index, int match, bool projection, bool newPlane = false, in Matrix3x2 toPlane = default)
    {
        float x0 = float.MaxValue, y0 = float.MaxValue, x1 = float.MinValue, y1 = float.MinValue;

        // Filter Effects 1 §15.1: an SVG filter paints inside its filter region, which can lie outside (or without) any content.
        // A filter nested in a group draws in its region too, though the group holds nothing else.
        DisplayItem head = _list[index];
        for (int j = index; j < match; j++)
        {
            DisplayItem item = _list[j];
            if (item.Kind != ItemKind.PushFilter)
            {
                continue;
            }

            for (int k = 0; k < item.FilterOpCount; k++)
            {
                if (item.GetFilterReference(k, out RectF fr, out _, out _, out _, out _) is not null && !fr.IsEmpty)
                {
                    fr = InPlane(Moved(j, fr), newPlane, in toPlane);
                    x0 = Math.Min(x0, fr.X);
                    y0 = Math.Min(y0, fr.Y);
                    x1 = Math.Max(x1, fr.Right);
                    y1 = Math.Max(y1, fr.Bottom);
                }
            }
        }

        // What is drawn through a perspective inside the layer is recorded flat, in its own plane; where it lands is in the items' bounds.
        int projectedEnd = 0;
        for (int j = index + 1; j < match; j++)
        {
            DisplayItem inner = _list[j];
            if (inner.Kind == ItemKind.PushTransform3D && !_in3D && !projection)
            {
                projectedEnd = Math.Max(projectedEnd, inner.MatchIndex);
            }

            RectF b = InPlane(Moved(j, j < projectedEnd ? _list.DeviceBoundsOf(j) : inner.LayerBounds), newPlane, in toPlane);
            if (b.IsEmpty)
            {
                continue;
            }

            x0 = Math.Min(x0, b.X);
            y0 = Math.Min(y0, b.Y);
            x1 = Math.Max(x1, b.Right);
            y1 = Math.Max(y1, b.Bottom);
        }

        if (x1 <= x0 || y1 <= y0)
        {
            return default;
        }

        // To device pixels of the base space (root space, or the content plane inside a projection).
        long dx0 = (long)Math.Floor(Math.Max(x0 * _dpr, -1e8f)), dy0 = (long)Math.Floor(Math.Max(y0 * _dpr, -1e8f));
        long dx1 = (long)Math.Ceiling(Math.Min(x1 * _dpr, 1e8f)), dy1 = (long)Math.Ceiling(Math.Min(y1 * _dpr, 1e8f));
        if (projection)
        {
            dx1 = Math.Min(dx1, dx0 + 8192);
            dy1 = Math.Min(dy1, dy0 + 8192);
            return dx1 <= dx0 || dy1 <= dy0 || (dx1 - dx0) * (dy1 - dy0) > MaxProjectedPixels ? default : new RectI((int)dx0, (int)dy0, (int)(dx1 - dx0), (int)(dy1 - dy0));
        }

        // Into the current target's pixels, limited to what can be seen.
        dx0 -= _off.X;
        dy0 -= _off.Y;
        dx1 -= _off.X;
        dy1 -= _off.Y;
        // A filter that spreads ink (blur, shadow) reads content from beyond the visible area too, so the layer reaches that far.
        long grow = (long)Math.Ceiling(Math.Min(head.FilterOutset, 8192f) * _dpr);
        long vx0 = (long)Math.Floor(_visible.X * _dpr) - _off.X - grow, vy0 = (long)Math.Floor(_visible.Y * _dpr) - _off.Y - grow;
        long vx1 = (long)Math.Ceiling(_visible.Right * _dpr) - _off.X + grow, vy1 = (long)Math.Ceiling(_visible.Bottom * _dpr) - _off.Y + grow;
        long lo = grow > 0 ? long.MinValue : 0, hiX = grow > 0 ? long.MaxValue : _width, hiY = grow > 0 ? long.MaxValue : _height;
        dx0 = Math.Max(Math.Max(dx0, vx0), lo);
        dy0 = Math.Max(Math.Max(dy0, vy0), lo);
        dx1 = Math.Min(Math.Min(dx1, vx1), hiX);
        dy1 = Math.Min(Math.Min(dy1, vy1), hiY);
        return dx1 <= dx0 || dy1 <= dy0 ? default : new RectI((int)dx0, (int)dy0, (int)(dx1 - dx0), (int)(dy1 - dy0));
    }

    private RectF Moved(int index, in RectF bounds) => _overrides is not null && _overrides.TryMove(index, bounds, out RectF moved) ? moved : bounds;

    private Matrix3x2 MatrixOf(in DisplayItem push) => _overrides is null ? push.Matrix : _overrides.MatrixOf(push);

    // Bounds are recorded in root space; inside a local plane they are mapped into the plane's own CSS px (a conservative box).
    private RectF InPlane(in RectF r, bool newPlane, in Matrix3x2 toPlane) =>
        newPlane ? r.Transform(toPlane) : _plane ? r.Transform(_planeInv) : r;

    // Closes the innermost layer frame and returns it with its canvas; the target is the parent's again.
    private Frame EndLayer(out Canvas layer)
    {
        Frame f = _stack[--_sp];
        layer = _target;
        _target = f.Target;
        _ctm = f.Ctm;
        _clip = f.Clip;
        _off = f.Off;
        _width = f.W;
        _height = f.H;
        _visible = f.Visible;
        _in3D = f.In3D;
        _dpr = f.Dpr;
        _plane = f.Plane;
        _planeInv = f.PlaneInv;
        _groups--;
        _layerPixels -= (long)f.Region.Width * f.Region.Height;
        return f;
    }

    // Composites a finished layer canvas, placed at region (in the parent's pixels), onto the parent.
    private void Composite(Canvas layer, in RectI region, float opacity, OBlend blend, bool plus)
    {
        if (_clip.IsEmpty)
        {
            return;
        }

        // A view, not a snapshot: the layer is disposed after this, and its tiles go back to the pool at once.
        Brush brush = Brush.FromImage(layer.AsImage(), OneImage.Drawing.ImageSampling.Nearest, null, region.X, region.Y, null, false);
        Path area = RectPaths.Get(region.X, region.Y, region.Width, region.Height);
        _target.Fill(brush, area, false, IntersectionRule.NonZero, opacity, blend, plus ? AlphaComposition.Plus : AlphaComposition.SrcOver, false, null, _clip.Path, IntersectionRule.NonZero);
    }

    private void PushGroup(int index, in DisplayItem it)
    {
        LayerStart start = BeginLayer(index, it, ItemKind.PushGroup, false, EffectBudget.Layer, out _skip);
        if (start != LayerStart.Opened)
        {
            // Without the layer a nearly clear group is better left out than drawn opaque over what is under it.
            if (start == LayerStart.TooMuchWork && it.Opacity >= 0.5f)
            {
                DrawWithoutLayer();
            }
            else
            {
                _next = _skip;
            }

            return;
        }

        ref Frame f = ref _stack[_sp - 1];
        f.Opacity = it.Opacity;
        (f.Blend, f.Plus) = MapBlend(it.Blend);
    }

    private void PopGroup()
    {
        if (EndWithoutLayer())
        {
            return;
        }

        Frame f = EndLayer(out Canvas layer);
        try
        {
            Composite(layer, f.Region, f.Opacity, f.Blend, f.Plus);
        }
        finally
        {
            layer.Dispose();
        }
    }

    // ---------------------------------------------------------------- filters

    private void PushFilter(int index, in DisplayItem it)
    {
        LayerStart start = BeginLayer(index, it, ItemKind.PushFilter, false, EffectBudget.FilterWeight(it), out _skip);
        if (start != LayerStart.Opened)
        {
            if (start == LayerStart.TooMuchWork && !HidesContent(it))
            {
                DrawWithoutLayer();
            }
            else
            {
                _next = _skip;
            }

            return;
        }

        // A scale of lengths from CSS px to device pixels, at the point where the filter starts.
        _stack[_sp - 1].Scale = ScaleOf(_stack[_sp - 1].Ctm);
    }

    // filter: opacity(0) hides what it is on; that must stay hidden when the chain is left out.
    private static bool HidesContent(in DisplayItem push)
    {
        for (int i = 0; i < push.FilterOpCount; i++)
        {
            FilterOp op = push.GetFilterOp(i);
            if (op.Kind == FilterOpKind.Opacity && op.A < 0.5f)
            {
                return true;
            }
        }

        return false;
    }

    private static float ScaleOf(in Matrix3x2 m) => MathF.Sqrt(MathF.Abs((m.M11 * m.M22) - (m.M12 * m.M21)));

    private void PopFilter()
    {
        if (EndWithoutLayer())
        {
            return;
        }

        Frame f = EndLayer(out Canvas layer);
        try
        {
            DisplayItem push = _list[f.Item];
            int n = push.FilterOpCount;
            float[] px = Read(layer, f.Region.Width, f.Region.Height);
            if (!ApplyCropped(ref px, f.Region.Width, f.Region.Height, in push, n, f.Scale))
            {
                for (int i = 0; i < n; i++)
                {
                    _ct.ThrowIfCancellationRequested();
                    FilterOp op = push.GetFilterOp(i);
                    px = op.Kind == FilterOpKind.Url
                        ? ApplySvgFilter(px, f.Region, f.Ctm, in push, i)
                        : ApplyOp(px, f.Region.Width, f.Region.Height, op, f.Scale);
                }
            }

            Write(layer, px, f.Region.Width, f.Region.Height);
            EffectArrays<float>.Give(px);
            Composite(layer, f.Region, 1f, OBlend.Normal, false);
        }
        finally
        {
            layer.Dispose();
        }
    }

    // The filter functions of Filter Effects 1 section 5 leave a transparent pixel transparent and spread ink only as far as a blur or
    // a shadow reaches. A layer that is mostly empty (a plane much larger than what it holds) is therefore filtered over the box of its
    // ink grown by that reach, which gives the same pixels at a fraction of the cost. A chain with a url() step runs on the whole
    // layer, because an SVG filter may draw into empty space. Returns false when the whole layer should be filtered.
    private bool ApplyCropped(ref float[] px, int w, int h, in DisplayItem push, int n, float scale)
    {
        double reach = 0;
        for (int i = 0; i < n; i++)
        {
            FilterOp op = push.GetFilterOp(i);
            switch (op.Kind)
            {
                case FilterOpKind.Url:
                    return false;
                case FilterOpKind.Blur:
                    reach += BlurReach(op.A * scale);
                    break;
                case FilterOpKind.DropShadow:
                    reach += Math.Max(Math.Abs((double)op.A * scale), Math.Abs((double)op.B * scale)) + 1 + BlurReach(op.C * scale);
                    break;
            }
        }

        int x0 = w, y0 = h, x1 = -1, y1 = -1;
        for (int y = 0; y < h; y++)
        {
            int row = y * w * 4;
            for (int x = 0; x < w; x++)
            {
                if (px[row + (x * 4) + 3] != 0f)
                {
                    x0 = Math.Min(x0, x);
                    x1 = Math.Max(x1, x);
                    y0 = Math.Min(y0, y);
                    y1 = Math.Max(y1, y);
                }
            }
        }

        if (x1 < 0)
        {
            return true; // nothing to filter: the result is as empty as the input
        }

        int pad = (int)Math.Min(Math.Ceiling(reach) + 1, int.MaxValue / 4);
        x0 = Math.Max(x0 - pad, 0);
        y0 = Math.Max(y0 - pad, 0);
        x1 = Math.Min(x1 + pad, w - 1);
        y1 = Math.Min(y1 + pad, h - 1);
        int cw = x1 - x0 + 1, ch = y1 - y0 + 1;
        if ((long)cw * ch * 2 > (long)w * h)
        {
            return false;
        }

        float[] part = EffectArrays<float>.Take(cw * ch * 4);
        for (int y = 0; y < ch; y++)
        {
            Array.Copy(px, (((y0 + y) * w) + x0) * 4, part, y * cw * 4, cw * 4);
        }

        for (int i = 0; i < n; i++)
        {
            part = ApplyOp(part, cw, ch, push.GetFilterOp(i), scale);
        }

        Array.Clear(px);
        for (int y = 0; y < ch; y++)
        {
            Array.Copy(part, y * cw * 4, px, (((y0 + y) * w) + x0) * 4, cw * 4);
        }

        EffectArrays<float>.Give(part);

        return true;
    }

    // Pixels a blur of the given deviation can move ink: the Gaussian kernel's radius, or the three box passes of a large deviation.
    private static double BlurReach(float sigma) => sigma > 0.05f ? (6d * Math.Min(sigma, MaxSigma)) + 8d : 0d;


    private void BackdropFilter(in DisplayItem it)
    {
        if (_clip.IsEmpty)
        {
            return;
        }

        int n = it.FilterOpCount;
        float scale = ScaleOf(_ctm);

        // Filter Effects 2 §2: the input is the backdrop clipped to the border box; what a blur reaches beyond it is the mirrored edge
        // (see BlurMirrored), not the content around the box.
        RectF dev = it.Rect.Transform(_ctm);
        long x0 = Math.Max((long)Math.Floor(dev.X), 0), y0 = Math.Max((long)Math.Floor(dev.Y), 0);
        long x1 = Math.Min((long)Math.Ceiling(dev.Right), _width), y1 = Math.Min((long)Math.Ceiling(dev.Bottom), _height);
        if (x1 <= x0 || y1 <= y0 || (x1 - x0) * (y1 - y0) > MaxLayerPixels)
        {
            return;
        }

        var region = new RectI((int)x0, (int)y0, (int)(x1 - x0), (int)(y1 - y0));
        if (!_budget.TryCharge(BackdropWork(in it, region, scale), 1, _diagnostics))
        {
            return; // the box is painted over the backdrop as it is
        }

        // The backdrop is what lies below the element's own group, filter and mask scopes (Filter Effects 2 §2), which are open here so
        // that they apply to the result: the layer below them with the layers of the ancestors that only isolate flattened over it.
        int through = it.BackdropThrough;
        float[] px;
        Span<int> frames = stackalloc int[8];
        int found = 0;
        for (int k = _sp - 1; k >= 0 && found < through && found < frames.Length; k--)
        {
            if (_stack[k].Kind is ItemKind.PushGroup or ItemKind.PushFilter or ItemKind.PushMask)
            {
                frames[found++] = k;
            }
        }

        if (found == 0)
        {
            Rgba32[] cur = EffectArrays<Rgba32>.Take(region.Width * region.Height);
            _target.CopyTo<Rgba32>(cur, new ImageRect(region.X, region.Y, region.Width, region.Height));
            px = ToFloat(cur);
            EffectArrays<Rgba32>.Give(cur);
        }
        else
        {
            // frames[found - 1] is the outermost layer: its parent canvas is the bottom of the backdrop.
            Frame bottom = _stack[frames[found - 1]];
            px = PartToFloat(bottom.Target, bottom.Off, bottom.W, bottom.H, region);
            for (int j = found - 1; j >= 0; j--)
            {
                // The canvas of the layer frames[j] is what the next frame inside it (or the current target) was saved on.
                Canvas layer = j == 0 ? _target : _stack[frames[j - 1]].Target;
                (int X, int Y) layerOff = j == 0 ? _off : _stack[frames[j - 1]].Off;
                int lw = j == 0 ? _width : _stack[frames[j - 1]].W, lh = j == 0 ? _height : _stack[frames[j - 1]].H;
                float[] over = PartToFloat(layer, layerOff, lw, lh, region);
                for (int i = 0; i < px.Length; i += 4)
                {
                    float inv = 1f - over[i + 3];
                    px[i] = over[i] + (px[i] * inv);
                    px[i + 1] = over[i + 1] + (px[i + 1] * inv);
                    px[i + 2] = over[i + 2] + (px[i + 2] * inv);
                    px[i + 3] = over[i + 3] + (px[i + 3] * inv);
                }

                EffectArrays<float>.Give(over);
            }
        }

        for (int i = 0; i < n; i++)
        {
            FilterOp op = it.GetFilterOp(i);
            px = op.Kind == FilterOpKind.Url
                ? ApplySvgFilter(px, region, _ctm, in it, i)
                : ApplyOp(px, region.Width, region.Height, op, scale, mirror: true);
        }

        using Canvas tmp = new(region.Width, region.Height, PixelFormat.Rgba8);
        Write(tmp, px, region.Width, region.Height);
        EffectArrays<float>.Give(px);
        Brush brush = Brush.FromImage(tmp.AsImage(), OneImage.Drawing.ImageSampling.Nearest, null, region.X, region.Y, null, false);
        Path shape = Shapes.RoundedRect(it.Rect, it.Radii);
        _target.Fill(brush, shape, true, IntersectionRule.NonZero, 1f, OBlend.Normal, AlphaComposition.Src, false, _ctm, _clip.Path, IntersectionRule.NonZero);
    }

    // Reading and writing the region, flattening the layers under it, and the chain; a blur runs over the region padded by its reach.
    private static long BackdropWork(in DisplayItem it, in RectI region, float scale)
    {
        long area = (long)region.Width * region.Height;
        long work = area * (EffectBudget.FilterLayer + (EffectBudget.MaskLayer * (long)Math.Min(it.BackdropThrough, 8)));
        for (int i = 0; i < it.FilterOpCount; i++)
        {
            FilterOp op = it.GetFilterOp(i);
            if (op.Kind == FilterOpKind.Blur)
            {
                long pad = 2 * (long)Math.Ceiling(3f * Math.Min(Math.Max(op.A * scale, 0f), MaxSigma));
                work += (region.Width + pad) * (region.Height + pad) * EffectBudget.Blur;
            }
            else
            {
                work += area * (op.Kind == FilterOpKind.DropShadow ? EffectBudget.Blur
                    : op.Kind == FilterOpKind.Url ? EffectBudget.SvgPrimitive * (long)EffectBudget.Primitives(it.GetFilterReference(i, out _, out _, out _, out _, out _))
                    : EffectBudget.ColorOp);
            }
        }

        return work;
    }

    // ---------------------------------------------------------------- masks

    private void PushMask(int index, in DisplayItem it)
    {
        // The whole mask is paid for here, one weight for the content and one for each mask layer.
        long weight = EffectBudget.MaskLayer;
        for (int j = index + 1; j < it.MatchIndex && _list[j].Kind == ItemKind.PushMaskLayer; j = _list[j].MatchIndex + 1)
        {
            weight += EffectBudget.MaskLayer;
        }

        LayerStart start = BeginLayer(index, it, ItemKind.PushMask, false, weight, out _skip);
        if (start != LayerStart.Opened)
        {
            // The content is drawn unmasked; the mask layers find no mask open and are skipped.
            if (start == LayerStart.TooMuchWork)
            {
                DrawWithoutLayer();
            }
            else
            {
                _next = _skip;
            }

            return;
        }

        ref Frame f = ref _stack[_sp - 1];
        f.Coverage = EffectArrays<float>.Take(f.Region.Width * f.Region.Height);
    }

    private void PushMaskLayer(int index, in DisplayItem it)
    {
        // The layer canvas has the size of the masked content's layer, so coverage maps one to one.
        if (_sp == 0 || _stack[_sp - 1].Kind != ItemKind.PushMask)
        {
            _next = it.MatchIndex;
            return;
        }

        Save(ItemKind.PushMaskLayer);
        ref Frame f = ref _stack[_sp - 1];
        f.Region = new RectI(0, 0, _width, _height);
        f.Item = index;
        _target = new Canvas(_width, _height, PixelFormat.Rgba8) { SrcOverArithmetic = OneImage.SrcOverArithmetic.Shift };
        _clip = default;
        _groups++;
        _layerPixels += (long)_width * _height;
    }

    private void PopMaskLayer()
    {
        Frame f = _stack[--_sp];
        Canvas layer = _target;
        _target = f.Target;
        _ctm = f.Ctm;
        _clip = f.Clip;
        _groups--;
        _layerPixels -= (long)f.Region.Width * f.Region.Height;
        try
        {
            DisplayItem push = _list[f.Item];
            ref Frame mask = ref _stack[_sp - 1];
            float[] src = Read(layer, f.Region.Width, f.Region.Height);
            float[] acc = mask.Coverage!;
            bool lum = push.MaskMode == MaskLayerMode.Luminance;
            // Masking 1 §6.7: a layer is composited with the layers below it; the bottom layer has none, so its operator has nothing to act on.
            MaskCompositeOp op = mask.HasMaskLayer ? push.MaskComposite : MaskCompositeOp.Add;
            mask.HasMaskLayer = true;
            for (int i = 0; i < acc.Length; i++)
            {
                float a = src[(i * 4) + 3];
                float s = a;
                if (lum && a > 0f)
                {
                    // Straight sRGB luminance times alpha (Masking 1 §6.2).
                    s = ((0.2126f * src[i * 4]) + (0.7152f * src[(i * 4) + 1]) + (0.0722f * src[(i * 4) + 2]));
                }

                float d = acc[i];
                acc[i] = op switch
                {
                    MaskCompositeOp.Subtract => s * (1f - d),
                    MaskCompositeOp.Intersect => s * d,
                    MaskCompositeOp.Exclude => (s * (1f - d)) + (d * (1f - s)),
                    _ => s + (d * (1f - s)),
                };
            }

            EffectArrays<float>.Give(src);
        }
        finally
        {
            layer.Dispose();
        }
    }

    private void PopMask()
    {
        if (EndWithoutLayer())
        {
            return;
        }

        Frame f = EndLayer(out Canvas layer);
        try
        {
            float[] px = Read(layer, f.Region.Width, f.Region.Height);
            float[] cov = f.Coverage!;
            for (int i = 0; i < cov.Length; i++)
            {
                float c = Math.Clamp(cov[i], 0f, 1f);
                px[i * 4] *= c;
                px[(i * 4) + 1] *= c;
                px[(i * 4) + 2] *= c;
                px[(i * 4) + 3] *= c;
            }

            Write(layer, px, f.Region.Width, f.Region.Height);
            EffectArrays<float>.Give(px);
            EffectArrays<float>.Give(cov);
            Composite(layer, f.Region, 1f, OBlend.Normal, false);
        }
        finally
        {
            layer.Dispose();
        }
    }

    // ---------------------------------------------------------------- perspective

    // ---------------------------------------------------------------- local planes

    // CSS Transforms 1 §6 with Compositing 1 §3: a transformed element is a stacking context, so everything in it, a blending group
    // included, is composited in the element's own plane and the finished surface is then transformed. Done at pixel level inside a
    // rotated clip, the antialiased edge of the element's own background is blended with the backdrop at its coverage and leaves a
    // fringe of c(1 - c) of the source; in the plane those edges are straight and the fringe cannot occur.
    private bool NeedsLocalPlane(int index, in DisplayItem it)
    {
        if ((_in3D && !_plane) || _clip.IsEmpty)
        {
            return false;
        }

        Matrix3x2 m = MatrixOf(it);
        if ((Math.Abs(m.M12) < 1e-5f && Math.Abs(m.M21) < 1e-5f) || (Math.Abs(m.M11) < 1e-5f && Math.Abs(m.M22) < 1e-5f))
        {
            // Axis-aligned (a scale, a translation or a quarter turn): edges stay on the pixel grid the painter chose.
            return false;
        }

        if (_blendPrefix is null)
        {
            int[] prefix = new int[_list.Count + 1];
            for (int k = 0; k < _list.Count; k++)
            {
                DisplayItem d = _list[k];
                prefix[k + 1] = prefix[k] + (d.Kind == ItemKind.PushGroup && d.Blend != BlendMode.Normal ? 1 : 0);
            }

            _blendPrefix = prefix;
        }

        if (it.MatchIndex <= index)
        {
            return false;
        }

        // The element's own mix-blend-mode wraps everything it paints and blends with what is behind the element (Compositing 1 §3.2):
        // a plane would hide that backdrop from it, so only groups strictly inside the element count.
        int own = index + 1 < it.MatchIndex && _list[index + 1].Kind == ItemKind.PushGroup && _list[index + 1].Blend != BlendMode.Normal
            && _list[index + 1].MatchIndex == it.MatchIndex - 1 ? 1 : 0;
        return _blendPrefix[it.MatchIndex] - _blendPrefix[index + 1] - own > 0;
    }

    private void PushLocalPlane(int index, in DisplayItem it)
    {
        Matrix3x2 own = MatrixOf(it);
        // Plane CSS px -> device pixels of the current target, and the scale the plane is drawn at so the warp does not magnify it.
        Matrix3x2 device = own * _ctm;
        if (!Matrix3x2.Invert(own, out _) || IsFlattening(device))
        {
            Save(ItemKind.PushTransform);
            _ctm = device;
            _clip = EmptyClip;
            return;
        }

        float sx = MathF.Sqrt((device.M11 * device.M11) + (device.M12 * device.M12));
        float sy = MathF.Sqrt((device.M21 * device.M21) + (device.M22 * device.M22));
        float planeDpr = Math.Clamp(Math.Max(sx, sy), 0.25f, 8f);

        // Root space -> plane space: back out the push's matrix and every enclosing one. The device matrix with the surface offset
        // and scale taken off is the map from plane to root CSS px.
        Matrix3x2 toRoot = device * Matrix3x2.CreateTranslation(_off.X, _off.Y) * Matrix3x2.CreateScale(1f / _dpr);
        if (_plane)
        {
            // Inside another plane the map above leads to that plane's CSS px; its own map to root space finishes the chain.
            if (!Matrix3x2.Invert(_planeInv, out Matrix3x2 outerToRoot))
            {
                Save(ItemKind.PushTransform);
                _ctm = device;
                _clip = EmptyClip;
                return;
            }

            toRoot *= outerToRoot;
        }

        if (!Matrix3x2.Invert(toRoot, out Matrix3x2 toPlane))
        {
            Save(ItemKind.PushTransform);
            _ctm = device;
            _clip = EmptyClip;
            return;
        }

        LayerStart start = BeginLayer(index, it, ItemKind.PushTransform3D, true, EffectBudget.Projection, out _skip, planeDpr, in toPlane);
        if (start != LayerStart.Opened)
        {
            if (start == LayerStart.TooMuchWork)
            {
                // Drawn directly through the matrix, without the plane of its own.
                Save(ItemKind.PushTransform);
                _ctm = device;
            }
            else
            {
                _next = _skip;
            }

            return;
        }

        _stack[_sp - 1].Proj = new Matrix4x4(own);
    }

    private void PushProjection(int index, in DisplayItem it)
    {
        if (BeginLayer(index, it, ItemKind.PushTransform3D, true, EffectBudget.Projection, out _skip) != LayerStart.Opened)
        {
            _next = _skip;
            return;
        }

        _stack[_sp - 1].Proj = it.Matrix4;
    }

    private void PopProjection()
    {
        // The plane was drawn at the scale recorded in its frame, which is the one it is mapped back with.
        float planeDpr = _dpr;
        Frame f = EndLayer(out Canvas layer);
        try
        {
            if (_clip.IsEmpty)
            {
                return;
            }

            Matrix4x4 m = f.Proj;
            Matrix3x2 parent = f.Ctm;
            if (!Matrix3x2.Invert(parent, out Matrix3x2 inv))
            {
                return;
            }

            // Destination bounds: the layer's corners through the projection and the parent's matrix.
            float lx0 = f.Region.X / planeDpr, ly0 = f.Region.Y / planeDpr, lx1 = f.Region.Right / planeDpr, ly1 = f.Region.Bottom / planeDpr;
            float minX = float.MaxValue, minY = float.MaxValue, maxX = float.MinValue, maxY = float.MinValue;
            bool unbounded = false;
            for (int i = 0; i < 4; i++)
            {
                float cx = (i & 1) == 0 ? lx0 : lx1, cy = (i & 2) == 0 ? ly0 : ly1;
                if (!TransformGeometry3.Map(in m, cx, cy, out float px, out float py))
                {
                    unbounded = true;
                    break;
                }

                Vector2 d = Vector2.Transform(new Vector2(px, py), parent);
                minX = Math.Min(minX, d.X);
                maxX = Math.Max(maxX, d.X);
                minY = Math.Min(minY, d.Y);
                maxY = Math.Max(maxY, d.Y);
            }

            long x0 = unbounded ? 0 : Math.Max((long)Math.Floor(minX), 0), y0 = unbounded ? 0 : Math.Max((long)Math.Floor(minY), 0);
            long x1 = unbounded ? _width : Math.Min((long)Math.Ceiling(maxX), _width), y1 = unbounded ? _height : Math.Min((long)Math.Ceiling(maxY), _height);
            if (_clip.IsRect)
            {
                x0 = Math.Max(x0, (long)Math.Floor(_clip.Rect.X));
                y0 = Math.Max(y0, (long)Math.Floor(_clip.Rect.Y));
                x1 = Math.Min(x1, (long)Math.Ceiling(_clip.Rect.Right));
                y1 = Math.Min(y1, (long)Math.Ceiling(_clip.Rect.Bottom));
            }

            if (x1 <= x0 || y1 <= y0 || (x1 - x0) * (y1 - y0) > MaxProjectedPixels)
            {
                return;
            }

            int w = (int)(x1 - x0), h = (int)(y1 - y0);
            Rgba32[] src = EffectArrays<Rgba32>.Take(f.Region.Width * f.Region.Height);
            layer.CopyTo<Rgba32>(src, new ImageRect(0, 0, f.Region.Width, f.Region.Height));
            Rgba32[] dst = EffectArrays<Rgba32>.Take(w * h);
            for (int y = 0; y < h; y++)
            {
                for (int x = 0; x < w; x++)
                {
                    // Destination pixel center, back through the parent's matrix, then the plane's homography, then to layer pixels.
                    Vector2 p = Vector2.Transform(new Vector2((float)x0 + x + 0.5f, (float)y0 + y + 0.5f), inv);
                    if (!TransformGeometry3.Unmap(in m, p.X, p.Y, out float u, out float v))
                    {
                        continue;
                    }

                    dst[(y * w) + x] = Sample(src, f.Region.Width, f.Region.Height, (u * planeDpr) - f.Region.X, (v * planeDpr) - f.Region.Y);
                }
            }

            using Canvas warped = new(w, h, PixelFormat.Rgba8);
            warped.CopyFrom<Rgba32>(dst, new ImageRect(0, 0, w, h));
            EffectArrays<Rgba32>.Give(src);
            EffectArrays<Rgba32>.Give(dst);
            Composite(warped, new RectI((int)x0, (int)y0, w, h), 1f, OBlend.Normal, false);
        }
        finally
        {
            layer.Dispose();
        }
    }

    // Bilinear sample of straight 8-bit RGBA at a continuous position (pixel centers at +0.5), edges transparent.
    private static Rgba32 Sample(Rgba32[] src, int w, int h, float x, float y)
    {
        float fx = x - 0.5f, fy = y - 0.5f;
        int ix = (int)Math.Floor(fx), iy = (int)Math.Floor(fy);
        float tx = fx - ix, ty = fy - iy;
        float r = 0, g = 0, b = 0, a = 0;
        for (int j = 0; j < 2; j++)
        {
            for (int i = 0; i < 2; i++)
            {
                int px = ix + i, py = iy + j;
                float wgt = (i == 0 ? 1 - tx : tx) * (j == 0 ? 1 - ty : ty);
                if (px < 0 || py < 0 || px >= w || py >= h || wgt <= 0f)
                {
                    continue;
                }

                Rgba32 s = src[(py * w) + px];
                float sa = s.A / 255f * wgt;
                r += s.R * sa;
                g += s.G * sa;
                b += s.B * sa;
                a += sa;
            }
        }

        if (a <= 0f)
        {
            return default;
        }

        return new Rgba32((byte)Math.Clamp(MathF.Round(r / a), 0, 255), (byte)Math.Clamp(MathF.Round(g / a), 0, 255), (byte)Math.Clamp(MathF.Round(b / a), 0, 255), (byte)Math.Clamp(MathF.Round(a * 255f), 0, 255));
    }

    // ---------------------------------------------------------------- pixel buffers (premultiplied float RGBA)

    // The arrays these give are the caller's to hand back to EffectArrays once nothing reads them.
    private static float[] Read(Canvas c, int w, int h)
    {
        Rgba32[] px = EffectArrays<Rgba32>.Take(w * h);
        c.CopyTo<Rgba32>(px, new ImageRect(0, 0, w, h));
        float[] f = ToFloat(px);
        EffectArrays<Rgba32>.Give(px);
        return f;
    }

    private float[] PartToFloat(Canvas source, (int X, int Y) off, int sourceW, int sourceH, RectI region)
    {
        Rgba32[] px = ReadPart(source, off, sourceW, sourceH, region);
        float[] f = ToFloat(px);
        EffectArrays<Rgba32>.Give(px);
        return f;
    }

    private static float[] ToFloat(Rgba32[] px)
    {
        float[] f = EffectArrays<float>.Take(px.Length * 4);
        for (int i = 0; i < px.Length; i++)
        {
            float a = px[i].A / 255f;
            f[i * 4] = px[i].R / 255f * a;
            f[(i * 4) + 1] = px[i].G / 255f * a;
            f[(i * 4) + 2] = px[i].B / 255f * a;
            f[(i * 4) + 3] = a;
        }

        return f;
    }

    private static void Write(Canvas c, float[] f, int w, int h)
    {
        Rgba32[] px = EffectArrays<Rgba32>.Take(w * h);
        for (int i = 0; i < px.Length; i++)
        {
            float a = Math.Clamp(f[(i * 4) + 3], 0f, 1f);
            if (a <= 0f)
            {
                continue;
            }

            px[i] = new Rgba32(
                (byte)Math.Clamp(MathF.Round(f[i * 4] / a * 255f), 0f, 255f),
                (byte)Math.Clamp(MathF.Round(f[(i * 4) + 1] / a * 255f), 0f, 255f),
                (byte)Math.Clamp(MathF.Round(f[(i * 4) + 2] / a * 255f), 0f, 255f),
                (byte)Math.Clamp(MathF.Round(a * 255f), 0f, 255f));
        }

        c.CopyFrom<Rgba32>(px, new ImageRect(0, 0, w, h));
        EffectArrays<Rgba32>.Give(px);
    }

    // ---------------------------------------------------------------- filter functions (Filter Effects 1 §5; sRGB)

    private float[] ApplyOp(float[] px, int w, int h, in FilterOp op, float scale, bool mirror = false)
    {
        switch (op.Kind)
        {
            case FilterOpKind.Blur:
                return mirror ? BlurMirrored(px, w, h, op.A * scale) : Blur(px, w, h, op.A * scale);
            case FilterOpKind.DropShadow:
                return DropShadow(px, w, h, op, scale);
            case FilterOpKind.Brightness:
                Scale(px, op.A);
                return px;
            case FilterOpKind.Opacity:
                {
                    float k = Math.Clamp(op.A, 0f, 1f);
                    for (int i = 0; i < px.Length; i++)
                    {
                        px[i] *= k;
                    }

                    return px;
                }
            case FilterOpKind.Contrast:
                {
                    // Per straight channel c' = (c − ½)·k + ½, which on premultiplied values is p' = k·p + a·(½ − ½k).
                    float k = op.A;
                    for (int i = 0; i < px.Length; i += 4)
                    {
                        float a = px[i + 3];
                        for (int c = 0; c < 3; c++)
                        {
                            px[i + c] = Cap((k * px[i + c]) + (a * (0.5f - (0.5f * k))), a);
                        }
                    }

                    return px;
                }

            case FilterOpKind.Invert:
                {
                    float k = Math.Clamp(op.A, 0f, 1f);
                    for (int i = 0; i < px.Length; i += 4)
                    {
                        float a = px[i + 3];
                        for (int c = 0; c < 3; c++)
                        {
                            px[i + c] = Cap(((1f - (2f * k)) * px[i + c]) + (k * a), a);
                        }
                    }

                    return px;
                }

            case FilterOpKind.Grayscale:
                {
                    float a = 1f - Math.Clamp(op.A, 0f, 1f);
                    return Matrix(px, 0.2126f + (0.7874f * a), 0.7152f - (0.7152f * a), 0.0722f - (0.0722f * a), 0.2126f - (0.2126f * a), 0.7152f + (0.2848f * a), 0.0722f - (0.0722f * a), 0.2126f - (0.2126f * a), 0.7152f - (0.7152f * a), 0.0722f + (0.9278f * a));
                }

            case FilterOpKind.Sepia:
                {
                    float a = 1f - Math.Clamp(op.A, 0f, 1f);
                    return Matrix(px, 0.393f + (0.607f * a), 0.769f - (0.769f * a), 0.189f - (0.189f * a), 0.349f - (0.349f * a), 0.686f + (0.314f * a), 0.168f - (0.168f * a), 0.272f - (0.272f * a), 0.534f - (0.534f * a), 0.131f + (0.869f * a));
                }

            case FilterOpKind.Saturate:
                {
                    float s = op.A;
                    return Matrix(px, 0.213f + (0.787f * s), 0.715f - (0.715f * s), 0.072f - (0.072f * s), 0.213f - (0.213f * s), 0.715f + (0.285f * s), 0.072f - (0.072f * s), 0.213f - (0.213f * s), 0.715f - (0.715f * s), 0.072f + (0.928f * s));
                }

            default:
                {
                    float cs = MathF.Cos(op.A), sn = MathF.Sin(op.A);
                    return Matrix(
                        px,
                        0.213f + (cs * 0.787f) - (sn * 0.213f), 0.715f - (cs * 0.715f) - (sn * 0.715f), 0.072f - (cs * 0.072f) + (sn * 0.928f),
                        0.213f - (cs * 0.213f) + (sn * 0.143f), 0.715f + (cs * 0.285f) + (sn * 0.140f), 0.072f - (cs * 0.072f) - (sn * 0.283f),
                        0.213f - (cs * 0.213f) - (sn * 0.787f), 0.715f - (cs * 0.715f) + (sn * 0.715f), 0.072f + (cs * 0.928f) + (sn * 0.072f));
                }
        }
    }

    // Filter Effects 1 §4.2: a url() step runs the SVG filter element on the layer. The layer becomes the source graphic of a small
    // SVG document, and OneImage.Svg renders the filter chain over it; user space is the filtered box's, as the spec asks for HTML.
    private float[] ApplySvgFilter(float[] px, RectI layer, Matrix3x2 ctm, in DisplayItem item, int index)
    {
        string? filter = item.GetFilterReference(index, out RectF region, out float ox, out float oy, out float bw, out float bh);
        int w = layer.Width, h = layer.Height;
        if (filter is null || region.IsEmpty || w < 1 || h < 1 || w > 8192 || h > 8192)
        {
            return px;
        }

        if (_options.Images is ImageStore store)
        {
            filter = store.EmbedSvgImages(filter);
        }
        else if (_options.Images is { } pictures && item.GetFilterImageCount(index) is > 0 and var count)
        {
            var handles = new ImageHandle?[count];
            for (int i = 0; i < count; i++)
            {
                handles[i] = item.GetFilterImage(index, i);
            }

            filter = SvgResolvedImages.Embed(filter, handles, pictures);
        }

        int idAt = filter.IndexOf(" id=\"", StringComparison.Ordinal);
        int idEnd = idAt < 0 ? -1 : filter.IndexOf('"', idAt + 5);
        Matrix3x2 userToLayer = Matrix3x2.CreateTranslation(ox, oy) * ctm * Matrix3x2.CreateTranslation(-layer.X, -layer.Y);
        if (idEnd < 0 || !Matrix3x2.Invert(userToLayer, out Matrix3x2 inv))
        {
            return px;
        }

        string id = filter.Substring(idAt + 5, idEnd - idAt - 5);
        if (MathF.Abs(userToLayer.M12) > 1e-6f || MathF.Abs(userToLayer.M21) > 1e-6f || MathF.Abs(inv.M11) < 1e-12f || MathF.Abs(inv.M22) < 1e-12f)
        {
            return px; // a rotated or skewed filter space: the layer would not map to a user-space rectangle
        }

        try
        {
            string png;
            using (Canvas tmp = new(w, h, PixelFormat.Rgba8))
            {
                Write(tmp, px, w, h);
                using var ms = new MemoryStream();
                tmp.AsImage().Save(ms, OneImage.PngFormat.Instance);
                png = Convert.ToBase64String(ms.GetBuffer(), 0, (int)ms.Length);
            }

            // The layer, as the user-space rectangle it covers.
            Vector2 u0 = Vector2.Transform(Vector2.Zero, inv), u1 = Vector2.Transform(new Vector2(w, h), inv);
            string doc = SvgFilterDocument(filter, id, png, userToLayer, u0.X, u0.Y, u1.X - u0.X, u1.Y - u0.Y, w, h, bw, bh);
            byte[] bytes = Encoding.UTF8.GetBytes(doc);
            OneImage.Image image = OneImage.Image.Load(bytes, LoadOptionsFor(bytes));
            if (image.Width != w || image.Height != h)
            {
                image = image.Resize(w, h, OneImage.Fit.Stretch);
            }

            return ToFloat(image.ToArray<Rgba32>(0, _ct));
        }
        catch (Exception ex) when (ex is OneImage.ImageException or ArgumentException or InvalidOperationException or FormatException)
        {
            _diagnostics?.Add(DiagnosticKind.InvalidValue, "filter: the SVG filter could not be applied (" + ex.GetType().Name + ")");
            return px;
        }
    }

    // The source graphic reaches the filter through an feImage, so that the filtered element is only the border box (a rect): the
    // bounding box that objectBoundingBox units refer to is the box, not the extent of the layer. A first primitive that is not
    // given an input then reads this image, as it would read SourceGraphic, and SourceGraphic and SourceAlpha name it.
    private static string SvgFilterDocument(string filter, string id, string png, in Matrix3x2 userToLayer, float ux, float uy, float uw, float uh, int w, int h, float bw, float bh)
    {
        static string N(float v) => v.ToString("R", CultureInfo.InvariantCulture);
        int open = filter.IndexOf('>', StringComparison.Ordinal);
        bool selfClosed = open > 0 && filter[open - 1] == '/';
        string head = selfClosed ? filter[..(open - 1)] + ">" : filter[..(open + 1)];
        string tail = selfClosed ? "</filter>" : filter[(open + 1)..];
        foreach (string q in new[] { "\"", "'" })
        {
            tail = tail.Replace("=" + q + "SourceGraphic" + q, "=" + q + "__src" + q, StringComparison.Ordinal)
                .Replace("=" + q + "SourceAlpha" + q, "=" + q + "__alpha" + q, StringComparison.Ordinal);
        }

        bool obb = head.Contains("primitiveUnits=\"objectBoundingBox\"", StringComparison.Ordinal) || head.Contains("primitiveUnits='objectBoundingBox'", StringComparison.Ordinal);
        float sx = obb && bw > 0 ? 1f / bw : 1f, sy = obb && bh > 0 ? 1f / bh : 1f;
        string inserted = string.Concat(
            "<feImage x=\"", N(ux * sx), "\" y=\"", N(uy * sy), "\" width=\"", N(uw * sx), "\" height=\"", N(uh * sy),
            "\" preserveAspectRatio=\"none\" color-interpolation-filters=\"sRGB\" result=\"__src\" href=\"data:image/png;base64,", png, "\"/>",
            (tail.Contains("__alpha", StringComparison.Ordinal) ? "<feColorMatrix in=\"__src\" type=\"matrix\" values=\"0 0 0 0 0 0 0 0 0 0 0 0 0 0 0 0 0 0 1 0\" color-interpolation-filters=\"sRGB\" result=\"__alpha\"/>" : string.Empty),
            // The previous result is what a first primitive without an input reads, so it must be the source again.
            "<feOffset in=\"__src\" dx=\"0\" dy=\"0\" color-interpolation-filters=\"sRGB\"/>");
        string m = string.Concat("matrix(", N(userToLayer.M11), " ", N(userToLayer.M12), " ", N(userToLayer.M21), " ", N(userToLayer.M22), " ", N(userToLayer.M31), " ", N(userToLayer.M32), ")");

        // Filter Effects 1 §15.7: a percentage in a primitive's subregion refers to the filtered element's box, so that box is the
        // viewport the filter is read in.
        string open2 = bw > 0 && bh > 0 ? string.Concat("<svg width=\"", N(bw), "\" height=\"", N(bh), "\" overflow=\"visible\">") : string.Empty;
        string close2 = open2.Length > 0 ? "</svg>" : string.Empty;
        return string.Concat(
            "<svg xmlns=\"http://www.w3.org/2000/svg\" xmlns:xlink=\"http://www.w3.org/1999/xlink\" width=\"", w.ToString(CultureInfo.InvariantCulture),
            "\" height=\"", h.ToString(CultureInfo.InvariantCulture), "\" viewBox=\"0 0 ", w.ToString(CultureInfo.InvariantCulture), " ", h.ToString(CultureInfo.InvariantCulture),
            "\"><g transform=\"", m, "\">", open2, head, inserted, tail, "<g filter=\"url(#", id, ")\"><rect x=\"0\" y=\"0\" width=\"", N(bw), "\" height=\"", N(bh), "\" fill=\"#000\" fill-opacity=\"0\"/></g>", close2, "</g></svg>");
    }

    // Premultiplied channels lie in [0, alpha]; a blur can leave alpha a hair below zero, which Math.Clamp rejects.
    private static float Cap(float v, float alpha) => alpha <= 0f ? 0f : Math.Clamp(v, 0f, alpha);

    private static void Scale(float[] px, float k)
    {
        for (int i = 0; i < px.Length; i += 4)
        {
            float a = px[i + 3];
            px[i] = Cap(px[i] * k, a);
            px[i + 1] = Cap(px[i + 1] * k, a);
            px[i + 2] = Cap(px[i + 2] * k, a);
        }
    }

    private static float[] Matrix(float[] px, float a, float b, float c, float d, float e, float f, float g, float h, float i2)
    {
        for (int i = 0; i < px.Length; i += 4)
        {
            float r = px[i], gg = px[i + 1], bb = px[i + 2], al = px[i + 3];
            px[i] = Cap((a * r) + (b * gg) + (c * bb), al);
            px[i + 1] = Cap((d * r) + (e * gg) + (f * bb), al);
            px[i + 2] = Cap((g * r) + (h * gg) + (i2 * bb), al);
        }

        return px;
    }

    private float[] DropShadow(float[] px, int w, int h, in FilterOp op, float scale)
    {
        int dx = (int)MathF.Round(op.A * scale), dy = (int)MathF.Round(op.B * scale);
        float[] sh = EffectArrays<float>.Take(px.Length);
        for (int y = 0; y < h; y++)
        {
            _ct.ThrowIfCancellationRequested();
            int sy = y - dy;
            if (sy < 0 || sy >= h)
            {
                continue;
            }

            for (int x = 0; x < w; x++)
            {
                int sx = x - dx;
                if (sx < 0 || sx >= w)
                {
                    continue;
                }

                float a = px[(((sy * w) + sx) * 4) + 3] * op.Color.A;
                int o = ((y * w) + x) * 4;
                sh[o] = op.Color.R * a;
                sh[o + 1] = op.Color.G * a;
                sh[o + 2] = op.Color.B * a;
                sh[o + 3] = a;
            }
        }

        sh = Blur(sh, w, h, op.C * scale);
        for (int i = 0; i < px.Length; i += 4)
        {
            float inv = 1f - px[i + 3];
            sh[i] = px[i] + (sh[i] * inv);
            sh[i + 1] = px[i + 1] + (sh[i + 1] * inv);
            sh[i + 2] = px[i + 2] + (sh[i + 2] * inv);
            sh[i + 3] = px[i + 3] + (sh[i + 3] * inv);
        }

        EffectArrays<float>.Give(px);
        return sh;
    }

    // Gaussian blur of premultiplied data (Filter Effects 1 §5.1: standard deviation sigma; Gaussian for small sigma, three box blurs
    // of the size the SVG filter spec gives for large ones). Pixels outside the layer count as transparent.
    private float[] Blur(float[] px, int w, int h, float sigma)
    {
        sigma = Math.Min(sigma, MaxSigma);
        if (!(sigma > 0.05f))
        {
            return px;
        }

        float[] tmp = EffectArrays<float>.Take(px.Length);
        if (sigma <= 8f)
        {
            int r = (int)MathF.Ceiling(sigma * 3f);
            float[] k = new float[(2 * r) + 1];
            float sum = 0f;
            for (int i = -r; i <= r; i++)
            {
                k[i + r] = MathF.Exp(-(i * i) / (2f * sigma * sigma));
                sum += k[i + r];
            }

            for (int i = 0; i < k.Length; i++)
            {
                k[i] /= sum;
            }

            ConvolveRows(px, tmp, w, h, k, r);
            ConvolveColumns(tmp, px, w, h, k, r);
            EffectArrays<float>.Give(tmp);
            return px;
        }

        int d = (int)MathF.Floor((sigma * 3f * MathF.Sqrt(2f * MathF.PI) / 4f) + 0.5f);
        for (int pass = 0; pass < 3; pass++)
        {
            BoxRows(px, tmp, w, h, d);
            BoxColumns(tmp, px, w, h, d);
        }

        EffectArrays<float>.Give(tmp);

        return px;
    }

    // The pixels of a device-space region of the current layer, read from another layer of the stack (whose origin is off); transparent where
    // that layer has none.
    private Rgba32[] ReadPart(Canvas source, (int X, int Y) off, int sourceW, int sourceH, RectI region)
    {
        Rgba32[] result = EffectArrays<Rgba32>.Take(region.Width * region.Height);
        int dx = _off.X - off.X, dy = _off.Y - off.Y;
        long sx0 = Math.Max((long)region.X + dx, 0), sy0 = Math.Max((long)region.Y + dy, 0);
        long sx1 = Math.Min((long)region.X + dx + region.Width, sourceW), sy1 = Math.Min((long)region.Y + dy + region.Height, sourceH);
        if (sx1 > sx0 && sy1 > sy0)
        {
            int pw = (int)(sx1 - sx0);
            Rgba32[] part = EffectArrays<Rgba32>.Take(pw * (int)(sy1 - sy0));
            source.CopyTo<Rgba32>(part, new ImageRect((int)sx0, (int)sy0, pw, (int)(sy1 - sy0)));
            for (int row = 0; row < sy1 - sy0; row++)
            {
                Array.Copy(part, row * pw, result, (((int)(sy0 - dy - region.Y) + row) * region.Width) + (int)(sx0 - dx - region.X), pw);
            }

            EffectArrays<Rgba32>.Give(part);
        }

        return result;
    }

    // A blur whose edges mirror the image (the edge mode of backdrop filters): the image is padded with its reflection (period 2n) by
    // three deviations, blurred, and cropped. A deviation that covers the whole image averages it.
    private float[] BlurMirrored(float[] px, int w, int h, float sigma)
    {
        if (!(sigma > 0.05f) || w < 1 || h < 1)
        {
            return px;
        }

        if (sigma >= Math.Max(w, h))
        {
            float s0 = 0, s1 = 0, s2 = 0, s3 = 0;
            for (int i = 0; i < px.Length; i += 4)
            {
                s0 += px[i];
                s1 += px[i + 1];
                s2 += px[i + 2];
                s3 += px[i + 3];
            }

            float n = w * (float)h;
            for (int i = 0; i < px.Length; i += 4)
            {
                px[i] = s0 / n;
                px[i + 1] = s1 / n;
                px[i + 2] = s2 / n;
                px[i + 3] = s3 / n;
            }

            return px;
        }

        sigma = Math.Min(sigma, MaxSigma);
        int pad = (int)Math.Ceiling(sigma * 3f);
        int pw = w + (2 * pad), ph = h + (2 * pad);
        float[] big = EffectArrays<float>.Take(pw * ph * 4);
        static int Reflect(int i, int n)
        {
            int period = 2 * n, m = ((i % period) + period) % period;
            return m < n ? m : period - 1 - m;
        }

        for (int y = 0; y < ph; y++)
        {
            int sy = Reflect(y - pad, h);
            for (int x = 0; x < pw; x++)
            {
                Array.Copy(px, ((sy * w) + Reflect(x - pad, w)) * 4, big, ((y * pw) + x) * 4, 4);
            }
        }

        big = Blur(big, pw, ph, sigma);
        for (int y = 0; y < h; y++)
        {
            Array.Copy(big, (((y + pad) * pw) + pad) * 4, px, y * w * 4, w * 4);
        }

        EffectArrays<float>.Give(big);

        return px;
    }

    // The blur passes treat the four channels of a pixel as one vector, and the vertical passes walk whole rows, which keeps memory
    // access sequential. Each lane does the same additions in the same order as one channel of one column would on its own, so the
    // result does not depend on the vector width.
    private void ConvolveRows(float[] src, float[] dst, int w, int h, float[] k, int r)
    {
        for (int y = 0; y < h; y++)
        {
            _ct.ThrowIfCancellationRequested();
            int row = y * w * 4;
            for (int p = 0; p < w; p++)
            {
                Vector128<float> acc = Vector128<float>.Zero;
                int from = Math.Max(0, p - r), to = Math.Min(w - 1, p + r);
                for (int q = from; q <= to; q++)
                {
                    acc += Vector128.Create(src, row + (q * 4)) * k[q - p + r];
                }

                acc.CopyTo(dst, row + (p * 4));
            }
        }
    }

    private void ConvolveColumns(float[] src, float[] dst, int w, int h, float[] k, int r)
    {
        int stride = w * 4;
        for (int p = 0; p < h; p++)
        {
            _ct.ThrowIfCancellationRequested();
            Span<float> into = dst.AsSpan(p * stride, stride);
            into.Clear();
            int from = Math.Max(0, p - r), to = Math.Min(h - 1, p + r);
            for (int q = from; q <= to; q++)
            {
                float wgt = k[q - p + r];
                ReadOnlySpan<float> row = src.AsSpan(q * stride, stride);
                int i = 0;
                for (; i <= stride - Vector<float>.Count; i += Vector<float>.Count)
                {
                    (new Vector<float>(into[i..]) + (new Vector<float>(row[i..]) * wgt)).CopyTo(into[i..]);
                }

                for (; i < stride; i++)
                {
                    into[i] += row[i] * wgt;
                }
            }
        }
    }

    // A box blur of width d centered on the pixel (for even d, the SVG rule's offset alternation is not applied: the box is centered at a half pixel).
    private void BoxRows(float[] src, float[] dst, int w, int h, int d)
    {
        if (d <= 1)
        {
            Array.Copy(src, dst, src.Length);
            return;
        }

        int left = d / 2, right = d - left - 1;
        float inv = 1f / d;
        for (int y = 0; y < h; y++)
        {
            _ct.ThrowIfCancellationRequested();
            int row = y * w * 4;
            Vector128<float> sum = Vector128<float>.Zero;
            for (int q = 0; q <= Math.Min(right, w - 1); q++)
            {
                sum += Vector128.Create(src, row + (q * 4));
            }

            for (int p = 0; p < w; p++)
            {
                (sum * inv).CopyTo(dst, row + (p * 4));
                int add = p + right + 1, sub = p - left;
                if (add < w)
                {
                    sum += Vector128.Create(src, row + (add * 4));
                }

                if (sub >= 0)
                {
                    sum -= Vector128.Create(src, row + (sub * 4));
                }
            }
        }
    }

    private void BoxColumns(float[] src, float[] dst, int w, int h, int d)
    {
        if (d <= 1)
        {
            Array.Copy(src, dst, src.Length);
            return;
        }

        int left = d / 2, right = d - left - 1;
        float inv = 1f / d;
        int stride = w * 4;
        float[] sums = EffectArrays<float>.Take(stride);
        for (int q = 0; q <= Math.Min(right, h - 1); q++)
        {
            Accumulate(sums, src.AsSpan(q * stride, stride), 1f);
        }

        for (int p = 0; p < h; p++)
        {
            _ct.ThrowIfCancellationRequested();
            Span<float> into = dst.AsSpan(p * stride, stride);
            int i = 0;
            for (; i <= stride - Vector<float>.Count; i += Vector<float>.Count)
            {
                (new Vector<float>(sums, i) * inv).CopyTo(into[i..]);
            }

            for (; i < stride; i++)
            {
                into[i] = sums[i] * inv;
            }

            int add = p + right + 1, sub = p - left;
            if (add < h)
            {
                Accumulate(sums, src.AsSpan(add * stride, stride), 1f);
            }

            if (sub >= 0)
            {
                Accumulate(sums, src.AsSpan(sub * stride, stride), -1f);
            }
        }

        EffectArrays<float>.Give(sums);
    }

    // sums += row, or sums -= row.
    private static void Accumulate(float[] sums, ReadOnlySpan<float> row, float sign)
    {
        int i = 0;
        for (; i <= sums.Length - Vector<float>.Count; i += Vector<float>.Count)
        {
            Vector<float> s = new(sums, i), v = new(row[i..]);
            (sign > 0f ? s + v : s - v).CopyTo(sums, i);
        }

        for (; i < sums.Length; i++)
        {
            sums[i] = sign > 0f ? sums[i] + row[i] : sums[i] - row[i];
        }
    }
}

// The same plane mapping as the engine's transform geometry, kept here so the raster backend does not depend on engine internals.
internal static class TransformGeometry3
{
    public static bool Map(in Matrix4x4 m, float x, float y, out float ox, out float oy)
    {
        float w = (x * m.M14) + (y * m.M24) + m.M44;
        ox = oy = 0f;
        if (!(w > 1e-6f))
        {
            return false;
        }

        ox = ((x * m.M11) + (y * m.M21) + m.M41) / w;
        oy = ((x * m.M12) + (y * m.M22) + m.M42) / w;
        return float.IsFinite(ox) && float.IsFinite(oy);
    }

    public static bool Unmap(in Matrix4x4 m, float x, float y, out float ox, out float oy)
    {
        ox = oy = 0f;
        double a = m.M11, b = m.M12, c = m.M14, d = m.M21, e = m.M22, f = m.M24, g = m.M41, h = m.M42, i = m.M44;
        double det = (a * ((e * i) - (f * h))) - (b * ((d * i) - (f * g))) + (c * ((d * h) - (e * g)));
        if (Math.Abs(det) < 1e-12 || !double.IsFinite(det))
        {
            return false;
        }

        double k = 1.0 / det;
        double ia = ((e * i) - (f * h)) * k, ib = ((c * h) - (b * i)) * k, ic = ((b * f) - (c * e)) * k;
        double id = ((f * g) - (d * i)) * k, ie = ((a * i) - (c * g)) * k, iff = ((c * d) - (a * f)) * k;
        double ig = ((d * h) - (e * g)) * k, ih = ((b * g) - (a * h)) * k, ii = ((a * e) - (b * d)) * k;
        double w = (x * ic) + (y * iff) + ii;
        if (Math.Abs(w) < 1e-12)
        {
            return false;
        }

        double ux = ((x * ia) + (y * id) + ig) / w, uy = ((x * ib) + (y * ie) + ih) / w;
        ox = (float)ux;
        oy = (float)uy;
        // The point must project in front of the viewer.
        return Map(in m, ox, oy, out _, out _);
    }
}
