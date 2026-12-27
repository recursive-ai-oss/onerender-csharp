using OneRender.Layout;
using OneRender.Painting;
using OneRender.Style;
using OneRender.Tree;
using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Mutation;

namespace OneRender.Interaction;

/// <summary>What clips an element: the region of the viewport its box can still show, once every clipping ancestor has been applied.</summary>
public readonly struct ElementClip
{
    internal ElementClip(bool hasBox, bool isEmpty, bool isClipped, Rect rect)
    {
        HasBox = hasBox;
        IsEmpty = isEmpty;
        IsClipped = isClipped;
        Rect = rect;
    }

    /// <summary>False when the element has no box (<c>display: none</c>, not attached, a node of another document); every other member is then empty.</summary>
    public bool HasBox { get; }

    /// <summary>True when nothing of the element's box can be shown: an ancestor clips all of it, or it lies wholly outside the viewport. Edge contact is not empty.</summary>
    public bool IsEmpty { get; }

    /// <summary>True when at least one ancestor clipped the box's bounds (the clip rectangle is then smaller than the viewport, or the box was cut).</summary>
    public bool IsClipped { get; }

    /// <summary>The element's border box clipped by its ancestors and the viewport, in viewport coordinates, CSS px. A zero-sized rectangle at the origin when <see cref="IsEmpty"/>.</summary>
    public Rect Rect { get; }
}

// One clip query for the page: the same chain of clipping ancestors feeds ComputeIntersection, so an observer and a script that asks
// "what part of this element can be seen" agree.
public sealed partial class LayoutQueries
{
    private const double Unbounded = 1e7;

    private PathBuffer? _clipPath;
    private PathBuffer? _clipScratch;

    /// <summary>
    /// The part of an element's border box that its clipping ancestors leave visible, in viewport coordinates (the "compute the intersection"
    /// steps of Intersection Observer §3.2.10, with the viewport as the root and no margins). Ancestors are followed along the containing
    /// block chain, so an absolutely positioned box is not cut by the overflow of an ancestor that is not its containing block, and the chain
    /// crosses shadow boundaries. Each ancestor clips by: <c>overflow</c> other than <c>visible</c> (the padding box less scrollbars, moved
    /// outward by <c>overflow-clip-margin</c> on <c>clip</c> axes; an axis that is <c>visible</c> is not clipped), <c>contain: paint</c> (the padding box),
    /// <c>clip-path</c> (the bounding box of its shape; the reference box for <c>url()</c>, and the control-point box for <c>path()</c> and
    /// <c>shape()</c>) and, on positioned boxes, <c>clip</c>. The element's own <c>clip-path</c> and <c>clip</c> are not applied. Allocates nothing once warm.
    /// </summary>
    /// <param name="element">The element.</param>
    /// <param name="clip">Receives the result; <see cref="ElementClip.HasBox"/> is false for an element without a box.</param>
    /// <returns>True when the element has a box.</returns>
    public bool GetClipRect(Node element, out ElementClip clip) => ClipOf(StyledOf(element), out clip);

    /// <summary><see cref="GetClipRect(Node, out ElementClip)"/> for a styled node.</summary>
    /// <param name="element">The styled node.</param>
    /// <param name="clip">Receives the result.</param>
    /// <returns>True when the node has a box.</returns>
    public bool GetClipRect(StyledNode element, out ElementClip clip)
    {
        Sync();
        return ClipOf(element, out clip);
    }

    /// <summary><see cref="GetClipRect(Node, out ElementClip)"/> for a node of a mutable document, after committing its pending edits.</summary>
    /// <param name="element">The element.</param>
    /// <param name="clip">Receives the result.</param>
    /// <returns>True when the element has a box.</returns>
    public bool GetClipRect(MutableNode element, out ElementClip clip)
    {
        if (!Resolve(element, out LayoutQueries q, out Node n))
        {
            clip = default;
            return false;
        }

        return q.ClipOf(q.StyledOf(n), out clip);
    }

    private bool ClipOf(StyledNode element, out ElementClip clip)
    {
        Fragment tf = element.IsNull ? default : FirstFragment(element);
        if (tf.IsNull)
        {
            clip = default;
            return false;
        }

        Rect rect = GetBoundingClientRect(element);
        Rect box = rect;
        bool empty = !ApplyClips(tf.Index, -1, default, ref rect, out _);
        if (!empty)
        {
            empty = !IntersectRects(rect, ViewportRect(), out rect);
        }

        clip = empty ? new ElementClip(true, true, true, default) : new ElementClip(true, false, !rect.Equals(box), rect);
        return true;
    }

    // The same for a whole page, for callers in the page; `rect` is in viewport coordinates.
    internal bool ApplyAncestorClips(int fragment, ref Rect rect) => ApplyClips(fragment, -1, default, ref rect, out _);

    // Narrows `rect` by every clipping ancestor of the fragment up to `stop` (an ancestor fragment, or -1 for the whole page). Returns false
    // when nothing is left. `reachedStop` says whether `stop` was met on the containing block chain.
    private bool ApplyClips(int fragment, int stop, in IntersectionMargin scrollMargin, ref Rect rect, out bool reachedStop)
    {
        bool empty = false;
        reachedStop = stop < 0;
        for (int c = _hits.ContainingOf(fragment); c >= 0; c = _hits.ContainingOf(c))
        {
            if (stop >= 0 && c == stop)
            {
                reachedStop = true;
                break;
            }

            if (empty)
            {
                continue;
            }

            if (AncestorClipOf(c, in scrollMargin, out Rect clip))
            {
                empty = !IntersectRects(rect, clip, out rect);
            }
        }

        // clip-path and clip cut everything painted inside the box, also what is positioned relative to something further out.
        for (int p = _fragments.ParentOf(fragment); p >= 0 && !empty; p = _fragments.ParentOf(p))
        {
            if (stop >= 0 && p == stop)
            {
                break;
            }

            if ((FragmentKind)_fragments.KindOf(p) == FragmentKind.Box && EffectClipOf(p, out Rect clip))
            {
                empty = !IntersectRects(rect, clip, out rect);
            }
        }

        return !empty;
    }

    // Clips already worked out, while a caller that changes nothing asks about many boxes. Such a caller asks without a scroll margin.
    private readonly Dictionary<int, (bool Has, Rect Clip)> _clips = [];
    private bool _remembering;

    internal void RememberClips(bool on)
    {
        _remembering = on;
        _clips.Clear();
    }

    private bool AncestorClipOf(int c, in IntersectionMargin scrollMargin, out Rect clip)
    {
        if (!_remembering)
        {
            return BoxClipOf(c, in scrollMargin, out clip);
        }

        if (!_clips.TryGetValue(c, out (bool Has, Rect Clip) known))
        {
            known.Has = BoxClipOf(c, in scrollMargin, out known.Clip);
            _clips.Add(c, known);
        }

        clip = known.Clip;
        return known.Has;
    }

    // Overflow 3 §3 and Containment 2 §3.3 (paint): what a box's content is cut to, in viewport coordinates.
    private bool BoxClipOf(int c, in IntersectionMargin scrollMargin, out Rect clip)
    {
        Fragment cf = _fragments.Make(c);
        ref readonly ComputedValues v = ref _boxes.Make(cf.Box.Index).Values;
        bool overflow = _hits.ClipsContent(c);
        if (!overflow && (v.Contain & ContainParts.Paint) == 0)
        {
            clip = default;
            return false;
        }

        Rect r = ScrollportLayoutOf(c);
        bool clipX = true, clipY = true;
        if (overflow)
        {
            clipX = v.OverflowX != OverflowKind.Visible || v.HasPaintContainment;
            clipY = v.OverflowY != OverflowKind.Visible || v.HasPaintContainment;
            bool marginX = v.ClipMarginAppliesX, marginY = v.ClipMarginAppliesY;
            if ((marginX || marginY) && (v.OverflowClipMarginPx != 0 || v.OverflowClipMarginBox != ClipMarginBoxKind.PaddingBox))
            {
                // Overflow 4 §3.2: the clip edge moves outward from the chosen box by the margin, on the axes that use overflow: clip.
                Rect abs = _hits.AbsoluteBox(c);
                Insets b = cf.Border, pad = cf.Padding;
                v.ClipMarginFor(v.OverflowX, out ClipMarginBoxKind bx, out double mx);
                v.ClipMarginFor(v.OverflowY, out ClipMarginBoxKind by, out double my);
                double x = r.X, y = r.Y, w = r.Width, h = r.Height;
                if (marginX)
                {
                    if (bx == ClipMarginBoxKind.BorderBox)
                    {
                        x = abs.X;
                        w = abs.Width;
                    }
                    else if (bx == ClipMarginBoxKind.ContentBox)
                    {
                        x += pad.Left;
                        w = Math.Max(0, w - pad.Horizontal);
                    }

                    x -= mx;
                    w += 2 * mx;
                }

                if (marginY)
                {
                    if (by == ClipMarginBoxKind.BorderBox)
                    {
                        y = abs.Y;
                        h = abs.Height;
                    }
                    else if (by == ClipMarginBoxKind.ContentBox)
                    {
                        y += pad.Top;
                        h = Math.Max(0, h - pad.Vertical);
                    }

                    y -= my;
                    h += 2 * my;
                }

                r = new Rect(x, y, w, h);
            }
        }

        if (!clipX)
        {
            r = new Rect(-Unbounded, r.Y, 2 * Unbounded, r.Height);
        }

        if (!clipY)
        {
            r = new Rect(r.X, -Unbounded, r.Width, 2 * Unbounded);
        }

        clip = _hits.ToViewport(cf, r);
        if (overflow && _hits.IsScrollContainer(c))
        {
            clip = scrollMargin.Expand(clip);
        }

        return true;
    }

    // Masking 1 §3 (clip-path) and Appendix A (clip): the bounding box of what the box's own effect leaves.
    private bool EffectClipOf(int p, out Rect clip)
    {
        Fragment pf = _fragments.Make(p);
        ref readonly ComputedValues v = ref _boxes.Make(pf.Box.Index).Values;
        bool hasPath = v.ClipPath.Kind != ClipPathKind.None;
        bool hasClip = v.ClipRect is not null && v.Position is PositionKind.Absolute or PositionKind.Fixed;
        if (!hasPath && !hasClip)
        {
            clip = default;
            return false;
        }

        Rect abs = _hits.AbsoluteBox(p);
        Rect layout = new(-Unbounded, -Unbounded, 2 * Unbounded, 2 * Unbounded);
        if (hasClip)
        {
            ClipRectSpec c = v.ClipRect!;
            double w = abs.Width, h = abs.Height;
            double t = c.Top.IsAuto ? 0 : c.Top.ResolveOr(0, 0), l = c.Left.IsAuto ? 0 : c.Left.ResolveOr(0, 0);
            double r = c.Right.IsAuto ? w : c.Right.ResolveOr(0, 0), b = c.Bottom.IsAuto ? h : c.Bottom.ResolveOr(0, 0);
            layout = new Rect(abs.X + l, abs.Y + t, Math.Max(r, l) - l, Math.Max(b, t) - t);
        }

        if (hasPath && ClipPathBounds(pf, in v, abs, out Rect shape))
        {
            if (!IntersectRects(layout, shape, out layout))
            {
                layout = new Rect(abs.X, abs.Y, 0, 0);
            }
        }

        clip = _hits.ToViewport(pf, layout);
        return true;
    }

    // The bounding box of a clip-path shape in layout space. Circles, ellipses, insets and polygons are exact; path() and shape() give the
    // box of their control points (never smaller than the shape); url() and a rounded polygon's arcs give the reference box.
    private bool ClipPathBounds(Fragment f, in ComputedValues v, Rect border, out Rect bounds)
    {
        ClipPathSpec cp = v.ClipPath;
        Rect r = border;
        switch (cp.Box)
        {
            case GeometryBox.PaddingBox:
                r = Shrink(border, f.Border);
                break;
            case GeometryBox.ContentBox:
            case GeometryBox.FillBox:
                r = Shrink(Shrink(border, f.Border), f.Padding);
                break;
        }

        if (cp.Kind != ClipPathKind.Shape)
        {
            bounds = r;
            return true;
        }

        double w = r.Width, h = r.Height;
        switch (cp.Shape)
        {
            case ShapeKind.Inset:
            {
                double t = cp.Lengths[0].ResolveOr(h, 0), rt = cp.Lengths[1].ResolveOr(w, 0), b = cp.Lengths[2].ResolveOr(h, 0), l = cp.Lengths[3].ResolveOr(w, 0);
                if (l + rt > w && l + rt > 0)
                {
                    double k = w / (l + rt);
                    l *= k;
                    rt *= k;
                }

                if (t + b > h && t + b > 0)
                {
                    double k = h / (t + b);
                    t *= k;
                    b *= k;
                }

                bounds = new Rect(r.X + l, r.Y + t, Math.Max(0, w - l - rt), Math.Max(0, h - t - b));
                return true;
            }

            case ShapeKind.Rect:
            {
                double t = cp.Lengths[0].IsAuto ? 0 : cp.Lengths[0].ResolveOr(h, 0), l = cp.Lengths[3].IsAuto ? 0 : cp.Lengths[3].ResolveOr(w, 0);
                double rt = cp.Lengths[1].IsAuto ? w : cp.Lengths[1].ResolveOr(w, 0), b = cp.Lengths[2].IsAuto ? h : cp.Lengths[2].ResolveOr(h, 0);
                rt = Math.Max(rt, l);
                b = Math.Max(b, t);
                bounds = new Rect(r.X + l, r.Y + t, rt - l, b - t);
                return true;
            }

            case ShapeKind.Xywh:
                bounds = new Rect(r.X + cp.Lengths[0].ResolveOr(w, 0), r.Y + cp.Lengths[1].ResolveOr(h, 0), Math.Max(0, cp.Lengths[2].ResolveOr(w, 0)), Math.Max(0, cp.Lengths[3].ResolveOr(h, 0)));
                return true;
            case ShapeKind.Circle:
            case ShapeKind.Ellipse:
            {
                double cx = r.X + cp.Center.X.Resolve(w), cy = r.Y + cp.Center.Y.Resolve(h);
                double dl = cx - r.X, dr = r.Right - cx, dt = cy - r.Y, db = r.Bottom - cy;
                double rx, ry;
                if (cp.Shape == ShapeKind.Circle)
                {
                    rx = ry = cp.RadiusKeyX == 0
                        ? cp.Lengths[0].ResolveOr(Math.Sqrt((w * w) + (h * h)) / Math.Sqrt(2), 0)
                        : Painter.RadialKeyword(cp.RadiusKeyX, dl, dr, dt, db, 2);
                }
                else
                {
                    rx = cp.RadiusKeyX == 0 ? cp.Lengths[0].ResolveOr(w, 0) : Painter.RadialKeyword(cp.RadiusKeyX, dl, dr, dt, db, 0);
                    ry = cp.RadiusKeyY == 0 ? cp.Lengths[1].ResolveOr(h, 0) : Painter.RadialKeyword(cp.RadiusKeyY, dl, dr, dt, db, 1);
                }

                rx = Math.Max(0, rx);
                ry = Math.Max(0, ry);
                bounds = new Rect(cx - rx, cy - ry, 2 * rx, 2 * ry);
                return true;
            }

            case ShapeKind.Polygon:
            {
                int n = cp.Points.Length / 2;
                if (n == 0 || cp.PolygonRound > 0)
                {
                    bounds = r;
                    return true;
                }

                double x0 = double.PositiveInfinity, y0 = double.PositiveInfinity, x1 = double.NegativeInfinity, y1 = double.NegativeInfinity;
                for (int i = 0; i < n; i++)
                {
                    double x = r.X + cp.Points[i * 2].ResolveOr(w, 0), y = r.Y + cp.Points[(i * 2) + 1].ResolveOr(h, 0);
                    x0 = Math.Min(x0, x);
                    y0 = Math.Min(y0, y);
                    x1 = Math.Max(x1, x);
                    y1 = Math.Max(y1, y);
                }

                bounds = new Rect(x0, y0, x1 - x0, y1 - y0);
                return true;
            }

            default:
            {
                _clipPath ??= new PathBuffer();
                _clipScratch ??= new PathBuffer();
                _clipPath.Clear();
                bool ok;
                if (cp.Shape == ShapeKind.ShapeFunction)
                {
                    Painter.BuildShapeFunction(cp, new RectF((float)r.X, (float)r.Y, (float)r.Width, (float)r.Height), _clipScratch, _clipPath);
                    ok = true;
                }
                else
                {
                    ok = cp.UsedPathData is not null && PathDataParser.Parse(cp.UsedPathData, _clipPath, (float)r.X, (float)r.Y, out _);
                }

                ReadOnlySpan<float> co = _clipPath.Coords;
                if (!ok || co.Length < 2)
                {
                    bounds = r;
                    return true;
                }

                float minX = co[0], maxX = co[0], minY = co[1], maxY = co[1];
                for (int i = 2; i + 1 < co.Length; i += 2)
                {
                    minX = Math.Min(minX, co[i]);
                    maxX = Math.Max(maxX, co[i]);
                    minY = Math.Min(minY, co[i + 1]);
                    maxY = Math.Max(maxY, co[i + 1]);
                }

                bounds = new Rect(minX, minY, maxX - minX, maxY - minY);
                return true;
            }
        }
    }

    private static Rect Shrink(Rect r, Insets i) =>
        new(r.X + i.Left, r.Y + i.Top, Math.Max(0, r.Width - i.Horizontal), Math.Max(0, r.Height - i.Vertical));
}
