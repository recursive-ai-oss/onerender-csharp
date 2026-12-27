using OneRender.Layout;
using OneRender.Style;
using OneRender.Tree;
using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Mutation;

namespace OneRender.Interaction;

// The scrolling APIs of CSSOM View §7 and §8 for a script runtime: scroll/scrollTo/scrollBy with options, scrollIntoView with alignment, smooth
// scrolling on the host's clock, scroll snapping of programmatic scrolls (CSS Scroll Snap 1 §6) and scrollingElement.
public sealed partial class InteractivePage
{
    private struct SmoothScroll
    {
        public bool Viewport;
        public Node Target;
        public double FromX, FromY, ToX, ToY, Start, Duration;
    }

    private SmoothScroll[] _smooth = new SmoothScroll[4];
    private int _smoothCount;

    /// <summary>True while a smooth scroll started by a script is still moving; the host keeps calling <see cref="Advance"/> every frame.</summary>
    public bool IsScrollAnimating => _smoothCount > 0;

    // ------------------------------------------------------------------ scrollingElement

    /// <summary>
    /// <c>document.scrollingElement</c> (CSSOM View §6): the root element in standards mode; in quirks mode the <c>body</c> when it is not itself a
    /// scroll container, otherwise the null node.
    /// </summary>
    public Node ScrollingElement
    {
        get
        {
            FlushPending();
            Node root = _page.Document.DocumentElement;
            if (_page.Document.Mode != QuirksMode.Quirks)
            {
                return root;
            }

            for (Node c = root.IsNull ? default : root.FirstChild; !c.IsNull; c = c.NextSibling)
            {
                if (FocusRules.IsHtml(c, "body"))
                {
                    // CSSOM View: a body that is potentially scrollable (it kept its own overflow) is not the scrolling element.
                    int f = FragmentIndexOf(c);
                    return f >= 0 && _hits.IsScrollContainer(f) ? default : c;
                }
            }

            return default;
        }
    }

    /// <summary><see cref="ScrollingElement"/> as a node of the mutable document; the null node when the page follows none.</summary>
    public MutableNode ScrollingMutableElement
    {
        get
        {
            Node n = ScrollingElement;
            return n.IsNull || _mutable is null ? default : _snap!.ToMutable(n);
        }
    }

    // ------------------------------------------------------------------ scroll, scrollTo, scrollBy

    /// <summary><c>window.scroll(options)</c> / <c>scrollTo</c>: scrolls the viewport to an offset (CSSOM View §7).</summary>
    /// <param name="options">The position: an axis left null stays where it is. Behavior <see cref="ScrollBehavior.Auto"/> follows the root element's <c>scroll-behavior</c>.</param>
    /// <returns>True when the position changed or a smooth scroll started.</returns>
    public bool ScrollViewport(in ScrollToOptions options) => ScrollCore(default, viewportOnly: true, in options, relative: false);

    /// <summary><c>window.scrollBy(options)</c>: scrolls the viewport by an amount; see <see cref="ScrollViewport"/>.</summary>
    /// <param name="options">The amounts.</param>
    /// <returns>True when the position changed or a smooth scroll started.</returns>
    public bool ScrollViewportBy(in ScrollToOptions options) => ScrollCore(default, viewportOnly: true, in options, relative: true);

    /// <summary>
    /// <c>element.scroll(options)</c> / <c>scrollTo</c> (CSSOM View §7): scrolls a scroll container to an offset, clamped to its scrolling area and
    /// then snapped by its <c>scroll-snap-type</c>. The root element scrolls the viewport in standards mode; so does the <c>body</c> in quirks mode
    /// when it is not a scroll container. Fires <c>scroll</c> for each change and <c>scrollend</c> when the scroll is over.
    /// </summary>
    /// <param name="element">The element.</param>
    /// <param name="options">The position.</param>
    /// <returns>True when the position changed or a smooth scroll started; false for an element that is not a scroll container or has no box.</returns>
    public bool ScrollTo(Node element, in ScrollToOptions options) => ScrollCore(element, viewportOnly: false, in options, relative: false);

    /// <summary><c>element.scrollBy(options)</c>: scrolls a scroll container by an amount; see <see cref="ScrollTo(Node, in ScrollToOptions)"/>.</summary>
    /// <param name="element">The element.</param>
    /// <param name="options">The amounts.</param>
    /// <returns>True when the position changed or a smooth scroll started.</returns>
    public bool ScrollBy(Node element, in ScrollToOptions options) => ScrollCore(element, viewportOnly: false, in options, relative: true);

    /// <summary><see cref="ScrollTo(Node, in ScrollToOptions)"/> for a node of the mutable document; pending edits are shown first.</summary>
    /// <param name="element">The element.</param>
    /// <param name="options">The position.</param>
    /// <returns>True when the position changed or a smooth scroll started.</returns>
    /// <exception cref="InvalidOperationException">The page follows no mutable document.</exception>
    public bool ScrollTo(MutableNode element, in ScrollToOptions options) => ScrollCore(NodeOf(element), viewportOnly: false, in options, relative: false);

    /// <summary><see cref="ScrollBy(Node, in ScrollToOptions)"/> for a node of the mutable document.</summary>
    /// <param name="element">The element.</param>
    /// <param name="options">The amounts.</param>
    /// <returns>True when the position changed or a smooth scroll started.</returns>
    /// <exception cref="InvalidOperationException">The page follows no mutable document.</exception>
    public bool ScrollBy(MutableNode element, in ScrollToOptions options) => ScrollCore(NodeOf(element), viewportOnly: false, in options, relative: true);

    private bool ScrollCore(Node element, bool viewportOnly, in ScrollToOptions options, bool relative)
    {
        bool moved = ScrollCoreBody(element, viewportOnly, in options, relative);
        SyncScrollControls();
        return moved;
    }

    private bool ScrollCoreBody(Node element, bool viewportOnly, in ScrollToOptions options, bool relative)
    {
        FlushPending();
        bool viewport = viewportOnly;
        int fragment = -1;
        if (!viewportOnly && !ScrollTarget(element, out viewport, out fragment))
        {
            return false;
        }

        BoxScrollState(viewport, fragment, out double ox, out double oy, out _);
        // CSSOM View §7: a missing option leaves the axis; NaN and infinities are 0 (WebIDL unrestricted double normalised by the algorithm).
        bool useX = options.Left.HasValue, useY = options.Top.HasValue;
        double x = useX ? Finite(options.Left!.Value) : 0, y = useY ? Finite(options.Top!.Value) : 0;
        if (!viewport)
        {
            // CSS Viewport 1 §4.1: the offsets script passes and reads are unscaled; the box scrolls in its own scaled lengths.
            double zoom = ScrollBoxValues(viewport, fragment).Zoom;
            x *= zoom;
            y *= zoom;
        }

        if (relative)
        {
            x += ox;
            y += oy;
            useX |= x != ox;
            useY |= y != oy;
        }

        // CSS Scroll Snap 1 §6.1: scrollBy has an intended direction as well as an intended end position; scrollTo only the end position.
        return ScrollBoxTo(viewport, fragment, x, y, useX, useY, options.Behavior, snap: true, out _, out _, directional: relative);
    }

    private static double Finite(double v) => double.IsFinite(v) ? v : 0;

    // The scrolling box element.scroll() acts on (CSSOM View §7, "scroll an element").
    private bool ScrollTarget(Node element, out bool viewport, out int fragment)
    {
        viewport = false;
        fragment = -1;
        if (element.IsNull || !ReferenceEquals(element.Document, _page.Document))
        {
            return false;
        }

        bool quirks = _page.Document.Mode == QuirksMode.Quirks;
        if (element.Equals(_page.Document.DocumentElement))
        {
            viewport = !quirks;
            return viewport;
        }

        int f = FragmentIndexOf(element);
        if (f < 0)
        {
            return false;
        }

        if (!_hits.IsScrollContainer(f))
        {
            viewport = quirks && FocusRules.IsHtml(element, "body");
            return viewport;
        }

        fragment = f;
        return true;
    }

    private void BoxScrollState(bool viewport, int fragment, out double x, out double y, out ScrollRange range)
    {
        if (viewport)
        {
            range = _hits.ViewportRange;
            ViewportOffset(out x, out y);
            return;
        }

        range = _hits.RangeOf(fragment);
        Box box = _page.Boxes.Make(_page.Fragments.Make(fragment).Box.Index);
        (x, y) = _page.Scroll.GetOffset(_page.Fragments, box);
    }

    private ref readonly ComputedValues ScrollBoxValues(bool viewport, int fragment) =>
        ref viewport ? ref _page.Boxes.Root.Values : ref _page.Boxes.Make(_page.Fragments.Make(fragment).Box.Index).Values;

    // Moves one scrolling box to (x, y): clamp, snap, then jump or start a smooth scroll. destX and destY are where the box ends up.
    private bool ScrollBoxTo(bool viewport, int fragment, double x, double y, bool useX, bool useY, ScrollBehavior behavior, bool snap, out double destX, out double destY, bool directional = false)
    {
        BoxScrollState(viewport, fragment, out double ox, out double oy, out ScrollRange r);
        double tx = useX ? r.ClampX(x) : ox, ty = useY ? r.ClampY(y) : oy;
        if (snap)
        {
            SnapDestination(viewport, fragment, in r, useX, useY, ref tx, ref ty, directional, ox, oy, stops: directional);
        }

        destX = tx;
        destY = ty;
        bool smooth = behavior == ScrollBehavior.Smooth || (behavior == ScrollBehavior.Auto && ScrollBoxValues(viewport, fragment).ScrollBehavior == ScrollBehaviorKind.Smooth);
        Node node = viewport ? default : NodeOfFragment(fragment);
        if (!smooth)
        {
            return viewport ? ScrollViewportTo(tx, ty) : SetContainerScroll(fragment, SnapScroll(tx), SnapScroll(ty));
        }

        // A smooth scroll to where the box already is does nothing, and ends one that was moving (CSSOM View §7: "abort any ongoing smooth scroll").
        CancelSmooth(viewport, node);
        if (tx == ox && ty == oy)
        {
            return false;
        }

        StartSmooth(viewport, node, ox, oy, tx, ty);
        return true;
    }

    // ------------------------------------------------------------------ scrollIntoView

    /// <summary>
    /// <c>element.scrollIntoView(options)</c> (CSSOM View §7): scrolls every scrolling box between the element and the viewport so that the element
    /// is aligned as <see cref="ScrollIntoViewOptions.Block"/> and <see cref="ScrollIntoViewOptions.Inline"/> say. The element's
    /// <c>scroll-margin</c> grows the box that is aligned and each container's <c>scroll-padding</c> shrinks the scrollport (CSS Scroll Snap 1 §3),
    /// the result is clamped and snapped, and each box's <see cref="ScrollBehavior.Auto"/> follows its own <c>scroll-behavior</c>. Positions of the
    /// outer boxes are computed for where the inner ones end up, so smooth and instant scrolls give the same final positions.
    /// </summary>
    /// <param name="element">The element.</param>
    /// <param name="options">Alignment and behavior.</param>
    /// <returns>True when any position changed or a smooth scroll started.</returns>
    public bool ScrollIntoView(Node element, in ScrollIntoViewOptions options)
    {
        bool moved = ScrollIntoViewCore(element, in options);
        SyncScrollControls();
        return moved;
    }

    private bool ScrollIntoViewCore(Node element, in ScrollIntoViewOptions options)
    {
        FlushPending();
        if (element.IsNull || !ReferenceEquals(element.Document, _page.Document))
        {
            return false;
        }

        int f = ScrollFragmentOf(element);
        if (f < 0)
        {
            return false;
        }

        ScrollLogicalPosition block = options.Block ?? ScrollLogicalPosition.Start;
        ScrollLogicalPosition inline = options.Inline ?? ScrollLogicalPosition.Nearest;
        Rect target = ScrollRectOf(element);
        double mL, mT, mR, mB;
        {
            ref readonly ComputedValues ev = ref ScrollMarginsOf(element, f);
            mL = ev.ScrollMarginLeft;
            mT = ev.ScrollMarginTop;
            mR = ev.ScrollMarginRight;
            mB = ev.ScrollMarginBottom;
            target = new Rect(target.X - mL, target.Y - mT, target.Width + mL + mR, target.Height + mT + mB);
        }

        // A box that sticky positioning holds away from its laid-out place is already where the scroll container wants it: its scroll-padding
        // is not asked to move it again (CSS Position 3 section 3.4.1).
        _hits.StickyShiftOf(f, out double stuckX, out double stuckY);
        bool any = false;
        bool done = false;
        for (int s = _hits.ContainingOf(f); s >= 0 && !done; s = _hits.ContainingOf(s))
        {
            if (!_hits.IsScrollContainer(s) || !_hits.RangeOf(s).CanScroll)
            {
                continue;
            }

            any |= AlignInBox(viewport: false, s, ref target, block, inline, in options, stuckX != 0, stuckY != 0);
            NoteScrollTarget(NodeOfFragment(s), element);
            // What an outer box has to show is the part of the element the scroller can show, with the element's scroll-margin around that
            // part (CSS Scroll Snap 1 §3.1): an element hanging out of the scrollport's start edge is aligned from that edge, not from where it ends.
            target = ClipToScrollport(target, _queries.ScrollportOf(s), mL, mT, mR, mB);
            done = options.Container == ScrollIntoViewContainer.Nearest;
        }

        // Scrolling the viewport cannot move what a fixed box holds (CSSOM View, "scroll a target into view").
        if (!done && _hits.ViewportRange.CanScroll && _hits.ViewportScrollMoves(f))
        {
            any |= AlignInBox(viewport: true, -1, ref target, block, inline, in options, stuckX != 0, stuckY != 0);
            NoteScrollTarget(_page.Document.DocumentElement, element);
        }

        return any;
    }

    /// <summary>
    /// Scrolls to the element a URL fragment names (HTML Standard §7.4.6): block start and inline nearest, except on an axis where the element sets
    /// <c>scroll-snap-align</c>, which says where on that axis it wants to rest (CSS Scroll Snap 1 §6.2), even when the container's
    /// <c>scroll-snap-type</c> is <c>none</c>.
    /// </summary>
    internal bool ScrollToFragment(Node element)
    {
        // A flush replaces the snapshot the element was taken from, so it is followed through its mutable node.
        MutableNode key = _mutable is not null && !element.IsNull && ReferenceEquals(_snap!.Document, element.Document) ? _snap.ToMutable(element) : default;
        FlushPending();
        if (!key.IsNull)
        {
            element = SnapNode(key);
        }

        if (!element.IsNull)
        {
            Reveal(element, default, out bool fired);
            if (fired)
            {
                // Also when nothing was revealed: a listener may have changed the document.
                FlushPending();
                element = key.IsNull ? element : SnapNode(key);
            }
        }

        int f = element.IsNull ? -1 : FragmentIndexOf(element);
        if (f < 0)
        {
            return false;
        }

        ref readonly ComputedValues ev = ref _page.Boxes.Make(_page.Fragments.Make(f).Box.Index).Values;
        return ScrollIntoView(element, new ScrollIntoViewOptions
        {
            Behavior = ScrollBehavior.Instant,
            Block = FromAlign(ev.ScrollSnapAlignBlock, ScrollLogicalPosition.Start),
            Inline = FromAlign(ev.ScrollSnapAlignInline, ScrollLogicalPosition.Nearest),
        });
    }

    private static ScrollLogicalPosition FromAlign(ScrollSnapAlignKind a, ScrollLogicalPosition none) => a switch
    {
        ScrollSnapAlignKind.Start => ScrollLogicalPosition.Start,
        ScrollSnapAlignKind.End => ScrollLogicalPosition.End,
        ScrollSnapAlignKind.Center => ScrollLogicalPosition.Center,
        _ => none,
    };

    /// <summary><see cref="ScrollIntoView(Node, in ScrollIntoViewOptions)"/> for a node of the mutable document; pending edits are shown first.</summary>
    /// <param name="element">The element.</param>
    /// <param name="options">Alignment and behavior.</param>
    /// <returns>True when any position changed or a smooth scroll started.</returns>
    /// <exception cref="InvalidOperationException">The page follows no mutable document.</exception>
    public bool ScrollIntoView(MutableNode element, in ScrollIntoViewOptions options) => ScrollIntoView(NodeOf(element), in options);

    private static Rect ClipToScrollport(Rect grown, Rect port, double mL, double mT, double mR, double mB)
    {
        double x = grown.X + mL, y = grown.Y + mT, r = grown.Right - mR, b = grown.Bottom - mB;
        if (r > port.X && x < port.Right)
        {
            x = Math.Max(x, port.X);
            r = Math.Min(r, port.Right);
        }

        if (b > port.Y && y < port.Bottom)
        {
            y = Math.Max(y, port.Y);
            b = Math.Min(b, port.Bottom);
        }

        return new Rect(x - mL, y - mT, r - x + mL + mR, b - y + mT + mB);
    }

    // Aligns `target` (viewport coordinates, already margin-grown) in one scrolling box and moves `target` to where it will be once the box has scrolled.
    private bool AlignInBox(bool viewport, int fragment, ref Rect target, ScrollLogicalPosition block, ScrollLogicalPosition inline, in ScrollIntoViewOptions options, bool stuckX, bool stuckY)
    {
        Rect port = viewport ? _queries.ViewportRect() : _queries.ScrollportOf(fragment);
        ref readonly ComputedValues v = ref ScrollBoxValues(viewport, fragment);
        double pl = PaddingOf(v.ScrollPaddingLeft, port.Width), pr = PaddingOf(v.ScrollPaddingRight, port.Width);
        double pt = PaddingOf(v.ScrollPaddingTop, port.Height), pb = PaddingOf(v.ScrollPaddingBottom, port.Height);
        if (stuckX)
        {
            pl = pr = 0;
        }

        if (stuckY)
        {
            pt = pb = 0;
        }

        var snapport = new Rect(port.X + pl, port.Y + pt, Math.Max(0, port.Width - pl - pr), Math.Max(0, port.Height - pt - pb));
        // CSSOM View, "scroll a target into view": block and inline follow the scrolling box's writing mode, so in a vertical one block is the x
        // axis; an axis that runs right to left or bottom to top has its start edge at that side.
        bool vertical = v.WritingMode != WritingModeKind.HorizontalTb;
        StickyPositioning.ReversedAxes(in v, out bool backX, out bool backY);
        ScrollLogicalPosition alongX = vertical ? block : inline, alongY = vertical ? inline : block;
        alongX = backX ? Flip(alongX) : alongX;
        alongY = backY ? Flip(alongY) : alongY;
        if (options.OnlyIfNeeded)
        {
            // Partly in sight: the least scroll is enough.
            if (target.Right > snapport.X && target.X < snapport.Right)
            {
                alongX = ScrollLogicalPosition.Nearest;
            }

            if (target.Bottom > snapport.Y && target.Y < snapport.Bottom)
            {
                alongY = ScrollLogicalPosition.Nearest;
            }
        }

        double dx = AlignDelta(target.X, target.Right, snapport.X, snapport.Right, alongX);
        double dy = AlignDelta(target.Y, target.Bottom, snapport.Y, snapport.Bottom, alongY);
        BoxScrollState(viewport, fragment, out double ox, out double oy, out _);
        bool changed = ScrollBoxTo(viewport, fragment, ox + dx, oy + dy, dx != 0, dy != 0, options.Behavior, snap: true, out double destX, out double destY);
        target = target.Translate(-(destX - ox), -(destY - oy));
        return changed;
    }

    private static double PaddingOf(Length l, double basis) => Math.Max(0, l.ResolveOr(basis, 0));

    private static ScrollLogicalPosition Flip(ScrollLogicalPosition p) => p switch
    {
        ScrollLogicalPosition.Start => ScrollLogicalPosition.End,
        ScrollLogicalPosition.End => ScrollLogicalPosition.Start,
        _ => p,
    };

    // The scroll that lines the element's [start, end] up with the scrollport's [portStart, portEnd] on one axis (CSSOM View §7, "scroll an element into view").
    private static double AlignDelta(double start, double end, double portStart, double portEnd, ScrollLogicalPosition position) => position switch
    {
        ScrollLogicalPosition.Start => start - portStart,
        ScrollLogicalPosition.End => end - portEnd,
        ScrollLogicalPosition.Center => ((start + end) / 2) - ((portStart + portEnd) / 2),
        _ => NearestDelta(start, end, portStart, portEnd),
    };

    // ------------------------------------------------------------------ snapping

    // CSS Scroll Snap 1 §6.1: after a programmatic scroll the box rests on the snap position nearest to where it was sent, per snapping axis.
    // A mandatory container always moves to a snap position; a proximity one only when one is within a third of the snapport.
    private void SnapDestination(bool viewport, int fragment, in ScrollRange range, bool useX, bool useY, ref double x, ref double y,
        bool directional = false, double fromX = 0, double fromY = 0, bool stops = false)
    {
        ref readonly ComputedValues cv = ref ScrollBoxValues(viewport, fragment);
        ScrollSnapAxis type = cv.ScrollSnapType;
        if (type == ScrollSnapAxis.None)
        {
            return;
        }

        // A container only establishes snap positions on the axes it scrolls (CSS Scroll Snap 1 §4.1).
        bool scrollsX = viewport || ScrollsOnAxis(in cv, true), scrollsY = viewport || ScrollsOnAxis(in cv, false);
        bool vertical = cv.WritingMode != WritingModeKind.HorizontalTb;
        StickyPositioning.ReversedAxes(in cv, out bool backX, out bool backY);
        SnapAxesOf(type, vertical, out bool typeX, out bool typeY);
        bool snapX = scrollsX && useX && typeX;
        bool snapY = scrollsY && useY && typeY;
        if (!snapX && !snapY)
        {
            return;
        }

        // The snapport in layout space: the padding box without gutters, shrunk by scroll-padding (CSS Scroll Snap 1 §3.2).
        double portX, portY, portW, portH;
        if (viewport)
        {
            Rect vp = _queries.ViewportRect();
            portX = portY = 0;
            portW = vp.Width;
            portH = vp.Height;
        }
        else
        {
            Rect sp = _queries.ScrollportLayoutOf(fragment);
            portX = sp.X;
            portY = sp.Y;
            portW = sp.Width;
            portH = sp.Height;
        }

        double pl = PaddingOf(cv.ScrollPaddingLeft, portW), pr = PaddingOf(cv.ScrollPaddingRight, portW);
        double pt = PaddingOf(cv.ScrollPaddingTop, portH), pb = PaddingOf(cv.ScrollPaddingBottom, portH);
        bool mandatory = cv.ScrollSnapStrictness == ScrollSnapStrictness.Mandatory;
        double bestX = double.NaN, bestY = double.NaN, distX = double.PositiveInfinity, distY = double.PositiveInfinity;
        // CSS Scroll Snap 1 §6.2 (scroll-snap-stop): of the snap positions with stop always that lie in the direction of the scroll, the one nearest
        // its origin; a scroll that would pass it ends there.
        bool useStops = stops || directional;
        double stopX = double.NaN, stopY = double.NaN;
        _snapAreaCount = 0;
        FragmentTree tree = _page.Fragments;
        BoxTree boxes = _page.Boxes;
        int stop = viewport ? -1 : fragment;
        int start = viewport ? 0 : fragment;
        for (int i = start; i >= 0;)
        {
            if (i != fragment && (FragmentKind)tree.KindOf(i) == FragmentKind.Box)
            {
                ref readonly ComputedValues av = ref boxes.Make(tree.BoxOf(i)).Values;
                // CSS Scroll Snap 1 §4.1: an area that reaches this container through a single-axis scroll container is aligned in that inner
                // container's writing mode, which says which of its two values belongs to which physical axis.
                bool areaVertical = vertical, areaBackX = backX, areaBackY = backY;
                int inner = NearestScrollContainer(i);
                if (inner >= 0 && inner != stop)
                {
                    ref readonly ComputedValues nv = ref boxes.Make(tree.BoxOf(inner)).Values;
                    areaVertical = nv.WritingMode != WritingModeKind.HorizontalTb;
                    StickyPositioning.ReversedAxes(in nv, out areaBackX, out areaBackY);
                }

                ScrollSnapAlignKind lx = LogicalAlign(in av, areaVertical, true), ly = LogicalAlign(in av, areaVertical, false);
                ScrollSnapAlignKind px = PhysicalAlign(lx, areaBackX), py = PhysicalAlign(ly, areaBackY);
                bool alignX = snapX && lx != ScrollSnapAlignKind.None;
                bool alignY = snapY && ly != ScrollSnapAlignKind.None;
                if (type == ScrollSnapAxis.Pair && !(alignX && alignY))
                {
                    alignX = alignY = false; // CSS Scroll Snap 1 §4.1.1: with pair, an area that aligns on one axis only is ignored
                }

                // §4.1: a single-axis scroll container (overflow clip or visible on one axis) takes snap areas only on its scrollable axis;
                // the other axis belongs to the next scroll container up.
                alignX = alignX && NearestScrollContainer(i, true) == stop;
                alignY = alignY && NearestScrollContainer(i, false) == stop;
                if ((alignX || alignY) && SnapAreaBounds(i, stop, out Rect a))
                {
                    double cx = alignX ? range.ClampX(SnapPosition(a.X - av.ScrollMarginLeft, a.Right + av.ScrollMarginRight, portX, portW, pl, pr, px)) : x;
                    double cy = alignY ? range.ClampY(SnapPosition(a.Y - av.ScrollMarginTop, a.Bottom + av.ScrollMarginBottom, portY, portH, pt, pb, py)) : y;
                    // CSS Scroll Snap 1 §5.2.1: a position that would leave the snap area entirely outside the snapport is not a snap position.
                    // The axis the area does not snap on stays where the scroll is going.
                    // What is visible is the snap area: the border box with its scroll-margin around it (§5.1).
                    var shown = new Rect(a.X - av.ScrollMarginLeft, a.Y - av.ScrollMarginTop, a.Width + av.ScrollMarginLeft + av.ScrollMarginRight, a.Height + av.ScrollMarginTop + av.ScrollMarginBottom);
                    if (SnapAreaVisible(in shown, cx, cy, portX, portY, portW, portH, pl, pr, pt, pb, in range))
                    {
                        if (_snapAreaCount == _snapAreas.Length)
                        {
                            Array.Resize(ref _snapAreas, _snapAreaCount * 2);
                        }

                        ref SnapArea sa = ref _snapAreas[_snapAreaCount++];
                        sa = new SnapArea { X = cx, Y = cy, Box = shown, AlignX = alignX, AlignY = alignY };
                        double extX = Math.Max(0, portW - pl - pr), extY = Math.Max(0, portH - pt - pb);
                        if (alignX && (a.Width + av.ScrollMarginLeft + av.ScrollMarginRight) > extX)
                        {
                            sa.CoverLoX = range.ClampX(SnapPosition(a.X - av.ScrollMarginLeft, a.Right + av.ScrollMarginRight, portX, portW, pl, pr, ScrollSnapAlignKind.Start));
                            sa.CoverHiX = range.ClampX(SnapPosition(a.X - av.ScrollMarginLeft, a.Right + av.ScrollMarginRight, portX, portW, pl, pr, ScrollSnapAlignKind.End));
                            sa.CoverX = true;
                        }

                        if (alignY && (a.Height + av.ScrollMarginTop + av.ScrollMarginBottom) > extY)
                        {
                            sa.CoverLoY = range.ClampY(SnapPosition(a.Y - av.ScrollMarginTop, a.Bottom + av.ScrollMarginBottom, portY, portH, pt, pb, ScrollSnapAlignKind.Start));
                            sa.CoverHiY = range.ClampY(SnapPosition(a.Y - av.ScrollMarginTop, a.Bottom + av.ScrollMarginBottom, portY, portH, pt, pb, ScrollSnapAlignKind.End));
                            sa.CoverY = true;
                        }

                        if (alignX)
                        {
                            // §6.1 (directional snapping): a scroll with an intended direction only snaps to positions ahead of where it started.
                            if ((!directional || (x > fromX ? cx > fromX : x < fromX && cx < fromX)) && Math.Abs(cx - x) < distX)
                            {
                                distX = Math.Abs(cx - x);
                                bestX = cx;
                            }

                            // §5.2.2: an area larger than the snapport also offers the end of its covering range nearest the destination.
                            if (sa.CoverX && x > sa.CoverHiX)
                            {
                                double edge = sa.CoverHiX;
                                if ((!directional || (x > fromX ? edge > fromX : x < fromX && edge < fromX)) && Math.Abs(edge - x) < distX)
                                {
                                    distX = Math.Abs(edge - x);
                                    bestX = edge;
                                }
                            }

                            // A destination inside the stop's own covering range ends the scroll within that area, not past it.
                            if (useStops && av.ScrollSnapStop == ScrollSnapStopKind.Always && IsBeyond(cx, fromX, x) && !(sa.CoverX && x >= sa.CoverLoX - 0.01 && x <= sa.CoverHiX + 0.01) && (double.IsNaN(stopX) || Math.Abs(cx - fromX) < Math.Abs(stopX - fromX)))
                            {
                                stopX = cx;
                            }
                        }

                        if (alignY)
                        {
                            if ((!directional || (y > fromY ? cy > fromY : y < fromY && cy < fromY)) && Math.Abs(cy - y) < distY)
                            {
                                distY = Math.Abs(cy - y);
                                bestY = cy;
                            }

                            // §5.2.2: an area larger than the snapport also offers the end of its covering range nearest the destination.
                            if (sa.CoverY && y > sa.CoverHiY)
                            {
                                double edge = sa.CoverHiY;
                                if ((!directional || (y > fromY ? edge > fromY : y < fromY && edge < fromY)) && Math.Abs(edge - y) < distY)
                                {
                                    distY = Math.Abs(edge - y);
                                    bestY = edge;
                                }
                            }

                            // A destination inside the stop's own covering range ends the scroll within that area, not past it.
                            if (useStops && av.ScrollSnapStop == ScrollSnapStopKind.Always && IsBeyond(cy, fromY, y) && !(sa.CoverY && y >= sa.CoverLoY - 0.01 && y <= sa.CoverHiY + 0.01) && (double.IsNaN(stopY) || Math.Abs(cy - fromY) < Math.Abs(stopY - fromY)))
                            {
                                stopY = cy;
                            }
                        }
                    }
                }
            }

            // Next fragment in tree order inside the container.
            int child = tree.FirstChildOf(i);
            if (child >= 0)
            {
                i = child;
                continue;
            }

            while (i >= 0)
            {
                if (i == start)
                {
                    i = -1;
                    break;
                }

                int sibling = tree.NextSiblingOf(i);
                if (sibling >= 0)
                {
                    i = sibling;
                    break;
                }

                i = tree.ParentOf(i);
            }
        }

        // A mandatory container comes to rest on a snap position whichever way it is scrolled: with none ahead, the one nearest the
        // destination is taken, so a scroll past the last area stays on it (CSS Scroll Snap 1 §6.1).
        if (directional && mandatory && type != ScrollSnapAxis.Pair)
        {
            for (int k = 0; k < _snapAreaCount; k++)
            {
                SnapArea a = _snapAreas[k];
                if (snapX && x != fromX && a.AlignX && (double.IsNaN(bestX) || (!IsBeyondStart(bestX, fromX, x) && Math.Abs(a.X - x) < Math.Abs(bestX - x))))
                {
                    bestX = a.X;
                    distX = Math.Abs(a.X - x);
                }

                if (snapY && y != fromY && a.AlignY && (double.IsNaN(bestY) || (!IsBeyondStart(bestY, fromY, y) && Math.Abs(a.Y - y) < Math.Abs(bestY - y))))
                {
                    bestY = a.Y;
                    distY = Math.Abs(a.Y - y);
                }
            }
        }

        // CSS Scroll Snap 1 §5.2.2: where an area larger than the snapport covers it, every scroll position that keeps it covering is a snap
        // position, provided the snap positions on either side of it are further apart than the snapport. Another area showing in part takes the
        // position away: the scroll then ends where that area has just left the snapport, or has not yet entered it.
        if (snapX || snapY)
        {
            var port = new SnapPort(portX, portY, portW, portH, pl, pr, pt, pb, range);
            double toX = x, toY = y;
            if (snapX)
            {
                SnapWithinCovering(true, toX, toY, in port, directional, fromX, backX, ref bestX, ref distX);
            }

            if (snapY)
            {
                SnapWithinCovering(false, toX, toY, in port, directional, fromY, backY, ref bestY, ref distY);
            }
        }

        // Both axes snap independently, but when the nearest position of each axis leaves every area outside the snapport the pair is not a snap
        // position; the area whose own pair is nearest in two dimensions is chosen instead (§5.2.1 note).
        if (snapX && snapY && !double.IsNaN(bestX) && !double.IsNaN(bestY) && (type == ScrollSnapAxis.Pair || !AnySnapAreaVisibleAt(bestX, bestY, portX, portY, portW, portH, pl, pr, pt, pb, in range)))
        {
            double bestD = double.PositiveInfinity;
            // A relative scroll with a direction in both axes prefers the area whose displacement from the start points most the way the scroll
            // was going (cosine similarity), over the one nearest the intended end point (CSS Scroll Snap 1 §6.2: progress in the intended direction).
            double sx = x - fromX, sy = y - fromY, bestCos = 0;
            bool byDirection = directional && sx != 0 && sy != 0;
            double sLen = Math.Sqrt((sx * sx) + (sy * sy));
            if (byDirection)
            {
                for (int k = 0; k < _snapAreaCount; k++)
                {
                    double ax = _snapAreas[k].X - fromX, ay = _snapAreas[k].Y - fromY;
                    double len = Math.Sqrt((ax * ax) + (ay * ay));
                    if (len == 0)
                    {
                        continue;
                    }

                    double cos = ((ax * sx) + (ay * sy)) / (len * sLen);
                    if (cos > bestCos + 1e-9)
                    {
                        bestCos = cos;
                        bestX = _snapAreas[k].X;
                        bestY = _snapAreas[k].Y;
                        bestD = 0;
                    }
                }
            }

            for (int k = 0; k < _snapAreaCount && bestD != 0; k++)
            {
                double dx = _snapAreas[k].X - x, dy = _snapAreas[k].Y - y;
                double d = (dx * dx) + (dy * dy);
                if (d < bestD)
                {
                    bestD = d;
                    bestX = _snapAreas[k].X;
                    bestY = _snapAreas[k].Y;
                }
            }

            distX = Math.Abs(bestX - x);
            distY = Math.Abs(bestY - y);
        }

        if (!double.IsNaN(bestX) && (mandatory || distX <= portW / 3))
        {
            x = bestX;
        }

        if (!double.IsNaN(bestY) && (mandatory || distY <= portH / 3))
        {
            y = bestY;
        }

        if (!double.IsNaN(stopX) && IsBeyond(stopX, fromX, x))
        {
            x = stopX;
        }

        if (!double.IsNaN(stopY) && IsBeyond(stopY, fromY, y))
        {
            y = stopY;
        }
    }

    // True when the position lies on the side of the scroll's origin that the scroll was going to.
    private static bool IsBeyondStart(double position, double from, double to) => to > from ? position > from : position < from;

    // The snap area of a box: the union of all its fragments (a box cut by columns or pages is one area), with transforms applied, in the content
    // space of the scroll container that scrolls it. False for a fragment that is not the box's first.
    private bool SnapAreaBounds(int fragment, int scroller, out Rect union)
    {
        union = default;
        FragmentTree tree = _page.Fragments;
        Box box = tree.Make(fragment).Box;
        if (box.IsNull)
        {
            return false;
        }

        StyledNode n = box.Node;
        if (!n.IsNull)
        {
            Box principal = _page.Boxes.PrincipalBox(n);
            if (principal.IsNull || principal.Index != box.Index)
            {
                return false;
            }
        }

        Fragment first = tree.FragmentOf(box);
        if (first.IsNull || first.Index != fragment)
        {
            return false;
        }

        bool any = false;
        for (Box b = box; !b.IsNull; b = b.NextPiece)
        {
            for (Fragment f = tree.FragmentOf(b); !f.IsNull; f = f.NextOfBox)
            {
                Rect r = _hits.BoundsWithinScroller(f.Index, scroller);
                union = any ? union.Union(r) : r;
                any = true;
            }
        }

        return any;
    }

    // Past this many areas in one container the positions beside other areas are not looked for: the search compares every area with every other.
    private const int MaxAreasBesideCovering = 1024;

    private readonly record struct SnapPort(double X, double Y, double Width, double Height, double Left, double Right, double Top, double Bottom, ScrollRange Range);

    // Offers the covering positions of one axis: the destination itself, and else the places next to each area where it is just out of the
    // snapport.
    private void SnapWithinCovering(bool horizontal, double toX, double toY, in SnapPort port, bool directional, double from, bool reversed, ref double best, ref double distance)
    {
        double to = horizontal ? toX : toY;
        double start = horizontal ? port.X + port.Left : port.Y + port.Top;
        double extent = horizontal ? port.Width - port.Left - port.Right : port.Height - port.Top - port.Bottom;
        bool any = false;
        for (int k = 0; k < _snapAreaCount && !any; k++)
        {
            any = horizontal ? _snapAreas[k].CoverX : _snapAreas[k].CoverY;
        }

        if (!any)
        {
            return;
        }

        if (CoveringPosition(to, horizontal, extent) && !AreaShowsInPart(horizontal, toX, toY, in port))
        {
            best = to;
            distance = 0;
            return;
        }

        for (int k = 0; k < _snapAreaCount && _snapAreaCount <= MaxAreasBesideCovering; k++)
        {
            Rect box = _snapAreas[k].Box;
            double passed = (horizontal ? box.Right : box.Bottom) - start;
            double ahead = (horizontal ? box.X : box.Y) - start - extent;
            for (int side = 0; side < 2; side++)
            {
                double edge = side == 0 ? passed : ahead;
                double d = Math.Abs(edge - to);
                if (d >= distance || (directional && !(to > from ? edge > from : to < from && edge < from)) || !CoveringPosition(edge, horizontal, extent))
                {
                    continue;
                }

                // An area scrolled past ends the run of positions it took away, whatever follows; one still ahead only if nothing else shows.
                if (side == (reversed ? 0 : 1) && AreaShowsInPart(horizontal, horizontal ? edge : toX, horizontal ? toY : edge, in port))
                {
                    continue;
                }

                best = edge;
                distance = d;
            }
        }
    }

    private bool AreaShowsInPart(bool horizontal, double offX, double offY, in SnapPort port)
    {
        double pos = horizontal ? offX : offY;
        for (int k = 0; k < _snapAreaCount; k++)
        {
            ref SnapArea a = ref _snapAreas[k];
            bool covering = horizontal ? a.CoverX && pos >= a.CoverLoX - 0.01 && pos <= a.CoverHiX + 0.01 : a.CoverY && pos >= a.CoverLoY - 0.01 && pos <= a.CoverHiY + 0.01;
            if (!covering && SnapAreaVisible(in a.Box, offX, offY, port.X, port.Y, port.Width, port.Height, port.Left, port.Right, port.Top, port.Bottom, port.Range))
            {
                return true;
            }
        }

        return false;
    }

    private bool CoveringPosition(double pos, bool horizontal, double extent)
    {
        double prev = double.NegativeInfinity, next = double.PositiveInfinity;
        bool covered = false;
        for (int k = 0; k < _snapAreaCount; k++)
        {
            ref SnapArea a = ref _snapAreas[k];
            if (horizontal ? !a.AlignX : !a.AlignY)
            {
                continue;
            }

            double c = horizontal ? a.X : a.Y;
            if (c <= pos + 0.01)
            {
                prev = Math.Max(prev, c);
            }
            else
            {
                next = Math.Min(next, c);
            }

            if (horizontal ? (a.CoverX && pos >= a.CoverLoX - 0.01 && pos <= a.CoverHiX + 0.01) : (a.CoverY && pos >= a.CoverLoY - 0.01 && pos <= a.CoverHiY + 0.01))
            {
                covered = true;
            }
        }

        return covered && next - prev > extent;
    }

    private struct SnapArea
    {
        public double X;
        public double Y;
        public Rect Box;
        public bool AlignX;
        public bool AlignY;
        public bool CoverX;
        public bool CoverY;
        public double CoverLoX;
        public double CoverHiX;
        public double CoverLoY;
        public double CoverHiY;
    }

    private SnapArea[] _snapAreas = new SnapArea[16];
    private int _snapAreaCount;

    private bool AnySnapAreaVisibleAt(double offX, double offY, double portX, double portY, double portW, double portH, double pl, double pr, double pt, double pb, in ScrollRange range)
    {
        for (int k = 0; k < _snapAreaCount; k++)
        {
            if (SnapAreaVisible(in _snapAreas[k].Box, offX, offY, portX, portY, portW, portH, pl, pr, pt, pb, in range))
            {
                return true;
            }
        }

        return false;
    }

    // Whether any part of the area (layout space) lies in the snapport of a box scrolled to (offX, offY). A box scrolled by `offset` shows layout
    // positions from portStart + offset on each axis (negative toward the end of a right-to-left or bottom-to-top flow).
    private static bool SnapAreaVisible(in Rect a, double offX, double offY, double portX, double portY, double portW, double portH, double pl, double pr, double pt, double pb, in ScrollRange range)
    {
        double xs = portX + offX + pl, xe = xs + Math.Max(0, portW - pl - pr);
        double ys = portY + offY + pt, ye = ys + Math.Max(0, portH - pt - pb);
        return Overlaps(a.X, a.Right, xs, xe) && Overlaps(a.Y, a.Bottom, ys, ye);
    }

    private static bool Overlaps(double start, double end, double winStart, double winEnd) =>
        end > start ? end > winStart && start < winEnd : start >= winStart && start <= winEnd;

    // True when `position` lies strictly past `from` and no further than `to`, in the direction from `from` to `to`.
    private static bool IsBeyond(double position, double from, double to)
    {
        if (Math.Abs(to - from) < 0.01)
        {
            return false;
        }

        return to > from ? position > from + 0.01 && position <= to + 0.01 : position < from - 0.01 && position >= to - 0.01;
    }

    // CSS Scroll Snap 1 §4.1 and §4.2: scroll-snap-type's block and inline axes and scroll-snap-align's two keywords follow the scroll container's
    // writing mode, and "start" is the physical end of an axis whose flow runs right to left or bottom to top.
    private static void SnapAxesOf(ScrollSnapAxis type, bool vertical, out bool x, out bool y)
    {
        x = type is ScrollSnapAxis.X or ScrollSnapAxis.Both or ScrollSnapAxis.Pair || (vertical ? type == ScrollSnapAxis.Block : type == ScrollSnapAxis.Inline);
        y = type is ScrollSnapAxis.Y or ScrollSnapAxis.Both or ScrollSnapAxis.Pair || (vertical ? type == ScrollSnapAxis.Inline : type == ScrollSnapAxis.Block);
    }

    private static ScrollSnapAlignKind LogicalAlign(in ComputedValues av, bool vertical, bool horizontalAxis) =>
        horizontalAxis != vertical ? av.ScrollSnapAlignInline : av.ScrollSnapAlignBlock;

    private static ScrollSnapAlignKind PhysicalAlign(ScrollSnapAlignKind logical, bool back) => !back ? logical : logical switch
    {
        ScrollSnapAlignKind.Start => ScrollSnapAlignKind.End,
        ScrollSnapAlignKind.End => ScrollSnapAlignKind.Start,
        _ => logical,
    };

    // The scroll offset at which a snap area [start, end] (layout space, scroll-margin included) sits at its alignment in the snapport. A box scrolled
    // by `offset` shows layout positions from portStart + gutter + offset; offset is negative toward the end of a right-to-left flow.
    private static double SnapPosition(double start, double end, double portStart, double portExtent, double padStart, double padEnd, ScrollSnapAlignKind align)
    {
        double snapStart = portStart + padStart;
        double snapExtent = Math.Max(0, portExtent - padStart - padEnd);
        double contentPos = align switch
        {
            ScrollSnapAlignKind.Start => start - snapStart,
            ScrollSnapAlignKind.End => end - (snapStart + snapExtent),
            _ => ((start + end) / 2) - (snapStart + (snapExtent / 2)),
        };
        return contentPos;
    }

    // The scroll container whose scrolling moves a fragment: the first one up its containing block chain, or -1 for the viewport.
    private static bool ScrollsOnAxis(in ComputedValues v, bool horizontal) =>
        (horizontal ? v.OverflowX : v.OverflowY) is not (OverflowKind.Visible or OverflowKind.Clip);

    private int NearestScrollContainer(int fragment, bool horizontal)
    {
        for (int c = _hits.ContainingOf(fragment); c >= 0; c = _hits.ContainingOf(c))
        {
            if (_hits.IsScrollContainer(c) && ScrollsOnAxis(in _page.Boxes.Make(_page.Fragments.BoxOf(c)).Values, horizontal))
            {
                return c;
            }
        }

        return -1;
    }

    private int NearestScrollContainer(int fragment)
    {
        for (int c = _hits.ContainingOf(fragment); c >= 0; c = _hits.ContainingOf(c))
        {
            if (_hits.IsScrollContainer(c))
            {
                return c;
            }
        }

        return -1;
    }

    // ------------------------------------------------------------------ smooth scrolling

    // CSSOM View §7: smooth scrolling is UA-defined. The duration grows with the square root of the distance, from 100 ms to 750 ms, and the
    // motion eases in and out (smoothstep), so the same input gives the same positions on every host.
    private void StartSmooth(bool viewport, Node node, double fromX, double fromY, double toX, double toY)
    {
        if (_smoothCount == _smooth.Length)
        {
            Array.Resize(ref _smooth, _smoothCount * 2);
        }

        int fragment = viewport ? -1 : FragmentIndexOf(node);
        if (MayHaveSnapContainers && (viewport || fragment >= 0))
        {
            SeedSnapTargets(viewport, fragment);
            UpdateSnapTargets(viewport, fragment, SnapScroll(toX), SnapScroll(toY), arrived: false);
        }

        double dx = toX - fromX, dy = toY - fromY;
        double distance = Math.Sqrt((dx * dx) + (dy * dy));
        _smooth[_smoothCount++] = new SmoothScroll
        {
            Viewport = viewport,
            Target = node,
            FromX = fromX,
            FromY = fromY,
            ToX = toX,
            ToY = toY,
            Start = double.NaN,
            Duration = Math.Clamp(Math.Sqrt(distance) * 25, 100, 750),
        };
    }

    private bool IsScrollingSmoothly(bool viewport, Node node)
    {
        for (int i = 0; i < _smoothCount; i++)
        {
            if (_smooth[i].Viewport == viewport && (viewport || _smooth[i].Target.Equals(node)))
            {
                return true;
            }
        }

        return false;
    }

    private void CancelSmooth(bool viewport, Node node)
    {
        for (int i = _smoothCount - 1; i >= 0; i--)
        {
            if (_smooth[i].Viewport == viewport && (viewport || _smooth[i].Target.Equals(node)))
            {
                RemoveSmooth(i);
            }
        }
    }

    private void RemoveSmooth(int index)
    {
        _smoothCount--;
        if (index < _smoothCount)
        {
            Array.Copy(_smooth, index + 1, _smooth, index, _smoothCount - index);
        }

        _smooth[_smoothCount] = default;
    }

    /// <summary>Ends every smooth scroll where it is, without a <c>scrollend</c> (the page is being shown something else, for instance).</summary>
    public void CancelScrollAnimations()
    {
        Array.Clear(_smooth, 0, _smoothCount);
        _smoothCount = 0;
    }

    // Moves the running smooth scrolls to `now`: a step fires scroll when the position changed, the last one fires scrollend.
    private InputOutcome TickSmoothScrolls(double now)
    {
        InputOutcome outcome = InputOutcome.None;
        int i = 0;
        while (i < _smoothCount)
        {
            SmoothScroll s = _smooth[i];
            if (double.IsNaN(s.Start))
            {
                _smooth[i].Start = now;
                s.Start = now;
            }

            double t = s.Duration > 0 ? (now - s.Start) / s.Duration : 1;
            bool done = t >= 1;
            double e = done ? 1 : (t <= 0 ? 0 : t * t * (3 - (2 * t)));
            double x = s.FromX + ((s.ToX - s.FromX) * e), y = s.FromY + ((s.ToY - s.FromY) * e);
            if (done)
            {
                RemoveSmooth(i);
            }
            else
            {
                i++;
            }

            bool moved;
            Node endTarget;
            if (s.Viewport)
            {
                moved = MoveViewport(SnapScroll(x), SnapScroll(y));
                endTarget = _page.Document.Root;
            }
            else
            {
                int f = FragmentIndexOf(s.Target);
                endTarget = s.Target;
                moved = f >= 0 && _hits.IsScrollContainer(f) && MoveContainer(f, SnapScroll(x), SnapScroll(y));
            }

            if (moved)
            {
                outcome |= InputOutcome.Scrolled;
            }

            if (done && !endTarget.IsNull)
            {
                FireScrollEnd(endTarget);
            }
        }

        return outcome;
    }
}
