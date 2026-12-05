using OneRender.Layout;
using OneRender.Tree;
using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Mutation;

namespace OneRender.Interaction;

// Geometry for ResizeObserver and IntersectionObserver. The observer objects, their callbacks, depth ordering and the event loop belong to the
// script runtime; this part answers "what are the sizes and the intersection now", from the current layout, after committing pending edits.
public sealed partial class LayoutQueries
{
    private double DevicePixelRatioNow => _html?.Options.DevicePixelRatio ?? _live!.DevicePixelRatio;

    // ------------------------------------------------------------------ Resize Observer

    /// <summary>
    /// The observed sizes of an element (Resize Observer §3.4.8): content box, border box and device-pixel content box, and the DOM content rect's
    /// origin. Read after layout; it does not change anything and allocates nothing.
    /// </summary>
    /// <param name="target">The element.</param>
    /// <param name="result">Receives the sizes; all zero when there is no box.</param>
    /// <returns>True when the element has a box with a size. False gives the size 0 by 0 that the specification gives such an element.</returns>
    public bool GetResizeObservation(Node target, out ResizeObservation result) => Observe(StyledOf(target), out result);

    /// <summary><see cref="GetResizeObservation(Node, out ResizeObservation)"/> for a styled node.</summary>
    /// <param name="target">The styled element.</param>
    /// <param name="result">Receives the sizes.</param>
    /// <returns>True when the element has a box with a size.</returns>
    public bool GetResizeObservation(StyledNode target, out ResizeObservation result)
    {
        Sync();
        return Observe(target, out result);
    }

    /// <summary><see cref="GetResizeObservation(Node, out ResizeObservation)"/> for a node of a mutable document, after committing its pending edits. Elements inside closed shadow roots work like any other.</summary>
    /// <param name="target">The element.</param>
    /// <param name="result">Receives the sizes.</param>
    /// <returns>True when the element has a box with a size.</returns>
    public bool GetResizeObservation(MutableNode target, out ResizeObservation result)
    {
        if (!Resolve(target, out LayoutQueries q, out Node n))
        {
            result = default;
            return false;
        }

        return q.GetResizeObservation(n, out result);
    }

    /// <summary>
    /// "Gather active resize observations" for one observer's targets: reads each target's size after one flush and reports which observed boxes
    /// differ from the last size the observer reported. The caller keeps the last reported sizes, starting from
    /// <see cref="ObservedSize.NeverReported"/>, and stores <c>current[i].Of(boxes[i])</c> when it delivers the entry. Allocates nothing.
    /// </summary>
    /// <param name="targets">The observed elements.</param>
    /// <param name="boxes">The observed box of each target; same length as <paramref name="targets"/>.</param>
    /// <param name="lastReported">The last reported size of each target; same length.</param>
    /// <param name="current">Receives the current sizes of every target; at least as long as <paramref name="targets"/>.</param>
    /// <param name="active">Receives the indices of the targets whose observed size changed, in order; at least as long as <paramref name="targets"/>.</param>
    /// <returns>How many indices were written to <paramref name="active"/>.</returns>
    /// <exception cref="ArgumentException">A span is shorter than <paramref name="targets"/>.</exception>
    public int GatherResizeObservations(ReadOnlySpan<MutableNode> targets, ReadOnlySpan<ResizeObserverBox> boxes, ReadOnlySpan<ObservedSize> lastReported, Span<ResizeObservation> current, Span<int> active)
    {
        if (boxes.Length < targets.Length || lastReported.Length < targets.Length || current.Length < targets.Length || active.Length < targets.Length)
        {
            throw new ArgumentException("Every span must be at least as long as the targets.");
        }

        int count = 0;
        for (int i = 0; i < targets.Length; i++)
        {
            GetResizeObservation(targets[i], out current[i]);
            if (current[i].IsActive(boxes[i], lastReported[i]))
            {
                active[count++] = i;
            }
        }

        return count;
    }

    private bool Observe(StyledNode s, out ResizeObservation result)
    {
        result = default;
        if (s.IsNull || !HasClientBox(s, out Fragment f))
        {
            return false;
        }

        Box box = f.Box;
        Insets b = f.Border, p = f.Padding;
        double gl = 0, gr = 0, gb = 0;
        if (ScrollbarBits.Applies(in box.Values))
        {
            ScrollbarBits.PhysicalGuttersOf(_boxes, box.Index, in box.Values, out gl, out gr, out gb);
        }

        Rect bb = f.BorderBox;
        double cw = Math.Max(0, bb.Width - b.Horizontal - p.Horizontal - gl - gr);
        double ch = Math.Max(0, bb.Height - b.Vertical - p.Vertical - gb);
        Rect abs = _hits.AbsoluteBox(f.Index);
        double dpr = DevicePixelRatioNow;
        double x0 = abs.X + b.Left + p.Left + gl, y0 = abs.Y + b.Top + p.Top;
        double dw = Math.Round((x0 + cw) * dpr, MidpointRounding.AwayFromZero) - Math.Round(x0 * dpr, MidpointRounding.AwayFromZero);
        double dh = Math.Round((y0 + ch) * dpr, MidpointRounding.AwayFromZero) - Math.Round(y0 * dpr, MidpointRounding.AwayFromZero);
        result = new ResizeObservation(new ObservedSize(cw, ch), new ObservedSize(bb.Width, bb.Height), new ObservedSize(dw, dh), p.Left, p.Top);
        return true;
    }

    // ------------------------------------------------------------------ Intersection Observer

    /// <summary>
    /// The intersection of a target with a root (Intersection Observer §3.2.7 and §3.2.10): the target's bounding box, clipped by each
    /// ancestor in the containing block chain that clips its content (a scroll container's scrollport, grown by <paramref name="scrollMargin"/>), then by
    /// the root intersection rectangle grown by <paramref name="rootMargin"/>. The chain follows containing blocks, so it crosses shadow
    /// boundaries and positioned boxes the way the specification says. Allocates nothing.
    /// </summary>
    /// <param name="target">The observed element.</param>
    /// <param name="root">The root element, or the null node for the implicit root, the viewport.</param>
    /// <param name="rootMargin">The observer's <c>rootMargin</c>.</param>
    /// <param name="scrollMargin">The observer's <c>scrollMargin</c>.</param>
    /// <param name="result">Receives the values of the entry.</param>
    /// <returns>True when the target intersects the root (<see cref="IntersectionResult.IsIntersecting"/>).</returns>
    public bool ComputeIntersection(Node target, Node root, in IntersectionMargin rootMargin, in IntersectionMargin scrollMargin, out IntersectionResult result)
    {
        StyledNode t = StyledOf(target);
        StyledNode r = root.IsNull ? default : StyledOf(root);
        return Intersect(t, !root.IsNull, r, in rootMargin, in scrollMargin, out result);
    }

    /// <summary><see cref="ComputeIntersection(Node, Node, in IntersectionMargin, in IntersectionMargin, out IntersectionResult)"/> for styled nodes.</summary>
    /// <param name="target">The observed element.</param>
    /// <param name="root">The root element, or the null node for the viewport.</param>
    /// <param name="rootMargin">The observer's <c>rootMargin</c>.</param>
    /// <param name="scrollMargin">The observer's <c>scrollMargin</c>.</param>
    /// <param name="result">Receives the values of the entry.</param>
    /// <returns>True when the target intersects the root.</returns>
    public bool ComputeIntersection(StyledNode target, StyledNode root, in IntersectionMargin rootMargin, in IntersectionMargin scrollMargin, out IntersectionResult result)
    {
        Sync();
        return Intersect(target, !root.IsNull, root, in rootMargin, in scrollMargin, out result);
    }

    /// <summary>
    /// <see cref="ComputeIntersection(Node, Node, in IntersectionMargin, in IntersectionMargin, out IntersectionResult)"/> for nodes of a mutable
    /// document, after committing its pending edits. A root that is not attached has no box, so nothing intersects it.
    /// </summary>
    /// <param name="target">The observed element.</param>
    /// <param name="root">The root element, or the null node for the viewport.</param>
    /// <param name="rootMargin">The observer's <c>rootMargin</c>.</param>
    /// <param name="scrollMargin">The observer's <c>scrollMargin</c>.</param>
    /// <param name="result">Receives the values of the entry.</param>
    /// <returns>True when the target intersects the root.</returns>
    public bool ComputeIntersection(MutableNode target, MutableNode root, in IntersectionMargin rootMargin, in IntersectionMargin scrollMargin, out IntersectionResult result)
    {
        if (!Resolve(target, out LayoutQueries q, out Node t))
        {
            result = default;
            return false;
        }

        Node r = default;
        if (!root.IsNull && (_owner is null || !_owner.TryNodeOf(root, out r)))
        {
            r = default;
        }

        // A root that was given but is not attached or not of this document still means "an element root": it has no box.
        StyledNode rs = r.IsNull ? default : q.StyledOf(r);
        return q.Intersect(q.StyledOf(t), !root.IsNull, rs, in rootMargin, in scrollMargin, out result);
    }

    private bool Intersect(StyledNode target, bool hasRoot, StyledNode root, in IntersectionMargin rootMargin, in IntersectionMargin scrollMargin, out IntersectionResult result)
    {
        Rect rootBounds = default;
        int rootFragment = -1;
        bool rootHasBox = true;
        if (!hasRoot)
        {
            rootBounds = rootMargin.Expand(ViewportRect());
        }
        else
        {
            Fragment rf = root.IsNull ? default : FirstFragment(root);
            if (rf.IsNull)
            {
                rootHasBox = false;
            }
            else
            {
                rootFragment = rf.Index;
                // The root intersection rectangle: the padding area of a root that clips, else its bounding box.
                rootBounds = _hits.ClipsContent(rootFragment) ? ScrollportOf(rootFragment) : GetBoundingClientRect(root);
                rootBounds = rootMargin.Expand(rootBounds);
                if (_hits.IsScrollContainer(rootFragment))
                {
                    rootBounds = scrollMargin.Expand(rootBounds);
                }
            }
        }

        Fragment tf = target.IsNull ? default : FirstFragment(target);
        if (tf.IsNull || !rootHasBox)
        {
            result = new IntersectionResult(default, rootBounds, default, false, 0);
            return false;
        }

        Rect targetRect = GetBoundingClientRect(target);
        Rect rect = targetRect;
        bool empty = false;
        bool reachedRoot = !hasRoot;
        for (int c = _hits.ContainingOf(tf.Index); c >= 0; c = _hits.ContainingOf(c))
        {
            if (hasRoot && c == rootFragment)
            {
                reachedRoot = true;
                break;
            }

            if (empty || !_hits.ClipsContent(c))
            {
                continue;
            }

            Rect clip = ScrollportOf(c);
            if (_hits.IsScrollContainer(c))
            {
                clip = scrollMargin.Expand(clip);
            }

            empty = !IntersectRects(rect, clip, out rect);
        }

        if (!reachedRoot)
        {
            // Step 8 of the update: the target is not a descendant of the root in the containing block chain.
            result = new IntersectionResult(default, rootBounds, default, false, 0);
            return false;
        }

        if (!empty)
        {
            empty = !IntersectRects(rect, rootBounds, out rect);
        }

        if (empty)
        {
            result = new IntersectionResult(targetRect, rootBounds, default, false, 0);
            return false;
        }

        double targetArea = targetRect.Width * targetRect.Height;
        double ratio = targetArea > 0 ? Math.Clamp(rect.Width * rect.Height / targetArea, 0, 1) : 1;
        result = new IntersectionResult(targetRect, rootBounds, rect, true, ratio);
        return true;
    }

    // The intersection of two rectangles; touching edges still intersect, with zero area (Intersection Observer §3.2.10).
    private static bool IntersectRects(Rect a, Rect b, out Rect result)
    {
        double x1 = Math.Max(a.X, b.X), y1 = Math.Max(a.Y, b.Y);
        double x2 = Math.Min(a.Right, b.Right), y2 = Math.Min(a.Bottom, b.Bottom);
        if (x1 > x2 || y1 > y2)
        {
            result = default;
            return false;
        }

        result = new Rect(x1, y1, x2 - x1, y2 - y1);
        return true;
    }

    // The viewport less the classic scrollbars: the size of the document's viewport the root intersection rectangle takes.
    internal Rect ViewportRect()
    {
        byte bars = _boxes.ViewportBars;
        double t = bars == 0 ? 0 : ScrollbarBits.Thickness(in _boxes.Root.Values);
        return new Rect(0, 0, Math.Max(0, ViewportWidth - ((bars & ScrollbarBits.Vertical) != 0 ? t : 0)), Math.Max(0, ViewportHeight - ((bars & ScrollbarBits.Horizontal) != 0 ? t : 0)));
    }

    // The scrollport of a clipping box in viewport coordinates: its padding box without the scrollbars' gutters.
    internal Rect ScrollportOf(int fragment)
    {
        Fragment sf = _fragments.Make(fragment);
        return _hits.ToViewport(sf, ScrollportLayoutOf(fragment));
    }

    // The same rectangle in layout space (no scrolling or transforms applied).
    internal Rect ScrollportLayoutOf(int fragment)
    {
        Fragment sf = _fragments.Make(fragment);
        Rect abs = _hits.AbsoluteBox(fragment);
        Insets b = sf.Border;
        Box box = _boxes.Make(sf.Box.Index);
        double gl = 0, gr = 0, gb = 0;
        if (ScrollbarBits.Applies(in box.Values))
        {
            ScrollbarBits.PhysicalGuttersOf(_boxes, box.Index, in box.Values, out gl, out gr, out gb);
        }

        return new Rect(abs.X + b.Left + gl, abs.Y + b.Top, Math.Max(0, abs.Width - b.Horizontal - gl - gr), Math.Max(0, abs.Height - b.Vertical - gb));
    }
}
