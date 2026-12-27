using OneRender.Layout;
using OneRender.Style;
using OneRender.Tree;
using RecursiveAI.OneHtml;

namespace OneRender.Interaction;

public sealed partial class InteractivePage
{
    private void ViewportOffset(out double x, out double y)
    {
        ScrollRange r = _hits.ViewportRange;
        x = r.ClampX(_page.Scroll.ViewportX);
        y = r.ClampY(_page.Scroll.ViewportY);
    }

    // ------------------------------------------------------------------ public scrolling

    /// <summary>Scrolls the viewport to an offset (<c>window.scrollTo</c>), clamped to the scrollable area, and fires <c>scroll</c> at the document when the position changed.</summary>
    /// <param name="x">Horizontal offset in CSS px.</param>
    /// <param name="y">Vertical offset in CSS px.</param>
    /// <returns>True when the position changed. The host then patches its display list (<c>Painter.PatchScroll</c>); no relayout is needed.</returns>
    public bool ScrollViewportTo(double x, double y)
    {
        bool moved = ScrollViewportToCore(x, y);
        SyncScrollControls();
        return moved;
    }

    private bool ScrollViewportToCore(double x, double y)
    {
        // CSS Scroll Snap 1 §6.4: a scroll a script asks for ends at a snap position when the viewport snaps.
        ScrollRange r = _hits.ViewportRange;
        x = r.ClampX(x);
        y = r.ClampY(y);
        SnapDestination(true, -1, in r, true, true, ref x, ref y);
        return ScrollViewportRaw(SnapScroll(x), SnapScroll(y));
    }

    // Input (wheel, keys, scrollbars) moves by exact amounts; only a position a script asks for is snapped to device pixels.
    private bool ScrollViewportRaw(double x, double y)
    {
        // A new scroll of the same box ends one that is still moving smoothly (CSSOM View: "abort any ongoing smooth scroll").
        CancelSmooth(viewport: true, default);
        if (!MoveViewport(x, y))
        {
            return false;
        }

        FireScrollEnd(_page.Document.Root);
        return true;
    }

    // Sets the viewport position and fires scroll; scrollend is the caller's, because a smooth scroll ends only at its last step.
    private bool MoveViewport(double x, double y)
    {
        ViewportOffset(out double ox, out double oy);
        ScrollRange r = _hits.ViewportRange;
        double nx = r.ClampX(x), ny = r.ClampY(y);
        if (nx == ox && ny == oy)
        {
            return false;
        }

        SeedSnapTargets(true, -1);
        _snapChoices.Remove(0);
        _page.Scroll.SetViewportOffset(nx, ny);
        FireScroll(_page.Document.Root);
        return true;
    }

    /// <summary>
    /// Scrolls a scroll container to an offset (<c>scrollLeft</c>/<c>scrollTop</c>), clamped, and fires <c>scroll</c> at it when the position changed.
    /// For the root element this scrolls the viewport.
    /// </summary>
    /// <param name="element">A scroll container (<c>overflow</c> other than visible or clip) or the root element.</param>
    /// <param name="x">Horizontal offset in CSS px.</param>
    /// <param name="y">Vertical offset in CSS px.</param>
    /// <returns>True when the position changed; false when the element is not a scroll container or is already there.</returns>
    public bool ScrollElementTo(Node element, double x, double y)
    {
        bool moved = ScrollElementToCore(element, x, y);
        SyncScrollControls();
        return moved;
    }

    private bool ScrollElementToCore(Node element, double x, double y)
    {
        if (element.IsNull || !ReferenceEquals(element.Document, _page.Document))
        {
            return false;
        }

        if (element.Equals(_page.Document.DocumentElement))
        {
            return ScrollViewportTo(x, y);
        }

        int f = FragmentIndexOf(element);
        if (f < 0 || !_hits.IsScrollContainer(f))
        {
            return false;
        }

        ScrollRange r = _hits.RangeOf(f);
        x = r.ClampX(x);
        y = r.ClampY(y);
        SnapDestination(false, f, in r, true, true, ref x, ref y);
        return SetContainerScroll(f, SnapScroll(x), SnapScroll(y));
    }

    /// <summary>
    /// Reveals the element: block and inline <see cref="ScrollLogicalPosition.Nearest"/>, through every scroll container above it and then the
    /// viewport, so nothing moves when the element is already inside all of them. This is the behavior of this overload in every release; it
    /// is not CSSOM View's <c>scrollIntoView()</c> default. A script binding that must follow CSSOM View (block <c>start</c>, inline <c>nearest</c>)
    /// calls <see cref="ScrollIntoView(Node, in ScrollIntoViewOptions)"/>, whose default <see cref="ScrollIntoViewOptions.Block"/> is
    /// <see cref="ScrollLogicalPosition.Start"/>.
    /// </summary>
    /// <param name="element">The element.</param>
    /// <returns>True when any position changed.</returns>
    public bool ScrollIntoView(Node element) => !element.IsNull && ScrollIntoView(element, ScrollIntoViewOptions.Nearest);

    private int FragmentIndexOf(Node element)
    {
        StyledNode s = _page.Styled.FindBySource(element.Index);
        if (s.IsNull)
        {
            return -1;
        }

        Fragment f = _page.Fragments.FragmentOf(_page.Boxes.PrincipalBox(s));
        return f.IsNull ? -1 : f.Index;
    }

    // Where scrolling to an element starts from. An element inside an inline svg has no box, so the svg's box stands for it: the boxes that
    // scroll around the svg are those that scroll around the element.
    private int ScrollFragmentOf(Node element)
    {
        int f = FragmentIndexOf(element);
        for (Node a = element; f < 0 && a.IsElement && a.Namespace == ElementNamespace.Svg; a = a.Parent)
        {
            f = FragmentIndexOf(a.Parent);
        }

        return f;
    }

    // An element of an inline svg has no scroll-margin: the one of the svg's box is not its.
    private ref readonly ComputedValues ScrollMarginsOf(Node element, int f)
    {
        if (FragmentIndexOf(element) < 0)
        {
            return ref ComputedValues.Initial;
        }

        return ref _page.Boxes.Make(_page.Fragments.Make(f).Box.Index).Values;
    }

    // The rectangle scrolling brings into view: for an element of an inline svg, where the drawing puts it.
    private Rect ScrollRectOf(Node element) =>
        FragmentIndexOf(element) < 0 ? _queries.GetBoundingClientRect(element) : _queries.ViewportRectOf(element);

    // A scroll offset a script asks for is a whole number of device pixels, half away from zero, stored as a 32-bit float like the reference browser:
    // scrollTop = 10.5 reads 11 at a ratio of 1, 10.667 at 1.5 and 10.5 at 2 (CSSOM View leaves the rounding to the user agent;
    // measured with Chrome 156 at --force-device-scale-factor 1, 1.5 and 2, see docs/script-runtime.md).
    private double SnapScroll(double v)
    {
        double d = _options.DevicePixelRatio;
        if (!(d > 0) || double.IsInfinity(v) || Math.Abs(v) > 1e9)
        {
            return v;
        }

        return (float)(Math.Round(v * d, MidpointRounding.AwayFromZero) / d);
    }

    private bool SetContainerScroll(int fragment, double x, double y)
    {
        if (_smoothCount > 0)
        {
            CancelSmooth(viewport: false, NodeOfFragment(fragment));
        }

        if (!MoveContainer(fragment, x, y))
        {
            return false;
        }

        Node n = NodeOfFragment(fragment);
        if (!n.IsNull)
        {
            FireScrollEnd(n);
        }

        return true;
    }

    private Node NodeOfFragment(int fragment)
    {
        StyledNode sn = _page.Boxes.Make(_page.Fragments.Make(fragment).Box.Index).Node;
        return sn.IsNull || sn.SourceIndex < 0 ? default : _page.Document.GetNode(sn.SourceIndex);
    }

    private bool MoveContainer(int fragment, double x, double y)
    {
        ScrollRange r = _hits.RangeOf(fragment);
        Box box = _page.Boxes.Make(_page.Fragments.Make(fragment).Box.Index);
        (double ox, double oy) = _page.Scroll.GetOffset(_page.Fragments, box);
        double nx = r.ClampX(x), ny = r.ClampY(y);
        if (nx == ox && ny == oy)
        {
            return false;
        }

        SeedSnapTargets(false, fragment);
        _page.Scroll.SetOffset(box, nx, ny);
        StyledNode sn = box.Node;
        ForgetSnapChoice(sn);
        if (sn.SourceIndex >= 0)
        {
            FireScroll(_page.Document.GetNode(sn.SourceIndex));
        }

        return true;
    }

    // CSSOM View: scroll events do not bubble from elements, and bubble from the document to the window.
    private void FireScroll(Node target)
    {
        if (DeferScrollEvents && QueueScrollEvent(target, false))
        {
            return;
        }

        DispatchScroll(target);
    }

    private void DispatchScroll(Node target)
    {
        DomEvent e = _se.IsDispatching ? new DomEvent("scroll") : _se;
        bool isDocument = target.Kind == NodeKind.Document;
        e.Reset("scroll", isDocument, false, _lastTime);
        _events.Dispatch(e, TargetOf(target));
    }

    // CSSOM View, "scrollend": fired once a scroll has finished, at the document (bubbling to the window) or at the element (not bubbling).
    private void FireScrollEnd(Node target)
    {
        SnapScrollEnded(target);
        if (DeferScrollEvents && QueueScrollEvent(target, true))
        {
            return;
        }

        DispatchScrollEnd(target);
    }

    private void DispatchScrollEnd(Node target)
    {
        DomEvent e = _se.IsDispatching ? new DomEvent("scrollend") : _se;
        e.Reset("scrollend", target.Kind == NodeKind.Document, false, _lastTime);
        _events.Dispatch(e, TargetOf(target));
    }

    // With a rect (in viewport coordinates, for instance the caret line) the scroll is the least that shows that rect, starting from the
    // element's own box when it scrolls; without one it is the element's box that is revealed.
    private InputOutcome ScrollIntoViewCore(Node element, Rect? only = null)
    {
        int f = ScrollFragmentOf(element);
        if (f < 0)
        {
            return InputOutcome.None;
        }

        bool any = false;
        Rect cur = only ?? default;
        // A focused sticky box that is stuck is brought to the place layout gave it, not left where it sticks (CSS Position 3 section 3.4).
        double stuckX = 0, stuckY = 0;
        if (only is null && _page.Boxes.Make(_page.Fragments.Make(f).Box.Index).Values.Position == PositionKind.Sticky)
        {
            _hits.StickyShiftOf(f, out stuckX, out stuckY);
        }

        for (int s = only is null ? _hits.ContainingOf(f) : f; s >= 0; s = _hits.ContainingOf(s))
        {
            if (!_hits.IsScrollContainer(s) || !_hits.RangeOf(s).CanScroll)
            {
                continue;
            }

            Rect target = only is null ? ScrollRectOf(element).Translate(-stuckX, -stuckY) : cur;
            Fragment sf = _page.Fragments.Make(s);
            Rect abs = _hits.AbsoluteBox(s);
            Insets b = sf.Border;
            Box box = _page.Boxes.Make(sf.Box.Index);
            // The scrollport is the padding box without the scrollbars' gutters.
            ScrollbarBits.PhysicalGuttersOf(_page.Boxes, box.Index, in box.Values, out double gutL, out double gutR, out double gutB);
            Rect port = _hits.ToViewport(sf, new Rect(abs.X + b.Left + gutL, abs.Y + b.Top, Math.Max(0, abs.Width - b.Horizontal - gutL - gutR), Math.Max(0, abs.Height - b.Vertical - gutB)));
            (double ox, double oy) = _page.Scroll.GetOffset(_page.Fragments, box);
            // CSS Scroll Snap 1 §3: scroll-margin grows the target and scroll-padding shrinks the port. A target wholly outside the port is centred,
            // one partly inside moves the least that shows it.
            ref readonly ComputedValues ev = ref ScrollMarginsOf(element, f);
            Rect grown = new Rect(target.X - ev.ScrollMarginLeft, target.Y - ev.ScrollMarginTop, target.Width + ev.ScrollMarginLeft + ev.ScrollMarginRight, target.Height + ev.ScrollMarginTop + ev.ScrollMarginBottom);
            double pl = PaddingOf(box.Values.ScrollPaddingLeft, port.Width), pr = PaddingOf(box.Values.ScrollPaddingRight, port.Width);
            double pt = PaddingOf(box.Values.ScrollPaddingTop, port.Height), pb = PaddingOf(box.Values.ScrollPaddingBottom, port.Height);
            var snapport = new Rect(port.X + pl, port.Y + pt, Math.Max(0, port.Width - pl - pr), Math.Max(0, port.Height - pt - pb));
            double dx = only is null ? RevealDelta(grown.X, grown.Right, snapport.X, snapport.Right) : NearestDelta(target.X, target.Right, snapport.X, snapport.Right);
            double dy = only is null ? RevealDelta(grown.Y, grown.Bottom, snapport.Y, snapport.Bottom) : NearestDelta(target.Y, target.Bottom, snapport.Y, snapport.Bottom);
            double tx = ox + dx, ty = oy + dy;
            if (only is null && (dx != 0 || dy != 0))
            {
                // CSS Scroll Snap 1 §6.1: a scroll that focus causes is followed by snapping to the position nearest where it was going.
                ScrollRange sr = _hits.RangeOf(s);
                tx = sr.ClampX(tx);
                ty = sr.ClampY(ty);
                SnapDestination(false, s, in sr, dx != 0, dy != 0, ref tx, ref ty);
            }

            if ((dx != 0 || dy != 0) && SetContainerScroll(s, tx, ty))
            {
                any = true;
                if (only is not null)
                {
                    (double nx, double ny) = _page.Scroll.GetOffset(_page.Fragments, box);
                    cur = new Rect(cur.X - (nx - ox), cur.Y - (ny - oy), cur.Width, cur.Height);
                }
            }
        }

        if (_hits.ViewportRange.CanScroll && !_hits.IsFixedToViewport(f))
        {
            Rect target = only is null ? ScrollRectOf(element).Translate(-stuckX, -stuckY) : cur;
            ViewportOffset(out double vx, out double vy);
            byte vpBars = _page.Boxes.ViewportBars;
            (double barWidth, double barHeight) = ScrollbarBits.ViewportSize(_page.Boxes);
            double portW = _options.ViewportWidth - ((vpBars & ScrollbarBits.Vertical) != 0 ? barWidth : 0);
            double portH = _options.ViewportHeight - ((vpBars & ScrollbarBits.Horizontal) != 0 ? barHeight : 0);
            double dx = stuckX != 0 ? RevealDelta(target.X, target.Right, 0, portW) : NearestDelta(target.X, target.Right, 0, portW);
            double dy = stuckY != 0 ? RevealDelta(target.Y, target.Bottom, 0, portH) : NearestDelta(target.Y, target.Bottom, 0, portH);
            if ((dx != 0 || dy != 0) && ScrollViewportRaw(vx + dx, vy + dy))
            {
                any = true;
            }
        }

        return any ? InputOutcome.Scrolled : InputOutcome.None;
    }

    // The scroll that shows [start, end] in [portStart, portEnd]: none when it is inside, the nearest edge alignment when it is partly inside,
    // and centring when it is wholly outside.
    private static double RevealDelta(double start, double end, double portStart, double portEnd)
    {
        if (end <= portStart || start >= portEnd)
        {
            return ((start + end) / 2) - ((portStart + portEnd) / 2);
        }

        return NearestDelta(start, end, portStart, portEnd);
    }

    // CSSOM View, "scroll an element into view", behavior nearest: edge A is the start edge and edge B the end edge.
    private static double NearestDelta(double start, double end, double portStart, double portEnd)
    {
        bool aOut = start < portStart;
        bool bOut = end > portEnd;
        double elementSize = end - start;
        double portSize = portEnd - portStart;
        if (aOut && bOut)
        {
            return 0;
        }

        // An element exactly as large as the scrolling box has both edges to align; its start edge is the one used.
        if ((aOut && elementSize <= portSize) || (bOut && elementSize >= portSize))
        {
            return start - portStart;
        }

        if ((aOut && elementSize > portSize) || (bOut && elementSize < portSize))
        {
            return end - portEnd;
        }

        return 0;
    }

    // ------------------------------------------------------------------ wheel

    /// <summary>
    /// Handles a wheel input: fires a cancelable <c>wheel</c> event at the element under the pointer and, when no listener cancels it,
    /// scrolls the nearest scroll container that can move in each direction, passing what a container at its limit cannot take to the
    /// next container up and finally to the viewport. Scroll positions go to <see cref="Scroll"/> (no relayout) and <c>scroll</c>
    /// events fire for each container that moved.
    /// </summary>
    /// <param name="input">The wheel input.</param>
    /// <param name="cancellationToken">Cancels a restyle that follows.</param>
    /// <returns>What happened.</returns>
    public InputOutcome HandleWheel(in WheelInput input, CancellationToken cancellationToken = default)
    {
        InputOutcome outcome = HandleWheelOuter(in input, cancellationToken);
        SyncScrollControls(cancellationToken);
        return outcome | TakeControlsOutcome();
    }

    private InputOutcome HandleWheelOuter(in WheelInput input, CancellationToken cancellationToken)
    {
        FlushPending();
        if (TryRouteWheelToFrame(in input, cancellationToken, out InputOutcome framed))
        {
            return framed;
        }

        // A wheel turn over an open playback speed list scrolls the list, not the page behind it.
        if (TryScrollMediaMenu(in input))
        {
            return InputOutcome.StatesChanged;
        }

        // A wheel turn anywhere but over the open drop-down's list closes it, as scrolling the page does in a browser.
        InputOutcome closed = InputOutcome.None;
        if (_page.Form.OpenIndex >= 0 && _hits.HitTest(input.X, input.Y, out HitResult over))
        {
            closed = CloseDropdownOnOutsidePress(over.Node, cancellationToken);
        }

        return closed | HandleWheelCore(in input, cancellationToken);
    }

    private InputOutcome HandleWheelCore(in WheelInput input, CancellationToken cancellationToken)
    {
        _lastX = input.X;
        _lastY = input.Y;
        _lastButtons = input.Buttons;
        _lastModifiers = input.Modifiers;
        _lastTime = input.Time;
        _lastInputWasPointer = true;
        if (!_hits.HitTest(input.X, input.Y, out HitResult hit) || hit.Node.IsNull)
        {
            return InputOutcome.None;
        }

        // The wheel moves no pointer, so no boundary events fire (UI Events: wheel is not a pointer movement).
        InputOutcome outcome = InputOutcome.None;
        double dx = ToPixels(input.DeltaX, input.Mode, _options.ViewportWidth);
        double dy = ToPixels(input.DeltaY, input.Mode, _options.ViewportHeight);
        if ((input.Modifiers & KeyModifiers.Shift) != 0 && dx == 0)
        {
            // The usual convention: Shift turns the vertical wheel into a horizontal one.
            dx = dy;
            dy = 0;
        }

        if (input.HostConsumed)
        {
            // The host took the turn (a zoom, say): the page still sees the event, but nothing scrolls.
            dx = 0;
            dy = 0;
        }

        WheelEvent e = _we.IsDispatching ? new WheelEvent() : _we;
        e.Reset("wheel", true, true, input.Time);
        e.Detail = 0;
        e.ClientX = input.X;
        e.ClientY = input.Y;
        e.ScreenX = input.X + ScreenOffsetX;
        e.ScreenY = input.Y + ScreenOffsetY;
        ViewportOffset(out double vx, out double vy);
        e.PageX = input.X + vx;
        e.PageY = input.Y + vy;
        e.Button = 0;
        e.Buttons = input.Buttons;
        e.Modifiers = input.Modifiers;
        e.RelatedTarget = default;
        e.DeltaX = input.DeltaX;
        e.DeltaY = input.DeltaY;
        e.DeltaZ = 0;
        e.DeltaMode = input.Mode;
        // UI Events §3.5.2 / DOM §2.7: a wheel listener that is not passive on the event's path holds the scroll back until it has run, since
        // only it can cancel the event. Listeners on window, document and body are passive unless they ask for passive: false. Without one the
        // scroll happens first and the event reports the scrolled page: the target is what is under the pointer after the scroll.
        bool blocking = _events.HasNonPassiveListeners(e, EventTarget.Of(hit.Node));

        Node target = hit.Node;
        // A notched wheel (line or page units) scrolls at once, but its scroll events wait for the next frame (CSSOM View: scroll events run at
        // the next update the rendering); a precise (pixel) wheel reports them with the wheel event.
        bool notched = input.Mode != WheelDeltaMode.Pixel;
        // The wheel event of a notched wheel is sent before the scroll it causes (that animates), so it reports the page as it was.
        blocking |= notched;
        bool wasDeferred = DeferScrollEvents;
        if (!blocking)
        {
            // The scroll events follow the wheel event (CSSOM View: scroll events run at the next update the rendering), so they wait here.
            DeferScrollEvents = true;
            if (ScrollChain(hit.Fragment.Index, dx, dy))
            {
                outcome |= InputOutcome.Scrolled | RefreshHover();
            }

            DeferScrollEvents = wasDeferred;

            if (_hits.HitTest(input.X, input.Y, out HitResult after) && !after.Node.IsNull)
            {
                target = after.Node;
            }
        }

        // The page coordinates are those of the page after the scroll that already happened (none yet when a listener may cancel it).
        ViewportOffset(out vx, out vy);
        e.PageX = input.X + vx;
        e.PageY = input.Y + vy;
        bool notCanceled = _events.Dispatch(e, TargetOf(target));
        if (!blocking && !wasDeferred && !notched)
        {
            DispatchPendingScrollEvents();
        }

        if (!notCanceled)
        {
            return outcome | InputOutcome.DefaultPrevented | FlushStates(cancellationToken);
        }

        if (blocking)
        {
            DeferScrollEvents = wasDeferred || notched;
            bool moved = ScrollChain(hit.Fragment.Index, dx, dy);
            DeferScrollEvents = wasDeferred;
            if (moved)
            {
                outcome |= InputOutcome.Scrolled | RefreshHover();
            }
        }

        return outcome | FlushStates(cancellationToken);
    }

    private double ToPixels(double delta, WheelDeltaMode mode, double pageSize) => mode switch
    {
        WheelDeltaMode.Line => delta * _io.LineScrollPixels,
        WheelDeltaMode.Page => delta * Math.Max(_io.LineScrollPixels, pageSize * _io.PageScrollFraction),
        _ => delta,
    };

    /// <summary>
    /// Scrolls, starting at a fragment, the first scroll container up its containing-block chain that can move in each direction
    /// (CSS Overflow 3: only <c>auto</c> and <c>scroll</c> are user-scrollable), then the viewport. A container already at its limit in
    /// the direction of a delta passes that delta on.
    /// </summary>
    // A page step is a fraction of the scrollport, cut down to whole device pixels: scroll positions of a key press land on device pixels, so
    // the content stays on the pixel grid it was painted on (CSS Overflow 3 leaves the amount to the user agent).
    private double PageStep(double extent)
    {
        double d = _options.DevicePixelRatio > 0 ? _options.DevicePixelRatio : 1;
        return Math.Max(_io.LineScrollPixels, Math.Floor(extent * _io.PageScrollFraction * d) / d);
    }

    private bool ScrollChain(int start, double dx, double dy, bool pageY = false, SnapKind snap = SnapKind.EndPosition)
    {
        bool moved = false;
        // A page step (dy of +1 or -1 with pageY) is a fraction of the scrolling box's own height, not of the window's (CSS Overflow 3 §3.2
        // leaves the amount to the user agent; the box that scrolls is the one whose page is meant).
        double pageSign = pageY ? dy : 0;
        for (int cur = start; cur >= 0 && (dx != 0 || dy != 0); cur = _hits.ContainingOf(cur))
        {
            if (!_hits.IsScrollContainer(cur))
            {
                continue;
            }

            ScrollRange r = _hits.RangeOf(cur);
            if (pageY)
            {
                dy = pageSign * PageStep(_queries.ScrollportLayoutOf(cur).Height);
            }

            Box box = _page.Boxes.Make(_page.Fragments.Make(cur).Box.Index);
            ref readonly ComputedValues v = ref box.Values;
            (double ox, double oy) = _page.Scroll.GetOffset(_page.Fragments, box);
            bool takeX = dx != 0 && v.OverflowX is OverflowKind.Auto or OverflowKind.Scroll && CanMove(ox, dx, r.MinX, r.MaxX);
            bool takeY = dy != 0 && v.OverflowY is OverflowKind.Auto or OverflowKind.Scroll && CanMove(oy, dy, r.MinY, r.MaxY);
            // CSS Overscroll Behavior 1 §3: what a contain or none box cannot use of a scroll goes no further, on the axes it scrolls.
            bool holdsX = v.OverscrollX is OverscrollKind.Contain or OverscrollKind.None && StickyPositioning.ScrollsAlong(in v, vertical: false);
            bool holdsY = v.OverscrollY is OverscrollKind.Contain or OverscrollKind.None && StickyPositioning.ScrollsAlong(in v, vertical: true);
            if (!takeX && !takeY)
            {
                dx = holdsX ? 0 : dx;
                dy = holdsY ? 0 : dy;
                continue;
            }

            double nx = takeX ? ox + dx : ox;
            double ny = takeY ? oy + dy : oy;
            if (snap != SnapKind.None)
            {
                nx = r.ClampX(nx);
                ny = r.ClampY(ny);
                SnapDestination(false, cur, in r, takeX, takeY, ref nx, ref ny, snap == SnapKind.Directional, ox, oy);
            }
            if (takeX || holdsX)
            {
                dx = 0;
            }

            if (takeY || holdsY)
            {
                dy = 0;
            }

            moved |= SetContainerScroll(cur, nx, ny);
        }

        if ((dx != 0 || dy != 0) && _hits.ViewportRange.CanScroll)
        {
            if (pageY)
            {
                dy = pageSign * PageStep(_options.ViewportHeight);
            }

            ViewportOverflow.Resolve(_page.Boxes, out OverflowKind vox, out OverflowKind voy, out _);
            ScrollRange r = _hits.ViewportRange;
            ViewportOffset(out double ox, out double oy);
            bool takeX = dx != 0 && vox != OverflowKind.Hidden && CanMove(ox, dx, r.MinX, r.MaxX);
            bool takeY = dy != 0 && voy != OverflowKind.Hidden && CanMove(oy, dy, r.MinY, r.MaxY);
            if (takeX || takeY)
            {
                double nx = takeX ? ox + dx : ox, ny = takeY ? oy + dy : oy;
                if (snap != SnapKind.None)
                {
                    nx = r.ClampX(nx);
                    ny = r.ClampY(ny);
                    SnapDestination(true, -1, in r, takeX, takeY, ref nx, ref ny, snap == SnapKind.Directional, ox, oy);
                }

                moved |= ScrollViewportRaw(nx, ny);
            }
        }

        return moved;
    }

    // How a scroll by input meets scroll-snap (CSS Scroll Snap 1 §6): a wheel or scrollbar ends at the snap position nearest its intended end
    // position, a key press at the nearest one ahead of where it started.
    private enum SnapKind { None, EndPosition, Directional }

    private static bool CanMove(double offset, double delta, double min, double max) =>
        max > min && (delta > 0 ? offset < max : offset > min);
}
