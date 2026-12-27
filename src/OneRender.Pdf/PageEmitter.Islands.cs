using System.Numerics;
using OnePdf;
using OneRender.Image;
using OneRender.Painting;

namespace OneRender.Pdf;

internal sealed partial class PageEmitter
{
    internal static bool IsLeaf(ItemKind k) =>
        k is ItemKind.FillRect or ItemKind.FillRoundedRect or ItemKind.FillPath or ItemKind.Border or ItemKind.BoxShadow or ItemKind.Image or ItemKind.GlyphRun
            or ItemKind.SvgImage or ItemKind.BackdropFilter;

    private int CountLeaves(int from, int to, int limit)
    {
        int n = 0;
        int i = from;
        while (i < to && n < limit)
        {
            if (!_mark[i])
            {
                i = NextMarked(i, to);
                continue;
            }

            DisplayItem it = _list[i];
            if (IsLeaf(it.Kind))
            {
                n++;
            }

            i++;
        }

        return n;
    }

    /// <summary>
    /// The area the items from <paramref name="from"/> to <paramref name="to"/> (inclusive) can touch, in the space they are painted
    /// in: leaf bounds carried through the transforms inside the range, widened by the outset of a filter that starts the range.
    /// Clips are not applied, so it is conservative.
    /// </summary>
    private RectF LocalBoundsOf(int from, int to)
    {
        var stack = new List<Matrix3x2>(4) { Matrix3x2.Identity };
        RectF bounds = RectF.Empty;
        for (int k = from; k <= to && k < _list.Count; k++)
        {
            DisplayItem it = _list[k];
            switch (it.Kind)
            {
                case ItemKind.PushTransform:
                    stack.Add(it.Matrix * stack[^1]);
                    break;
                case ItemKind.PushTransform3D:
                    {
                        Matrix4x4 m = it.Matrix4;
                        float w = m.M44 == 0f ? 1f : m.M44;
                        stack.Add(new Matrix3x2(m.M11 / w, m.M12 / w, m.M21 / w, m.M22 / w, m.M41 / w, m.M42 / w) * stack[^1]);
                        break;
                    }

                case ItemKind.PushFilter:
                    // Filter Effects 1 §15.1: an SVG filter paints inside its region, which can lie outside what it filters.
                    for (int step = 0; step < it.FilterOpCount; step++)
                    {
                        if (it.GetFilterReference(step, out RectF region, out _, out _, out _, out _) is not null && !region.IsEmpty)
                        {
                            bounds = RectF.Union(bounds, region.Transform(stack[^1]));
                        }
                    }

                    break;
                case ItemKind.PopTransform:
                    if (stack.Count > 1)
                    {
                        stack.RemoveAt(stack.Count - 1);
                    }

                    break;
                default:
                    if (IsLeaf(it.Kind))
                    {
                        RectF lb = it.LocalBounds;
                        if (!lb.IsEmpty)
                        {
                            bounds = RectF.Union(bounds, lb.Transform(stack[^1]));
                        }
                    }

                    break;
            }
        }

        if (bounds.IsEmpty)
        {
            return bounds;
        }

        DisplayItem head = _list[from];
        float outset = 0f;
        if (head.Kind == ItemKind.PushFilter)
        {
            for (int k = 0; k < head.FilterOpCount; k++)
            {
                FilterOp op = head.GetFilterOp(k);
                if (op.Kind == FilterOpKind.Blur)
                {
                    outset += 3f * Math.Max(0f, op.A);
                }
                else if (op.Kind == FilterOpKind.DropShadow)
                {
                    outset += (3f * Math.Max(0f, op.C)) + MathF.Abs(op.A) + MathF.Abs(op.B);
                }
            }
        }

        outset += 1f;
        return new RectF(bounds.X - outset, bounds.Y - outset, bounds.Width + (2 * outset), bounds.Height + (2 * outset));
    }

    // ------------------------------------------------------------------ rasterized islands

    /// <summary>
    /// Draws items PDF cannot express (a blur, other filters, a perspective projection, inline SVG, a blurred shadow) as an image with
    /// an alpha channel. The items from <paramref name="from"/> to <paramref name="to"/> are copied to a list of their own, drawn by the
    /// reference rasterizer at <see cref="PdfOutputOptions.RasterDpi"/>, and the picture is placed where the items were.
    /// </summary>
    // False when the picture is of a filtered or masked scope and the effect budget cannot pay for it: the caller then writes the
    // content without the effect. Everything else is dealt with here, drawn or left out.
    private bool Island(int from, int to, string what, bool report = true)
    {
        RectF b = LocalBoundsOf(from, to);
        if (b.IsEmpty)
        {
            return true;
        }

        double scale = _s.Options.RasterDpi / 96.0;
        bool shadow = what is "blurred shadow";
        if (shadow && _list[from].ShadowBlur > 0)
        {
            // A blur has no detail finer than its standard deviation (CSS Backgrounds 3 §7.2: half the blur radius), so a few samples per
            // deviation reproduce it and the picture of a wide shadow stays small. The edge of the box is cut by a vector clip below.
            scale = Math.Min(scale, ShadowSamplesPerDeviation / (_list[from].ShadowBlur / 2.0));
        }

        const double MaxPixelsPerImage = 16e6;
        double area = (double)b.Width * scale * ((double)b.Height * scale);
        bool reduced = false;
        if (area > MaxPixelsPerImage)
        {
            scale *= Math.Sqrt(MaxPixelsPerImage / area);
            reduced = true;
            if (shadow)
            {
                // A shadow's picture is already sampled as coarsely as its blur allows; one that would still need more than the cap is
                // geometry no page holds, and is left out like any island the rasterizer refuses.
                _s.Diagnostics.Add(DiagnosticKind.Unsupported, what + " (item " + _list[from].Id.Value + ") is not drawn: it could not be rasterized (the picture would need more than " + (long)MaxPixelsPerImage + " pixels)");
                return true;
            }
        }

        if (!shadow && scale < MinPictureScale)
        {
            _s.Diagnostics.Add(DiagnosticKind.Unsupported, what + " (item " + _list[from].Id.Value + ") is not drawn: it is too large to be rasterized");
            return _list[from].Kind is not (ItemKind.PushFilter or ItemKind.PushMask);
        }

        int pw = (int)Math.Clamp(Math.Ceiling(b.Width * scale), 1, DisplayListRasterizer.MaxDimension);
        int ph = (int)Math.Clamp(Math.Ceiling(b.Height * scale), 1, DisplayListRasterizer.MaxDimension);
        // Cards, buttons and list rows repeat the same shadow many times; the picture depends only on the shadow's own geometry and the
        // resolution, so equal shadows share one picture (and one image in the file).
        ShadowKey key = default;
        PdfCreatedImage? image = null;
        if (shadow)
        {
            DisplayItem head = _list[from];
            key = ShadowKey.Of(in head, b, pw, ph, scale);
            _s.ShadowImages.TryGetValue(key, out image);
        }

        (string Markup, PaintColor Color, RectF Rect, int Width, int Height) svg = default;
        if (from == to && _list[from].Kind == ItemKind.SvgImage)
        {
            DisplayItem item = _list[from];
            svg = (item.SvgMarkup ?? string.Empty, item.SvgColor, new RectF(item.Rect.X - b.X, item.Rect.Y - b.Y, item.Rect.Width, item.Rect.Height), pw, ph);
            _s.SvgImages.TryGetValue(svg, out image);
        }

        if (image is null)
        {
            if (!PayForPicture(from, what, (long)pw * ph, out bool scoped))
            {
                return !scoped;
            }

            if (_s.IslandPixels + ((long)pw * ph) > PdfShared.MaxIslandPixels)
            {
                _s.Diagnostics.Add(DiagnosticKind.LimitExceeded, what + " (item " + _list[from].Id.Value + ") is not drawn: the document already holds " + PdfShared.MaxIslandPixels + " pixels of rasterized content");
                return true;
            }

            _s.IslandPixels += (long)pw * ph;
            try
            {
                if (shadow)
                {
                    DisplayItem item = _list[from];
                    image = _s.EmbedShadow(ShadowPicture.Render(in item, b, pw, ph), pw, ph, item.ShadowColor);
                    _s.ShadowImages[key] = image;
                }
                else
                {
                    var sub = new DisplayList();
                    sub.PushTransform(ItemId.Of(uint.MaxValue, ushort.MaxValue, ushort.MaxValue), Matrix3x2.CreateTranslation(-b.X, -b.Y));
                    DisplayListCopier.Copy(_list, from, to, sub, new Vector2(-b.X, -b.Y));
                    sub.PopTransform();
                    RgbaImage pixels = DisplayListRasterizer.Render(
                        sub,
                        pw,
                        ph,
                        new RasterOptions { DevicePixelRatio = (float)scale, Background = PaintColor.Transparent, Images = _s.Images, Diagnostics = _s.Diagnostics, SvgWork = _s.SvgWork, Budget = _s.Effects },
                        _token);
                    image = _s.Embed(pixels);
                    if (svg.Markup is not null)
                    {
                        _s.SvgImages[svg] = image;
                    }
                }
            }
            catch (RasterizationException e)
            {
                // Hostile geometry (coordinates beyond what the rasterizer or the shadow picture accepts) leaves a hole and a diagnostic, never an exception from the writer.
                _s.Diagnostics.Add(DiagnosticKind.Unsupported, what + " (item " + _list[from].Id.Value + ") is not drawn: it could not be rasterized (" + e.Message + ")");
                return true;
            }
        }

        if (report)
        {
            _s.Diagnostics.Add(
                DiagnosticKind.Unsupported,
                what + " (item " + _list[from].Id.Value + ") is drawn as a " + pw + "×" + ph + " px image" + (reduced ? " at reduced resolution" : " at " + (int)Math.Round(scale * 96) + " dpi") + " because PDF cannot express it");
        }

        bool content = !(what is "blurred shadow");
        BeginLeaf(content, _list[from].RootBounds.IsEmpty ? b : _list[from].RootBounds);
        bool saved = BeginAlpha(1f);
        if (shadow)
        {
            DisplayItem item = _list[from];
            ClipShadow(in item, b);
        }

        DrawPicture(image, b.X, b.Y + b.Height, b.Width, -b.Height);
        if (shadow)
        {
            _b.Restore();
        }

        EndAlpha(saved);
        return true;
    }

    // ISO 32000-2 11.6.5.3 and 11.6.4.3: there is one soft mask in the graphics state. An image with transparency of its own, or a
    // gradient that sets one for its alpha, replaces the CSS mask in force; inside a transparency group it is composited first and the
    // group is what gets masked.
    private bool UnderSoftMask()
    {
        for (int i = 0; i < _sp; i++)
        {
            if (_scopes[i].Closer == Closer.MaskRestore)
            {
                return true;
            }
        }

        return false;
    }

    private void DrawPicture(PdfCreatedImage image, double x, double y, double width, double height)
    {
        if (!UnderSoftMask())
        {
            _b.DrawImage(image, x, y, width, height);
            return;
        }

        // One group for each image, on the unit square, however often it is drawn (tiles).
        if (!_s.MaskedImages.TryGetValue(image, out PdfFormXObject? group))
        {
            PdfFormContentBuilder fb = _s.Writer.BeginForm(new PdfRectangle(0, 0, 1, 1));
            fb.SetTransparencyGroup(true);
            fb.DrawImage(image, 0, 0, 1, 1);
            _s.MaskedImages[image] = group = fb.Commit();
        }

        _b.Save();
        _b.Transform(width, 0, 0, height, x, y);
        _b.DrawForm(group);
        _b.Restore();
    }

    // The work of making a picture: its pixels, and for a filtered or masked scope the effect itself, which the rasterizer pays for as
    // it draws. A scope is only worth a picture when both fit. Inline SVG is content rather than an effect.
    private bool PayForPicture(int from, string what, long pixels, out bool scoped)
    {
        DisplayItem head = _list[from];
        scoped = head.Kind is ItemKind.PushFilter or ItemKind.PushMask;
        if (head.Kind == ItemKind.SvgImage)
        {
            return true;
        }

        if (scoped)
        {
            long effect = head.Kind == ItemKind.PushFilter ? EffectBudget.FilterWeight(head) : 2 * EffectBudget.MaskLayer;
            if (!_s.Effects.CanAfford(pixels, EffectBudget.Island + effect))
            {
                _s.Effects.Report(_s.Diagnostics);
                return false;
            }
        }

        return _s.Effects.TryCharge(pixels, what is "blurred shadow" ? EffectBudget.Shadow : EffectBudget.Island, _s.Diagnostics);
    }

    // What a blurred box shadow's picture depends on, with positions relative to the picture's corner in 1/64 px so that the same shadow
    // at different places on the page compares equal.
    internal readonly record struct ShadowKey(
        long RectX, long RectY, long RectW, long RectH,
        long R0, long R1, long R2, long R3, long R4, long R5, long R6, long R7,
        long OffsetX, long OffsetY, long Spread, long Blur,
        long IslandW, long IslandH,
        int ColorR, int ColorG, int ColorB, int ColorA,
        int PixelWidth, int PixelHeight, long Scale, bool Inset)
    {
        private static long Snap(double v) => (long)Math.Round(v * 64.0);

        public static ShadowKey Of(in DisplayItem it, RectF island, int pw, int ph, double scale)
        {
            RectF r = it.Rect;
            CornerRadii c = it.Radii;
            PaintColor col = it.ShadowColor;
            return new ShadowKey(
                Snap(r.X - island.X), Snap(r.Y - island.Y), Snap(r.Width), Snap(r.Height),
                Snap(c.TopLeftX), Snap(c.TopLeftY), Snap(c.TopRightX), Snap(c.TopRightY), Snap(c.BottomRightX), Snap(c.BottomRightY), Snap(c.BottomLeftX), Snap(c.BottomLeftY),
                Snap(it.ShadowOffsetX), Snap(it.ShadowOffsetY), Snap(it.ShadowSpread), Snap(it.ShadowBlur),
                Snap(island.Width), Snap(island.Height),
                BitConverter.SingleToInt32Bits(col.R), BitConverter.SingleToInt32Bits(col.G), BitConverter.SingleToInt32Bits(col.B), BitConverter.SingleToInt32Bits(col.A),
                pw, ph, BitConverter.DoubleToInt64Bits(scale), it.ShadowInset);
        }
    }

    // The smallest device-pixel ratio the rasterizer takes.
    private const double MinPictureScale = 0.01;

    // Samples per standard deviation of a blurred shadow's picture: enough for a smooth ramp when the viewer enlarges it.
    private const double ShadowSamplesPerDeviation = 3;

    // §7.1 and §7.2: an outer shadow is clipped out of the border box, an inset one is clipped to it. The picture is soft and may be coarse, but
    // this edge is exact. Balanced by the Restore after the picture is drawn.
    private void ClipShadow(in DisplayItem it, RectF island)
    {
        _b.Save();
        if (!it.ShadowInset)
        {
            _b.Rectangle(island.X - 1, island.Y - 1, island.Width + 2, island.Height + 2);
            Geo.RoundedRect(_b, it.Rect.X, it.Rect.Y, it.Rect.Width, it.Rect.Height, it.Radii);
            _b.Clip(true);
        }
        else
        {
            Geo.RoundedRect(_b, it.Rect.X, it.Rect.Y, it.Rect.Width, it.Rect.Height, it.Radii);
            _b.Clip();
        }
    }

    // ------------------------------------------------------------------ groups, filters, masks

    private int PushGroup(in DisplayItem it, int index, float opacity, BlendMode blend)
    {
        int match = it.MatchIndex;
        if (opacity >= 0.9995f && blend == BlendMode.Normal)
        {
            Open(Closer.None);
            return index + 1;
        }

        int leaves = CountLeaves(index + 1, match, 2);
        if (leaves == 0)
        {
            return match + 1;
        }

        // One painted object: the group's opacity is the object's opacity, with no compositing layer (ISO 32000-2 11.4.7 note: for a
        // single object a group and constant alpha agree).
        if (leaves == 1 || _formDepth >= MaxFormDepth)
        {
            if (leaves > 1)
            {
                _s.Diagnostics.Add(DiagnosticKind.LimitExceeded, "opacity groups nest deeper than " + MaxFormDepth + "; the inner ones apply to each object instead of the group");
            }

            ref Scope s = ref Open(Closer.Alpha);
            s.PrevAlpha = _alpha;
            s.PrevBlend = _blend;
            _alpha *= opacity;
            if (blend != BlendMode.Normal)
            {
                _blend = blend;
            }

            return index + 1;
        }

        RectF bounds = LocalBoundsOf(index + 1, match - 1);
        if (bounds.IsEmpty)
        {
            return match + 1;
        }

        PdfFormContentBuilder fb = _s.Writer.BeginForm(new PdfRectangle(bounds.X, bounds.Y, bounds.Right, bounds.Bottom));
        fb.SetTransparencyGroup(true);
        var nested = new PageEmitter(_s, _list, _mark, fb, null, _formDepth + 1, _toPoints, _token);
        nested.EmitRange(index + 1, match);
        nested.Finish();
        PdfFormXObject form = fb.Commit();

        BeginLeaf(true, it.RootBounds);
        _b.Save();
        _b.SetOpacity(Math.Clamp(opacity * _alpha, 0, 1));
        if (blend != BlendMode.Normal)
        {
            PdfBlendMode m = Geo.Blend(blend, out bool exact);
            if (!exact && !_warnedBlend)
            {
                _warnedBlend = true;
                _s.Diagnostics.Add(DiagnosticKind.Unsupported, "blend mode " + blend + " has no operator in the PDF writer; drawn as normal");
            }

            _b.SetBlendMode(m);
        }

        _b.DrawForm(form);
        _b.Restore();
        return match + 1;
    }

    private int PushFilter(in DisplayItem it, int index)
    {
        int match = it.MatchIndex;
        if (it.PdfNative)
        {
            double opacity = 1;
            for (int k = 0; k < it.FilterOpCount; k++)
            {
                opacity *= Math.Clamp(it.GetFilterOp(k).A, 0f, 1f);
            }

            return PushGroup(in it, index, (float)opacity, BlendMode.Normal);
        }

        if (!Island(index, match, "filter") && !Hidden(in it))
        {
            Open(Closer.None);
            return index + 1;
        }

        return match + 1;
    }

    // filter: opacity(0) hides what it is on; that stays so when the chain is left out.
    private static bool Hidden(in DisplayItem it)
    {
        for (int k = 0; k < it.FilterOpCount; k++)
        {
            FilterOp op = it.GetFilterOp(k);
            if (op.Kind == FilterOpKind.Opacity && op.A < 0.5f)
            {
                return true;
            }
        }

        return false;
    }

    private int PushMask(in DisplayItem it, int index)
    {
        int match = it.MatchIndex;
        int j = index + 1;
        int layers = 0;
        bool native = true;
        MaskLayerMode mode = MaskLayerMode.Alpha;
        int firstLayer = j;
        while (j < match && _list[j].Kind == ItemKind.PushMaskLayer)
        {
            DisplayItem l = _list[j];
            if (layers == 0)
            {
                mode = l.MaskMode;
            }

            native &= l.MaskComposite == MaskCompositeOp.Add && l.MaskMode == mode;
            layers++;
            j = l.MatchIndex + 1;
        }

        if (layers == 0)
        {
            return match + 1; // Masking 1 §6: a mask with no layers hides its content
        }

        if (!native || _formDepth >= MaxFormDepth || !CanOpen())
        {
            if (!Island(index, match, "mask"))
            {
                Open(Closer.None);
                return j;
            }

            return match + 1;
        }

        RectF bounds = RectF.Empty;
        int k = firstLayer;
        for (int n = 0; n < layers; n++)
        {
            DisplayItem l = _list[k];
            bounds = RectF.Union(bounds, LocalBoundsOf(k + 1, l.MatchIndex - 1));
            k = l.MatchIndex + 1;
        }

        if (bounds.IsEmpty)
        {
            return match + 1;
        }

        PdfFormContentBuilder fb = _s.Writer.BeginForm(new PdfRectangle(bounds.X, bounds.Y, bounds.Right, bounds.Bottom));
        fb.SetTransparencyGroup(true);
        var nested = new PageEmitter(_s, _list, _mark, fb, null, _formDepth + 1, _toPoints, _token);
        k = firstLayer;
        for (int n = 0; n < layers; n++)
        {
            DisplayItem l = _list[k];
            for (int m = k; m <= l.MatchIndex; m++)
            {
                _mark[m] = true;
            }

            nested.EmitRange(k + 1, l.MatchIndex);
            k = l.MatchIndex + 1;
        }

        nested.Finish();
        PdfFormXObject maskForm = fb.Commit();

        CloseMc();
        _b.Save();
        _depth++;
        Open(Closer.MaskRestore);
        _b.SetSoftMask(maskForm, mode == MaskLayerMode.Alpha ? PdfSoftMaskKind.Alpha : PdfSoftMaskKind.Luminosity);
        return j;
    }
}
