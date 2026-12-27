using OneRender.Layout;
using OneRender.Style;
using OneRender.Tree;
using RecursiveAI.OneHtml;

namespace OneRender.Interaction;

// Input for the documents shown in iframe, object and embed elements (HTML Standard §4.8.5 to §4.8.7). Each is an interactive page of its
// own with its own listeners, hover, focus and scroll state; this page finds the frame under a pointer, moves the point into the frame's
// content box and hands the input over. UI Events: a pointer inside a frame sends no events to the embedding document's other elements.
public sealed partial class InteractivePage
{
    // The frame the pointer is in (or that holds a pressed pointer), where its content box starts, and the frame that has keyboard focus.
    private InteractivePage? _pointerFrame;
    private double _frameOriginX;
    private double _frameOriginY;
    private InteractivePage? _focusFrame;

    // The elements that hold those frames, to notice a frame that was removed or whose page was replaced.
    private Node _pointerHolder;
    private Node _focusHolder;

    // Set while focus is in a frame: this document's window has had its blur and gets focus again when focus comes back to it.
    private bool _windowLeftForFrame;

    // Set on a frame's page while its embedder moves focus with Tab: navigation then leaves the document instead of wrapping.
    private bool _inFrameTab;
    private bool _leftByTab;

    /// <summary>
    /// The interactive page that shows the document of an <c>iframe</c>, <c>object</c> or <c>embed</c> element, so a host can attach listeners
    /// in it, move its focus or read its state. It exists once the element has been painted at its current size. For a frame the
    /// <see cref="HtmlPageOptions.FrameHost"/> supplies, this is the host's page.
    /// </summary>
    /// <param name="element">The element in this page's document.</param>
    /// <param name="page">Receives the frame's page.</param>
    /// <returns>False when the element shows no HTML document, has not been painted yet, or its content changed size since.</returns>
    public bool TryGetFramePage(Node element, out InteractivePage? page)
    {
        FlushPending();
        page = null;
        if (element.IsNull || _page.Styled.Frames is not { } frames)
        {
            return false;
        }

        StyledNode node = _page.Styled.FindBySource(element.Index);
        return !node.IsNull && ((_options.FrameHost is not null && TryLiveFrameOf(node, out page)) || frames.TryFindLive(node, out page));
    }

    /// <summary>
    /// Tells the page that what an <c>iframe</c>, <c>object</c> or <c>embed</c> element shows has changed: the page of
    /// <see cref="HtmlPageOptions.FrameHost"/> repainted itself, was replaced, appeared or went away. The next
    /// <c>Repaint</c> shows it, painting no more of the page than it has to; nothing is laid out.
    /// </summary>
    /// <param name="element">The frame's element. One that was removed, or is no frame, is ignored.</param>
    /// <returns><see cref="InputOutcome.Relaid"/> (paint again), or <see cref="InputOutcome.None"/> when the element was ignored.</returns>
    public InputOutcome InvalidateFrame(Node element)
    {
        if (element.IsNull)
        {
            return InputOutcome.None;
        }

        StyledNode node = _page.Styled.FindBySource(Renode(element).Index);
        if (node.IsNull || node.Replaced != ReplacedKind.Embedded || !_page.Styled.IsAttached(node.Index))
        {
            return InputOutcome.None;
        }

        // The frames a list shows are painted again by the next repaint, and one it does not show because of its box or style is painted
        // when that changes. Only an element that was painted without a document has to be come to again, by a full paint.
        if (_repaintPainter is null || _repaintPainter.MissedFrameOf(node.Index))
        {
            _repaintList = null;
        }

        _repaintPainter?.FrameAnnounced(node.Index);
        _generation++;
        return InputOutcome.Relaid;
    }

    /// <summary>
    /// Sets the internal layout intrinsic size of an <c>iframe</c> (CSS Sizing 4 §5.3): the size of the document it shows, which a host that runs
    /// frames itself reports once that document opted in with <c>&lt;meta name="responsive-embedded-sizing"&gt;</c> (§5.3.1). Layout uses the
    /// dimension the element's <c>frame-sizing</c> names in place of the frame's natural 300 by 150; with <c>frame-sizing: auto</c> (the initial
    /// value) the size is only kept. CSS sizes and the <c>width</c> and <c>height</c> attributes still come first. Only the element's box is laid out again.
    /// </summary>
    /// <remarks>
    /// The host decides what may be reported: the engine does not see the frame's document, so it checks neither the opt-in nor its origin list.
    /// Call with two nulls when the size is to be forgotten. The size stays with the element while it is in the document, over rebuilds of the
    /// page; of at most 4096 elements. For frames the engine shows itself (<c>srcdoc</c>, <c>IResourceResolver.TryGetDocument</c>) nothing needs to be called.
    /// </remarks>
    /// <param name="element">The <c>iframe</c> element, a node of the page's document. Any other element, or the null node, changes nothing.</param>
    /// <param name="width">The width in CSS px of the frame document's scrolling area, 0 or more (capped at 100,000); null for none.</param>
    /// <param name="height">The height, likewise.</param>
    /// <param name="cancellationToken">Cancels the layout.</param>
    /// <returns><see cref="InputOutcome.Relaid"/> when the layout was updated.</returns>
    /// <exception cref="ArgumentOutOfRangeException">A size is negative or not a finite number.</exception>
    public InputOutcome SetFrameContentSize(Node element, double? width, double? height, CancellationToken cancellationToken = default)
    {
        double w = FrameDimension(width, nameof(width)), h = FrameDimension(height, nameof(height));
        if (element.IsNull)
        {
            return InputOutcome.None;
        }

        InputOutcome outcome = FlushStates(cancellationToken);
        element = Renode(element);
        if (element.IsNull || element.Namespace != ElementNamespace.Html || element.LocalName != "iframe"
            || !_page.NestedFrames.SetHostSize(element.Index, w, h))
        {
            return outcome;
        }

        StyledNode node = _page.Styled.FindBySource(element.Index);
        if (node.IsNull || !_page.Styled.IsAttached(node.Index) || node.Values.Ext.FrameSizing == 0)
        {
            return outcome;
        }

        _page.RelayoutReplaced(node.Index, cancellationToken);
        _generation++;
        _visualEvents++;
        _hits.Invalidate();
        SettleContainers(cancellationToken);
        return outcome | InputOutcome.Relaid | ClampScrollPositions();
    }

    /// <summary>
    /// Locks the initial containing block of this page at its present size, as for the document of a responsively sized <c>iframe</c>
    /// (CSS Sizing 4 §5.3.1): later viewport sizes move the edges of the frame and its scrollbars, while percentages of the initial containing
    /// block stay as they were, so a frame grown to its content does not grow the content again. A host calls it after the first layout of a
    /// document that opted in. Calls after the first change nothing; the lock ends with the page (a new document gets a new page).
    /// </summary>
    /// <param name="cancellationToken">Cancels the flush of pending changes.</param>
    public void LockInitialContainingBlock(CancellationToken cancellationToken = default)
    {
        FlushStates(cancellationToken);
        if (_options.LockedIcb is not null)
        {
            return;
        }

        HtmlPageOptions options = _options.WithEnvironmentValues(_options.Environment);
        options.LockedIcb = _page.InitialContainingBlock();
        _options = options;
        _page.Lock(options);
    }

    /// <summary>
    /// How far this page's content reaches from the top left of its canvas, in CSS px: the right and bottom edges of the root element's
    /// box and of what overflows it, whatever the viewport's size. A host reports it to the embedding page for a responsively sized
    /// <c>iframe</c> (CSS Sizing 4 §5.3.1, <see cref="SetFrameContentSize"/>).
    /// </summary>
    /// <param name="cancellationToken">Cancels the flush of pending changes.</param>
    /// <returns>The width and height, rounded up to whole px; zeros for a page with no boxes.</returns>
    public (double Width, double Height) ContentExtent(CancellationToken cancellationToken = default)
    {
        FlushStates(cancellationToken);
        return _page.ContentExtent();
    }

    private static double FrameDimension(double? value, string name)
    {
        if (value is not { } v)
        {
            return double.NaN;
        }

        if (!double.IsFinite(v) || v < 0)
        {
            throw new ArgumentOutOfRangeException(name, v, "A frame size is a finite number of CSS px, 0 or more.");
        }

        return Math.Min(v, 100_000);
    }

    // The page that takes input for a frame's element now.
    private bool TryLiveFrameOf(StyledNode node, out InteractivePage? frame)
    {
        frame = null;
        if (node.Replaced != ReplacedKind.Embedded || !_page.Styled.IsAttached(node.Index))
        {
            return false;
        }

        Fragment f = _page.Fragments.FragmentOf(_page.Boxes.PrincipalBox(node));
        if (f.IsNull)
        {
            return false;
        }

        Insets b = f.Border, p = f.Padding;
        return _page.NestedFrames.TryGetLive(node, f.BorderBox.Width - b.Horizontal - p.Horizontal, f.BorderBox.Height - b.Vertical - p.Vertical, out frame);
    }

    // A page that no element shows any more is not held for the pointer or the keyboard until the next input asks.
    private void ReleaseGoneFrames()
    {
        if (_pointerFrame is not null && IsGone(_pointerFrame, _pointerHolder))
        {
            _pointerFrame = null;
        }

        if (_focusFrame is not null && IsGone(_focusFrame, _focusHolder))
        {
            _focusFrame = null;
        }
    }

    private bool IsGone(InteractivePage frame, Node holder) =>
        _page.Styled.Frames is not { } frames || (!frames.Holds(frame) && !(frames.Full && StillShows(frame, holder)));

    private bool StillShows(InteractivePage frame, Node holder)
    {
        Node now = Renode(holder);
        if (now.IsNull)
        {
            return false;
        }

        StyledNode node = _page.Styled.FindBySource(now.Index);
        return !node.IsNull && TryLiveFrameOf(node, out InteractivePage? shown) && ReferenceEquals(shown, frame);
    }

    // The frame that has keyboard focus, forgotten (and not called again) once its element no longer shows it.
    private InteractivePage? FocusedFrame()
    {
        if (_focusFrame is not null && !StillShows(_focusFrame, _focusHolder))
        {
            _focusFrame = null;
        }

        return _focusFrame;
    }

    // Sequential navigation reached a frame's element: focus goes to the first (or last) stop of its document, or to the document itself.
    private bool TryTabIntoFrame(Node holder, bool forward, CancellationToken ct, out InputOutcome outcome)
    {
        outcome = InputOutcome.None;
        if (holder.IsNull)
        {
            return false;
        }

        StyledNode node = _page.Styled.FindBySource(holder.Index);
        if (node.IsNull || !TryLiveFrameOf(node, out InteractivePage? frame))
        {
            return false;
        }

        _navigationStart = default;
        outcome = SetFocus(default, FocusReason.Keyboard, scroll: false) | ScrollIntoViewCore(holder) | InputOutcome.FocusChanged;
        _focusFrame = frame;
        _focusHolder = holder;
        LeaveWindowForFrame();
        if (!ReferenceEquals(_focusFrame, frame))
        {
            // A listener of the window took the focus elsewhere.
            return true;
        }

        frame!._windowLeftForFrame = false;
        frame.Blur(ct);
        frame._navigationStart = default;
        frame._pageBlurred = false;
        frame._windowLeftForFrame = true;
        frame.ReturnToWindow();
        frame._inFrameTab = true;
        try
        {
            outcome |= FromFrame(frame.MoveFocus(forward, ct));
        }
        finally
        {
            frame._inFrameTab = false;
        }

        outcome |= FlushStates(ct);
        return true;
    }

    /// <summary>
    /// Makes the frames ask the host for their documents again. A frame whose document the resolver did not have when it was first shown
    /// stays empty while its address and size stay the same; a host that fetches documents asynchronously calls this when one has arrived
    /// (or changed). Frames inside frames are included.
    /// </summary>
    /// <param name="address">The address of the document that arrived, as the resolver was asked for it (the <c>src</c> or <c>data</c> resolved against the page's address, fragment ignored); null reloads every frame. Frames shown from <c>srcdoc</c> are kept unless <paramref name="address"/> is null.</param>
    /// <returns><see cref="InputOutcome.Relaid"/> when a frame was reset (paint the page again), otherwise <see cref="InputOutcome.None"/>.</returns>
    /// <remarks>Call on the page's thread. A frame whose height follows its document (<c>responsive-embedded-sizing</c>) takes the new height at the next relayout. Pages for the frames that are reset are made again, so state the host kept on them (listeners, focus, scroll) is lost.</remarks>
    public InputOutcome ReloadFrames(string? address = null)
    {
        FlushPending();
        if (_page.Styled.Frames is not { } frames || !frames.Reload(address))
        {
            return InputOutcome.None;
        }

        _pointerFrame = null;
        ReleaseGoneFrames();
        _repaintList = null;
        _generation++;
        return InputOutcome.Relaid;
    }

    /// <summary>
    /// Lets go of the pages shown in this page's <c>iframe</c>, <c>object</c> and <c>embed</c> elements, at every depth, and of the pointer
    /// and focus frame among them. For a page a host keeps after it stopped being shown (a removed frame a script still holds), which would
    /// otherwise keep every page painted inside it in memory.
    /// </summary>
    /// <remarks>
    /// The page stays usable and answers layout queries as before. Documents the engine made for frames are disposed, and their scroll, focus
    /// and form state is lost; pages of <see cref="HtmlPageOptions.FrameHost"/> are only forgotten and stay the host's. When the page is
    /// painted again its frames are loaded, or asked of the host, again. <see cref="Dispose"/> lets go of them too.
    /// </remarks>
    public void ReleaseNestedPages()
    {
        _pointerFrame = null;
        _focusFrame = null;
        if (_page.Styled.Frames is not { } frames)
        {
            return;
        }

        frames.Release();
        _repaintList = null;
        _generation++;
    }

    // The frame under a viewport point: its page, the point in the frame's viewport, and the element of this page that holds it.
    private bool TryFrameAt(double x, double y, out InteractivePage? frame, out double originX, out double originY, out Node holder, out int fragment)
    {
        frame = null;
        originX = originY = 0;
        holder = default;
        fragment = -1;
        // A frame inserted since the page was built has nothing that shows it yet: a paint would, and input does not wait for one.
        if (!_page.Styled.HasEmbedded || !_hits.HitTest(x, y, out HitResult hit))
        {
            return false;
        }

        NestedFrames frames = _page.NestedFrames;
        StyledNode el = hit.Element;
        Fragment f = hit.Fragment;
        if (el.IsNull || el.Replaced != ReplacedKind.Embedded || f.IsNull || f.Kind != FragmentKind.Box)
        {
            return false;
        }

        Rect bb = f.BorderBox;
        Insets b = f.Border, p = f.Padding;
        double w = bb.Width - b.Horizontal - p.Horizontal, h = bb.Height - b.Vertical - p.Vertical;
        originX = b.Left + p.Left;
        originY = b.Top + p.Top;
        double cx = hit.LocalX - originX, cy = hit.LocalY - originY;
        if (cx < 0 || cy < 0 || cx >= w || cy >= h || !frames.TryGetLive(el, w, h, out frame))
        {
            return false;
        }

        // The origin is where the frame's viewport starts in this page's viewport.
        originX = x - cx;
        originY = y - cy;
        holder = hit.Node;
        fragment = f.Index;
        return true;
    }

    // What the host must do after a frame changed: paint again (the frame is painted into this page's list, which has no patching for it).
    private InputOutcome FromFrame(InputOutcome inner)
    {
        InputOutcome outcome = inner & (InputOutcome.DefaultPrevented | InputOutcome.FocusChanged);
        if ((inner & ~(InputOutcome.DefaultPrevented | InputOutcome.FocusChanged)) != 0 || (inner & InputOutcome.FocusChanged) != 0)
        {
            outcome |= InputOutcome.Relaid;
            _generation++;
        }

        return outcome;
    }

    // Pointer input that lands in a frame (or continues a press that began in one). Returns false when this page handles it itself.
    private bool TryRoutePointerToFrame(in PointerInput input, CancellationToken ct, out InputOutcome outcome)
    {
        outcome = InputOutcome.None;
        InteractivePage? frame = null;
        double ox = 0, oy = 0;
        Node holder = default;
        if (_pointerFrame is not null && !StillShows(_pointerFrame, _pointerHolder))
        {
            _pointerFrame = null;
        }

        bool inside = input.Action != PointerAction.Leave && TryFrameAt(input.X, input.Y, out frame, out ox, out oy, out holder, out _);
        if (!inside && _pointerFrame is not null && input.Buttons != MouseButtons.None && input.Action is PointerAction.Move or PointerAction.Up or PointerAction.Cancel)
        {
            // A press that began in a frame keeps its pointer until release, as a captured pointer does.
            frame = _pointerFrame;
            ox = _frameOriginX;
            oy = _frameOriginY;
            inside = true;
        }

        if (!inside)
        {
            if (_pointerFrame is not null)
            {
                outcome |= FromFrame(_pointerFrame.HandlePointer(input with { Action = PointerAction.Leave }, ct));
                _pointerFrame = null;
            }

            return false;
        }

        if (_pointerFrame is not null && !ReferenceEquals(_pointerFrame, frame))
        {
            outcome |= FromFrame(_pointerFrame.HandlePointer(input with { Action = PointerAction.Leave }, ct));
        }

        _pointerFrame = frame;
        if (!holder.IsNull)
        {
            _pointerHolder = holder;
        }

        _frameOriginX = ox;
        _frameOriginY = oy;
        _lastX = input.X;
        _lastY = input.Y;
        _lastButtons = input.Buttons;
        _lastModifiers = input.Modifiers;
        _lastTime = input.Time;
        _havePointer = true;
        _lastInputWasPointer = true;
        if (!holder.IsNull)
        {
            // The frame's element is what the pointer is over in this document.
            outcome |= SetHovered(holder, in input);
        }

        PointerInput inner = input with { X = input.X - ox, Y = input.Y - oy };
        // A mouse or a pen gives the frame the focus with its press, a finger with the release that makes a tap. The frame's page takes it after
        // its mousedown listeners ran, unless one of them cancelled the press.
        bool takesFocus = IsTouch(in input) ? input.Action == PointerAction.Up && frame!.TapPending(in inner) : input.Action == PointerAction.Down;
        frame!._pressEmbedder = takesFocus ? this : null;
        try
        {
            outcome |= FromFrame(frame.HandlePointer(in inner, ct));

            // A press that ended before any mouse event (on a scrollbar or a media control of the frame) moves the focus all the same.
            if (frame._pressEmbedder is not null)
            {
                frame.TakeFocusFromEmbedder(ct);
                frame.ReturnToWindow();
            }
        }
        finally
        {
            frame._pressEmbedder = null;
        }

        outcome |= _enterOutcome;
        _enterOutcome = InputOutcome.None;
        ReleaseDefaultPrevented = frame.ReleaseDefaultPrevented;
        return true;
    }

    // The page that routed a press here, until this page (or a frame inside it) knows whether the press is cancelled.
    private InteractivePage? _pressEmbedder;
    private InputOutcome _enterOutcome;

    // The press was not cancelled: the documents around this one, outermost first, give it the focus.
    private void TakeFocusFromEmbedder(CancellationToken ct)
    {
        if (_pressEmbedder is { } embedder)
        {
            _pressEmbedder = null;
            embedder.TakeFocusFromEmbedder(ct);
            embedder.EnterFrame(this, ct);
        }
    }

    private void LeaveFocusWithEmbedder()
    {
        for (InteractivePage page = this; page._pressEmbedder is { } embedder; page = embedder)
        {
            page._pressEmbedder = null;
        }
    }

    // Focus moves into a frame by a press: nothing in this document keeps it.
    private void EnterFrame(InteractivePage frame, CancellationToken ct)
    {
        if (ReferenceEquals(_focusFrame, frame))
        {
            return;
        }

        // Coming from another frame, this window stays without focus.
        bool away = _windowLeftForFrame;
        _windowLeftForFrame = false;
        _enterOutcome |= Focus(default(Node), FocusReason.PointingDevice, false, ct);
        _focusFrame = frame;
        _focusHolder = _pointerHolder;
        _windowLeftForFrame = away;

        // The frame's window gets the focus once the press is known to stop in its document (see ReturnToWindow).
        frame._windowLeftForFrame = true;
        LeaveWindowForFrame();
    }

    /// <summary>
    /// Takes the keyboard focus away from the document in a frame of this page, for a host whose script moved the focus to another document. The
    /// frame's page fires <c>blur</c> and <c>focusout</c> at its focused element and <c>blur</c> at its window, at every depth of nesting. Elements
    /// of this page fire nothing.
    /// </summary>
    /// <param name="windowTakesFocus">True when the focus comes to this document (<c>window.focus()</c> on it): its window then fires <c>focus</c>.
    /// False when it goes elsewhere, such as to another frame: this window stays without focus until something here takes it.</param>
    /// <param name="cancellationToken">Cancels a restyle that follows.</param>
    /// <returns>What happened; <see cref="InputOutcome.None"/> when no frame of this page has the focus.</returns>
    /// <exception cref="OperationCanceledException">Cancelled while restyling.</exception>
    /// <remarks><see cref="Focus(Node, FocusReason, bool, CancellationToken)"/> does this by itself for an element of this page.</remarks>
    public InputOutcome DropFrameFocus(bool windowTakesFocus, CancellationToken cancellationToken = default)
    {
        FlushPending();
        if (FocusedFrame() is null)
        {
            return InputOutcome.None;
        }

        bool away = _windowLeftForFrame;
        _windowLeftForFrame = windowTakesFocus && away;
        InputOutcome outcome = LeaveFrameFocus(cancellationToken);
        _windowLeftForFrame = !windowTakesFocus && away;
        return outcome | FlushStates(cancellationToken);
    }

    // Whether releasing this contact now would be a tap, followed by the legacy mouse events.
    private bool TapPending(in PointerInput p) => _touchMouse && FindSlot(EffectivePointerId(in p)) is { Moved: false, Panning: false };

    // A wheel turn over a frame goes to it first; what it cannot scroll (it is at its end) scrolls this document, which gets no wheel event.
    private bool TryRouteWheelToFrame(in WheelInput input, CancellationToken ct, out InputOutcome outcome)
    {
        outcome = InputOutcome.None;
        if (!TryFrameAt(input.X, input.Y, out InteractivePage? frame, out double ox, out double oy, out _, out int fragment))
        {
            return false;
        }

        WheelInput inner = input with { X = input.X - ox, Y = input.Y - oy };
        InputOutcome o = frame!.HandleWheel(in inner, ct);
        outcome = FromFrame(o);
        if ((o & (InputOutcome.Scrolled | InputOutcome.DefaultPrevented)) != 0 || input.HostConsumed)
        {
            return true;
        }

        double dx = ToPixels(input.DeltaX, input.Mode, _options.ViewportWidth);
        double dy = ToPixels(input.DeltaY, input.Mode, _options.ViewportHeight);
        if ((input.Modifiers & KeyModifiers.Shift) != 0 && dx == 0)
        {
            dx = dy;
            dy = 0;
        }

        // CSS Overscroll Behavior 1 §3: a framed document whose root contains its scrolling passes nothing on to the page around it.
        ref readonly ComputedValues root = ref frame._page.Boxes.Root.Values;
        dx = root.OverscrollX is OverscrollKind.Contain or OverscrollKind.None ? 0 : dx;
        dy = root.OverscrollY is OverscrollKind.Contain or OverscrollKind.None ? 0 : dy;
        _lastTime = input.Time;
        bool wasDeferred = DeferScrollEvents;
        DeferScrollEvents = wasDeferred || input.Mode != WheelDeltaMode.Pixel;
        bool moved = ScrollChain(fragment, dx, dy);
        DeferScrollEvents = wasDeferred;
        if (moved)
        {
            outcome |= InputOutcome.Scrolled | RefreshHover();
        }

        outcome |= FlushStates(ct);
        return true;
    }

    // Keys go to the frame that has focus.
    private bool TryRouteKeyToFrame(in KeyInput input, CancellationToken ct, out InputOutcome outcome)
    {
        outcome = InputOutcome.None;
        if (!_focused.IsNull || FocusedFrame() is not { } frame)
        {
            return false;
        }

        bool tab = input.Down && input.Key == "Tab" && (input.Modifiers & (KeyModifiers.Control | KeyModifiers.Alt | KeyModifiers.Meta)) == 0;
        frame._inFrameTab = tab;
        frame._leftByTab = false;
        try
        {
            outcome = FromFrame(frame.HandleKey(in input, ct));
        }
        finally
        {
            frame._inFrameTab = false;
        }

        if (tab && frame._leftByTab && ReferenceEquals(_focusFrame, frame))
        {
            outcome |= LeaveFrameByTab((input.Modifiers & KeyModifiers.Shift) == 0, ct);
        }

        return true;
    }

    // Focus given to an element of this document takes it from a frame.
    private InputOutcome LeaveFrameFocus(CancellationToken ct)
    {
        InputOutcome outcome = InputOutcome.None;
        if (FocusedFrame() is { } frame)
        {
            _focusFrame = null;

            // The frame's window had the focus unless a frame inside it did; that one's is then left by the Blur below.
            bool windowHadFocus = !frame._windowLeftForFrame && !frame._pageBlurred;
            frame._windowLeftForFrame = false;
            InputOutcome inner = frame.Blur(ct);
            if (windowHadFocus)
            {
                frame.FireWindowFocus("blur", _lastTime);
                inner |= frame.FlushStates(ct);
            }

            outcome = FromFrame(inner);
        }

        ReturnToWindow();
        return outcome;
    }

    // HTML §6.6.4 focus update steps: the focus chain of an element in a frame runs through the frame's document, not this window, so this
    // window loses focus when focus moves into a frame and takes it back when focus returns.
    private void LeaveWindowForFrame()
    {
        if (!_windowLeftForFrame)
        {
            _windowLeftForFrame = true;
            FireWindowFocus("blur", _lastTime);
        }
    }

    private void ReturnToWindow()
    {
        if (_windowLeftForFrame)
        {
            _windowLeftForFrame = false;
            FireWindowFocus("focus", _lastTime);
        }
    }

    private InputOutcome AdvanceFrames(double nowMs, CancellationToken ct)
    {
        if (_page.Styled.Frames is not { } frames)
        {
            return InputOutcome.None;
        }

        InputOutcome inner = frames.Advance(nowMs, ct);
        if (inner == InputOutcome.None)
        {
            return inner;
        }

        _generation++;
        return InputOutcome.Animated | InputOutcome.Relaid;
    }

    // Called after the frames advanced.
    private bool FramesMovedBoxes()
    {
        if (_page.Styled.Frames is { } frames)
        {
            foreach (KeyValuePair<int, InteractivePage> live in frames.LivePages)
            {
                if (live.Value.LastAdvanceMovedBoxes)
                {
                    return true;
                }
            }
        }

        return false;
    }

    private bool FramesAnimating => _page.Styled.Frames is { } frames && frames.IsAnimating;
}
