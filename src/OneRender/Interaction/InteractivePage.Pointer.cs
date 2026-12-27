using OneRender.Tree;
using OneRender.Style;
using RecursiveAI.OneHtml;

namespace OneRender.Interaction;

public sealed partial class InteractivePage
{
    // Clicks get an event object of their own: the pointerup that precedes a click keeps its state (a host reading it after the click ran
    // must not see the click's cancellation on it).
    private PointerEvent _pc = null!;
    // One pooled event object per event type, so an event kept past its dispatch (a host reading defaultPrevented once the input call has
    // returned) is not overwritten by a different type fired later in the same call.
    private readonly MouseEvent[] _meByType = new MouseEvent[8];
    private readonly PointerEvent[] _peByType = new PointerEvent[12];
    private WheelEvent _we = null!;
    private KeyboardEvent _ke = null!;
    private KeyboardEvent _kp = null!;
    private FocusEvent _fe = null!;
    private DomEvent _se = null!;

    private double _lastX;
    private double _lastY;
    private bool _havePointer;
    private bool _suppressMouse;
    private MouseButtons _lastButtons;
    private KeyModifiers _lastModifiers;
    private double _lastTime;

    private readonly Node[] _downTarget = new Node[5];
    private int _clickCount;
    private int _lastDownButton = -1;
    private double _lastDownTime;
    private double _lastDownX;
    private double _lastDownY;
    private Node _lastDownNode;

    private Node[] _chainOld = new Node[32];
    private Node[] _chainNew = new Node[32];

    private void InitEvents()
    {
        _pc = new PointerEvent("click", true, true);
        for (int i = 0; i < _meByType.Length; i++)
        {
            _meByType[i] = new MouseEvent("mousemove", true, true);
        }

        for (int i = 0; i < _peByType.Length; i++)
        {
            _peByType[i] = new PointerEvent("pointermove", true, true);
        }

        _we = new WheelEvent();
        _ke = new KeyboardEvent("keydown");
        _kp = new KeyboardEvent("keypress");
        _fe = new FocusEvent("focus");
        _se = new DomEvent("scroll");
        InitEditing();
        InitPointers();
    }

    /// <summary>
    /// Handles a pointer input: it finds the element under the pointer, fires the pointer and compatibility mouse events with the
    /// boundary events (<c>over</c>, <c>out</c>, <c>enter</c>, <c>leave</c>) when the hovered element changes, <c>click</c>,
    /// <c>dblclick</c>, <c>auxclick</c> and <c>contextmenu</c> after a release, and runs the default actions: pressing focuses the nearest
    /// focusable ancestor (or clears focus), a finger only once it has tapped, and hover and active states follow the pointer.
    /// </summary>
    /// <param name="input">The input; positions are viewport CSS px and times the host's clock in milliseconds.</param>
    /// <param name="cancellationToken">Cancels a restyle that follows.</param>
    /// <returns>What happened, so the host knows what to repaint.</returns>
    /// <exception cref="OperationCanceledException">Cancelled while restyling.</exception>
    public InputOutcome HandlePointer(in PointerInput input, CancellationToken cancellationToken = default)
    {
        if (input.Action != PointerAction.Cancel || input.X != 0 || input.Y != 0)
        {
            return HandlePointerCore(in input, cancellationToken);
        }

        // A cancel carries no position of its own: the event reports where the pointer last was (Pointer Events §4.1.2).
        FlushPending();
        PointerSlot? known = FindSlot(EffectivePointerId(in input));
        PointerInput located = known is { IsTouch: true } ? input with { X = known.TouchX, Y = known.TouchY } : input with { X = _lastX, Y = _lastY };
        return HandlePointerCore(in located, cancellationToken);
    }

    /// <summary>
    /// True when a listener of the page, or of a document in one of its frames, canceled the <c>pointerup</c>, <c>mouseup</c> or tap
    /// <c>mouseup</c> of the last <see cref="HandlePointer"/>; false after any other input. Cancelling these stops nothing in the
    /// engine, so it is not part of the outcome; a host with a default action of its own on a release asks here.
    /// </summary>
    public bool ReleaseDefaultPrevented { get; private set; }

    private InputOutcome HandlePointerCore(in PointerInput input, CancellationToken cancellationToken)
    {
        _holdReplaced++;
        try
        {
            InputOutcome body = HandlePointerBody(in input, cancellationToken);
            SyncScrollControls(cancellationToken);
            return body | TakeControlsOutcome();
        }
        finally
        {
            if (--_holdReplaced == 0 && _events.Depth == 0)
            {
                _replacedInDispatch.Clear();
            }
        }
    }

    private InputOutcome HandlePointerBody(in PointerInput input, CancellationToken cancellationToken)
    {
        FlushPending();
        ReleaseDefaultPrevented = false;
        if (TryRoutePointerToFrame(in input, cancellationToken, out InputOutcome framed))
        {
            return framed | FlushStates(cancellationToken);
        }

        _lastX = input.X;
        _lastY = input.Y;
        _lastButtons = input.Buttons;
        _lastModifiers = input.Modifiers;
        _lastTime = input.Time;
        _havePointer = input.Action != PointerAction.Leave;
        _lastInputWasPointer = true;
        // HTML §6.11: a press on a draggable element or a selection may become a drag, and a running drag takes all pointer input.
        InputOutcome dragOutcome = InputOutcome.None;
        if ((_dragPending || _drag is not null) && DragPointer(in input, cancellationToken, ref dragOutcome))
        {
            return framed | dragOutcome | FlushStates(cancellationToken);
        }

        InputOutcome outcome = framed | dragOutcome | (_dragEdit ? EditPointerDrag(in input) : InputOutcome.None) | (_hostDrag ? HostPointerDrag(in input) : InputOutcome.None) | (_pageDrag ? PagePointerDrag(in input) : InputOutcome.None);
        if (_barDrag.Active)
        {
            outcome |= ContinueBarDrag(in input);
        }

        if (_resizeDrag.Active)
        {
            // A resize in progress takes every pointer input: the page hears nothing until the release.
            return outcome | ResizeStep(in input, cancellationToken) | FlushStates(cancellationToken);
        }

        Node target = default;
        int hitFragment = -1;
        int hitGeneration = _generation;
        HitResult hit = default;
        bool found = false;
        if (input.Action != PointerAction.Leave && _hits.HitTest(input.X, input.Y, out hit))
        {
            target = hit.Node;
            hitFragment = hit.Fragment.IsNull ? -1 : hit.Fragment.Index;
            found = true;
        }

        if (input.Action == PointerAction.Down && input.Button == 0 && hitFragment >= 0 && ResizePress(in input, hitFragment))
        {
            return outcome | FlushStates(cancellationToken);
        }

        _mediaTookInput = false;
        outcome |= MediaPointer(in input, found, in hit);
        if (_mediaTookInput)
        {
            // The element still takes the focus from a press on its controls (not from one on a menu risen over something else); no listener hears of the press.
            if (input.Action == PointerAction.Down && input.Button == 0 && !target.IsNull && IsMediaTag(target))
            {
                outcome |= LeaveFrameFocus(cancellationToken);
                outcome |= SetFocus(FocusableAncestorOrSelf(Renode(target)), FocusReason.PointingDevice, scroll: false);
            }

            return outcome | FlushStates(cancellationToken);
        }

        // Pointer Events §4.1.3: pending capture is processed before the pointer event fires, and a captured pointer's events go to the
        // capturing element instead of the hit-test result (so the boundary events below treat the capture target as what the pointer is over).
        PointerSlot? slot = SlotFor(in input);
        Node realHit = target;
        if (slot is not null && input.Action != PointerAction.Leave)
        {
            outcome |= ProcessPendingCapture(slot, in input);
            if (slot.HasTarget)
            {
                target = Renode(slot.Target);
                hitFragment = -1;
            }
            else
            {
                target = Renode(target);
            }
        }
        else if (slot is not null && slot.HasTarget)
        {
            // A captured pointer that leaves the viewport is still over the capturing element.
            return outcome | FlushStates(cancellationToken);
        }

        TrackTouch(slot, target, in input);
        if (input.NotPrimary)
        {
            return outcome | HandleSecondaryPointer(slot, target, in input) | FlushStates(cancellationToken);
        }

        bool touch = IsTouch(in input);

        if (touch && slot is { Panning: true } && input.Action != PointerAction.Down)
        {
            // The browser took this contact over to scroll: the page hears nothing more of it (Pointer Events §10, pointercancel).
            return outcome | ContinueTouchPan(slot, in input) | FlushStates(cancellationToken);
        }

        if (input.Action == PointerAction.Down && input.Button == 0 && _page.Boxes.ViewportBars != 0)
        {
            // The viewport's scrollbar belongs to the window, not to the page: no events reach the document.
            InputOutcome onBar = ScrollbarPress(in input, -1, out bool onViewportBar);
            if (onViewportBar)
            {
                return outcome | onBar | FlushStates(cancellationToken);
            }
        }

        if (target.IsNull)
        {
            // Outside the viewport (or nothing to hit): the pointer is no longer over any element.
            outcome |= SetHovered(default, in input);
            if (input.Action is PointerAction.Up or PointerAction.Cancel)
            {
                outcome |= FinishPress(in input, default);
                EndContact(slot, in input);
            }

            return outcome | FlushStates(cancellationToken);
        }

        if (!touch || input.Action == PointerAction.Down || input.Action == PointerAction.Move)
        {
            // A touch contact produces pointer events only while it lasts; its compatibility mouse events follow the tap (Pointer Events §11.3).
            outcome |= SetHovered(target, in input, touch ? HoverEvents.Pointer : HoverEvents.Both);
        }

        Node current = Renode(target);
        if (!current.Equals(target))
        {
            // A boundary listener committed: the hit belongs to the earlier numbering, so its fragment is no longer meaningful.
            target = current;
            hitFragment = -1;
            if (target.IsNull)
            {
                // The element under the pointer left the document; the next move hits whatever is there now.
                return outcome | FlushStates(cancellationToken);
            }
        }

        if (!_dragRange.IsNull)
        {
            outcome |= ContinueRangeDrag(in input, cancellationToken);
        }

        switch (input.Action)
        {
            case PointerAction.Move:
                // Pointer Events 3 §4.1.2: pointerrawupdate carries each raw position change, ahead of the pointermove that the frame coalesces
                // them into. It is only built when something on the path listens.
                if (HasListenerAlongPath(target, "pointerrawupdate"))
                {
                    FirePointerOnly("pointerrawupdate", true, false, target, in input, default);
                }

                if (touch)
                {
                    if (slot is not null && TryStartTouchPan(slot, target, in input, ref outcome))
                    {
                        break;
                    }

                    FirePointerOnly("pointermove", true, true, target, in input, default);
                    if (!FireTouch("touchmove", slot, in input) && slot is not null)
                    {
                        slot.PanBlocked = true;
                    }
                }
                else
                {
                    FirePair("pointermove", "mousemove", true, true, target, in input, 0, default);
                }

                outcome |= HighlightUnderPointer(target, cancellationToken);
                break;
            case PointerAction.Down:
                outcome |= CloseDropdownOnOutsidePress(target, cancellationToken);
                outcome |= ClosePickerOnOutsidePress(target, in input, cancellationToken);
                outcome |= PointerDown(target, in input);
                if (touch && slot is not null)
                {
                    if (!FireTouch("touchstart", slot, in input))
                    {
                        // Touch Events §4.1: a canceled touchstart keeps the browser's gestures and the legacy mouse events away.
                        slot.PanBlocked = true;
                        slot.TouchCanceled = true;
                        _touchMouse = false;
                    }

                    slot.DownX = slot.LastX = input.X;
                    slot.DownY = slot.LastY = input.Y;
                    slot.Panning = false;
                    slot.Allowed = EffectiveTouchAction(target);
                }

                if (input.Button == 0 && (outcome & InputOutcome.DefaultPrevented) == 0 && hitFragment >= 0)
                {
                    // Showing the hover above may have laid the page out again: the fragment is then looked for again.
                    if (_generation != hitGeneration)
                    {
                        hitFragment = _hits.HitTest(input.X, input.Y, out HitResult moved) && !moved.Fragment.IsNull ? moved.Fragment.Index : -1;
                    }

                    if (hitFragment >= 0)
                    {
                        outcome |= ScrollbarPress(in input, hitFragment, out _);
                    }
                }

                break;
            case PointerAction.Up:
                outcome |= PointerUp(target, realHit, slot, touch, in input);
                break;
            case PointerAction.Cancel:
                FirePointerOnly("pointercancel", true, false, target, in input, default);
                FireTouch("touchcancel", slot, in input);
                outcome |= FinishPress(in input, target);
                _suppressMouse = false;
                outcome |= ReleaseImplicitCapture(slot, touch ? default : realHit, in input);
                if (touch)
                {
                    outcome |= SetHovered(default, in input, HoverEvents.Pointer);
                    _touchMouse = false;
                }

                EndContact(slot, in input);
                break;
        }

        return outcome | FlushStates(cancellationToken);
    }

    // Pointer Events 3, touch-action: the touch-action values from the target up to its nearest scroll container (the element that has a default
    // touch behavior), each intersected with the one below it. The page itself is the last stop when no container scrolls.
    private TouchActionKinds EffectiveTouchAction(Node target)
    {
        TouchActionKinds allowed = TouchActionKinds.Auto;

        // A slider keeps the finger along its own axis: only a drag across it scrolls the page, as in Chrome.
        if (IsRange(target))
        {
            StyledNode slider = _page.Styled.FindBySource(target.Index);
            allowed = !slider.IsNull && slider.Values.WritingMode != Style.WritingModeKind.HorizontalTb
                ? TouchActionKinds.PanLeft | TouchActionKinds.PanRight
                : TouchActionKinds.PanUp | TouchActionKinds.PanDown;
        }

        for (Node n = target; !n.IsNull && n.IsElement; n = n.FlatParent)
        {
            StyledNode s = _page.Styled.FindBySource(n.Index);
            if (s.IsNull)
            {
                continue;
            }

            Box box = _page.Boxes.PrincipalBox(s);
            if (!box.IsNull)
            {
                allowed &= box.Values.TouchAction;
            }

            int f = FragmentIndexOf(n);
            if (f >= 0 && _hits.IsScrollContainer(f))
            {
                break;
            }
        }

        return allowed & TouchActionKinds.Auto;
    }

    // A contact that has moved past the touch slop in a direction its touch-action allows, over something that can scroll that way, is taken
    // over by the browser: the page gets a pointercancel and the content scrolls with the finger from then on.
    private bool TryStartTouchPan(PointerSlot slot, Node target, in PointerInput input, ref InputOutcome outcome)
    {
        double dx = input.X - slot.DownX, dy = input.Y - slot.DownY;
        if (!slot.Active || slot.Buttons == MouseButtons.None || slot.PanBlocked || (dx * dx) + (dy * dy) <= _io.TouchSlop * _io.TouchSlop)
        {
            return false;
        }

        TouchActionKinds direction = Math.Abs(dx) >= Math.Abs(dy)
            ? (dx < 0 ? TouchActionKinds.PanLeft : TouchActionKinds.PanRight)
            : (dy < 0 ? TouchActionKinds.PanUp : TouchActionKinds.PanDown);
        if ((slot.Allowed & direction) == 0)
        {
            // The direction a gesture starts in decides it: a slider dragged along keeps the finger wherever it goes next, as in Chrome.
            slot.PanBlocked = true;
            return false;
        }

        if (!_hits.HitTest(slot.DownX, slot.DownY, out HitResult down) || down.Fragment.IsNull)
        {
            return false;
        }

        // The content moves against the finger.
        bool wasDeferred = DeferScrollEvents;
        DeferScrollEvents = true;
        bool moved = ScrollChain(down.Fragment.Index, -dx, -dy, snap: SnapKind.None);
        DeferScrollEvents = wasDeferred;
        if (!moved)
        {
            return false;
        }

        slot.Panning = true;
        slot.LastX = input.X;
        slot.LastY = input.Y;
        FirePointerOnly("pointercancel", true, false, target, in input, default);
        FireTouch("touchcancel", slot, in input);
        outcome |= FinishPress(in input, target);
        _suppressMouse = false;
        outcome |= ReleaseImplicitCapture(slot, default, in input);
        outcome |= SetHovered(default, in input, HoverEvents.Pointer);
        _touchMouse = false;
        if (!wasDeferred)
        {
            DispatchPendingScrollEvents();
        }

        outcome |= InputOutcome.Scrolled;
        return true;
    }

    private InputOutcome ContinueTouchPan(PointerSlot slot, in PointerInput input)
    {
        InputOutcome outcome = InputOutcome.None;
        if (input.Action == PointerAction.Move)
        {
            double dx = input.X - slot.LastX, dy = input.Y - slot.LastY;
            slot.LastX = input.X;
            slot.LastY = input.Y;
            if ((dx != 0 || dy != 0) && _hits.HitTest(slot.DownX, slot.DownY, out HitResult down) && !down.Fragment.IsNull
                && ScrollChain(down.Fragment.Index, -dx, -dy, snap: SnapKind.None))
            {
                outcome |= InputOutcome.Scrolled;
            }

            return outcome;
        }

        // Up, cancel or leave ends the contact; nothing reaches the page.
        slot.Panning = false;
        slot.Active = false;
        slot.Buttons = MouseButtons.None;
        return outcome;
    }

    private static bool IsTouch(in PointerInput p) => p.PointerType is { } t && t.Equals("touch", StringComparison.Ordinal);

    // A pointer that is not the primary one of its type produces pointer events only: no compatibility mouse events, no hover, no default
    // action (Pointer Events §4.1.2, §11).
    private InputOutcome HandleSecondaryPointer(PointerSlot? slot, Node target, in PointerInput input)
    {
        InputOutcome outcome = InputOutcome.None;
        if (target.IsNull)
        {
            return outcome;
        }

        switch (input.Action)
        {
            case PointerAction.Move:
                FirePointerOnly("pointermove", true, true, target, in input, default);
                FireTouch("touchmove", slot, in input);
                break;
            case PointerAction.Down:
                if (slot is not null && IsTouch(in input))
                {
                    SetPendingCapture(slot, target);
                }

                FirePointerOnly("pointerdown", true, true, target, in input, default);
                FireTouch("touchstart", slot, in input);
                break;
            case PointerAction.Up:
                FirePointerOnly("pointerup", true, true, target, in input, default);
                FireTouch("touchend", slot, in input);
                outcome |= ReleaseImplicitCapture(slot, default, in input);
                EndContact(slot, in input);
                break;
            case PointerAction.Cancel:
                FirePointerOnly("pointercancel", true, false, target, in input, default);
                FireTouch("touchcancel", slot, in input);
                outcome |= ReleaseImplicitCapture(slot, default, in input);
                EndContact(slot, in input);
                break;
        }

        return outcome;
    }

    // ------------------------------------------------------------------ boundary events

    // Pointer Events §4.2 and UI Events: out and over fire on the elements themselves, leave and enter on every ancestor that the pointer
    // leaves or enters (not on the ones it stays inside), the document included when the pointer comes from or goes outside it. The order is
    // grouped by device: pointerout, pointerleave (innermost first), pointerover, pointerenter (outermost first), then the same four mouse
    // events (UI Events, mouse event order; checked against a Chrome 156 trace).
    private enum HoverEvents { Both, Pointer, Mouse }

    // True between the pointerdown of a touch contact and its release when the compatibility mouse events are still owed (Pointer Events §11.3).
    private bool _touchMouse;

    // The element the pointer was last over left the document or moved in a flush; its nearest remaining ancestor stands in for it until the
    // boundary events of that change are sent.
    private bool _hoverDetached;

    private InputOutcome SetHovered(Node next, in PointerInput p, HoverEvents which = HoverEvents.Both, bool suppressOut = false, bool boundaryOnly = false)
    {
        // The mouse-only run after a tap enters the element from nowhere: the pointer itself is no longer over anything.
        Node old = which == HoverEvents.Mouse ? default : _hovered;
        if (old.Equals(next))
        {
            return InputOutcome.None;
        }

        int oldCount = Chain(old, ref _chainOld);
        int newCount = Chain(next, ref _chainNew);
        // The chains run from the element to the root; the shared tail is the set of ancestors the pointer stays inside.
        int a = oldCount, b = newCount;
        while (a > 0 && b > 0 && _chainOld[a - 1].Equals(_chainNew[b - 1]))
        {
            a--;
            b--;
        }

        // The pointer is over the new element from the start of the run, so a layout query in a listener that re-checks what is under
        // the pointer finds nothing to change and does not start a second run. RemapState keeps _hovered current across a commit.
        if (which != HoverEvents.Mouse)
        {
            _hovered = next;
        }

        MarkDirty();
        // UI Events (mouseover) and Chrome: the hover state already holds when the boundary listeners run, so a listener that asks whether
        // the target matches :hover, or reads the style of something that depends on it, sees the new state.
        _carriedStates |= FlushStates();
        // A listener in this run may commit edits (a tooltip opened on mouseenter), which renumbers the page. The chains and the related
        // nodes were taken from the earlier numbering, so each is looked up again before use; nodes that left the document are skipped.
        for (int pass = 0; pass < 2; pass++)
        {
            bool mouse = pass == 1;
            if (mouse && (p.NotPrimary || which == HoverEvents.Pointer))
            {
                break;
            }

            if (!mouse && which == HoverEvents.Mouse)
            {
                continue;
            }

            if (!old.IsNull)
            {
                Node target = Renode(old);
                if (!target.IsNull && !suppressOut)
                {
                    FireBoundary(mouse, "out", true, true, target, in p, Renode(next));
                }

                for (int i = 0; i < a; i++)
                {
                    Node leaving = Renode(_chainOld[i]);
                    if (!leaving.IsNull)
                    {
                        FireBoundary(mouse, "leave", false, false, leaving, in p, Renode(next));
                    }
                }
            }

            Node over = Renode(next);
            if (!over.IsNull)
            {
                FireBoundary(mouse, "over", true, true, over, in p, suppressOut ? default : Renode(old));
                for (int i = b - 1; i >= 0 && !boundaryOnly; i--)
                {
                    Node entering = Renode(_chainNew[i]);
                    if (!entering.IsNull)
                    {
                        FireBoundary(mouse, "enter", false, false, entering, in p, suppressOut ? default : Renode(old));
                    }
                }
            }
        }

        return InputOutcome.None;
    }

    private void FireBoundary(bool mouse, string kind, bool bubbles, bool cancelable, Node target, in PointerInput p, Node related)
    {
        // Constant strings per call site would avoid this switch; the types are few and fixed, and no string is built.
        if (mouse)
        {
            string type = kind switch { "out" => "mouseout", "leave" => "mouseleave", "over" => "mouseover", _ => "mouseenter" };
            FireMouseOnly(type, bubbles, cancelable, target, in p, 0, related);
        }
        else
        {
            string type = kind switch { "out" => "pointerout", "leave" => "pointerleave", "over" => "pointerover", _ => "pointerenter" };
            FirePointerOnly(type, bubbles, cancelable, target, in p, related, 0);
        }
    }

    // Elements from the node up to the root element and then the document, innermost first, capped at the boundary-event path length.
    private static int Chain(Node start, ref Node[] buffer)
    {
        int n = 0;
        // The flat tree (CSS Scoping §2.2): through a slot or a shadow host the pointer is inside every ancestor the page shows.
        for (Node e = start; !e.IsNull && (e.IsElement || e.Kind == NodeKind.Document); e = e.FlatParent)
        {
            if (n == EventDispatcher.MaxPathLength)
            {
                break;
            }

            if (n == buffer.Length)
            {
                Array.Resize(ref buffer, Math.Min(EventDispatcher.MaxPathLength, buffer.Length * 2));
            }

            buffer[n++] = e;
        }

        return n;
    }

    private int _hostEditDepth;
    private bool _hoverPending;

    // Re-checks what is under the pointer after the content moved under it (scrolling, relayout), firing boundary events only.
    private InputOutcome RefreshHover(bool boundaryOnly = false)
    {
        if (!_havePointer)
        {
            return InputOutcome.None;
        }

        // An edit made by typing is followed by its input event and the key's release before the pointer is looked at again: browsers
        // update what is under a stationary pointer on the next frame, not inside the edit.
        if (_hostEditDepth > 0)
        {
            _hoverPending = true;
            return InputOutcome.None;
        }

        Node target = _hits.HitTest(_lastX, _lastY, out HitResult hit) ? hit.Node : default;
        var p = new PointerInput { Action = PointerAction.Move, X = _lastX, Y = _lastY, Buttons = _lastButtons, Modifiers = _lastModifiers, Time = _lastTime };
        return SetHovered(target, in p, HoverEvents.Both, false, boundaryOnly);
    }

    // ------------------------------------------------------------------ press and release

    private InputOutcome PointerDown(Node target, in PointerInput p)
    {
        InputOutcome outcome = InputOutcome.None;
        int button = Math.Clamp(p.Button, 0, 4);
        _downTarget[button] = target;
        if (button == 0)
        {
            _active = target;
            MarkDirty();
            // :active holds before mousedown reaches its listeners.
            outcome |= FlushStates();
        }

        // UI Events §3.5: the click count is what the system reports. A host that gives none gets the count derived: it grows while presses of
        // the same button stay close in time and place (host time, host distance).
        if (p.ClickCount > 0)
        {
            _clickCount = p.ClickCount;
        }
        else
        {
            bool again = _lastDownButton == button && p.Time - _lastDownTime <= _io.DoubleClickInterval
                && Math.Abs(p.X - _lastDownX) <= _io.DoubleClickDistance && Math.Abs(p.Y - _lastDownY) <= _io.DoubleClickDistance;
            _clickCount = again ? _clickCount + 1 : 1;
        }

        _lastDownButton = button;
        _lastDownTime = p.Time;
        _lastDownX = p.X;
        _lastDownY = p.Y;
        _lastDownNode = target;

        // Pointer Events §9.4: a direct-manipulation pointer is captured by the element it lands on, as if setPointerCapture ran just before
        // the pointerdown listeners; a listener can release it.
        PointerSlot? slot = SlotFor(in p);
        if (slot is not null && IsTouch(in p))
        {
            SetPendingCapture(slot, target);
        }

        bool pointerCanceled = !FirePointerOnly("pointerdown", true, true, target, in p, default, detail: 0);
        // Pointer Events §11: a canceled pointerdown suppresses the compatibility mouse events until the buttons are released.
        bool touchDown = IsTouch(in p);
        _suppressMouse = pointerCanceled || touchDown;
        _touchMouse = touchDown && !pointerCanceled;
        bool mouseCanceled = false;
        // HTML §4.10.18.5: a disabled form control (or anything inside a disabled button) gets no mouse events from a press; the pointer events still go.
        if (!pointerCanceled && !touchDown && !InDisabledControl(target))
        {
            mouseCanceled = !FireMouseOnly("mousedown", true, true, target, in p, _clickCount, default);
        }

        if (mouseCanceled || pointerCanceled)
        {
            outcome |= InputOutcome.DefaultPrevented;
        }

        NotePopoverPress(Renode(target), in p);

        // A listener may have committed edits, which renumbers the page's nodes. Edits it left pending are applied now, so that nothing below
        // holds a node of the old numbering across a flush of its own.
        if (_mutable is not null && HasPendingChanges)
        {
            FlushPending();
        }

        // A cancelled press moves no focus between documents (HTML §6.6, UI Events), in either direction. A finger moves none until it has tapped.
        bool canceled = mouseCanceled || pointerCanceled;
        bool focusStaysAway = pointerCanceled && (FocusedFrame() is not null || (_pressEmbedder is { } outer && !ReferenceEquals(outer._focusFrame, this)));
        if (canceled)
        {
            LeaveFocusWithEmbedder();
        }
        else if (!touchDown)
        {
            TakeFocusFromEmbedder(default);
        }

        // A press that took the focus from a frame gives it to this window again.
        if (FocusedFrame() is null)
        {
            ReturnToWindow();
        }
        else if (!canceled && !touchDown)
        {
            outcome |= LeaveFrameFocus(default);
        }

        target = Renode(target);

        // A finger's press has no default action yet: the mousedown that carries it comes after the finger lifts, and only for a tap
        // (Pointer Events §11.3), so a contact that scrolls or is canceled leaves focus and caret alone. A slider follows the finger
        // from the press.
        if (button == 0 && !mouseCanceled && !focusStaysAway && !target.IsNull)
        {
            outcome |= touchDown ? BeginRangeDrag(target, in p, default) : PressDefault(ref target, in p);
        }

        // UI Events §3.5 (contextmenu): the secondary button's menu request follows its press, whatever the press listeners did.
        if (button == 2)
        {
            target = Renode(target);
            if (!target.IsNull && !FirePointerOnly("contextmenu", true, true, target, in p, default, detail: 0))
            {
                outcome |= InputOutcome.DefaultPrevented;
            }
        }

        return outcome;
    }

    // Default action of mousedown (HTML §6.6): focus the nearest focusable ancestor or take focus away, then place the caret.
    private InputOutcome PressDefault(ref Node target, in PointerInput p)
    {
        InputOutcome outcome = InputOutcome.None;
        bool touch = IsTouch(in p);
        // A press on a draggable element or on the selection waits to see whether the pointer travels; it is decided before focus moves.
        // A scroll marker is not text: a press on one selects nothing and clears what was selected.
        bool onMarker = TryPressedMarker(in p, out Node markerOwner, out Node markerContainer, out long markerKey);
        bool mayDrag = !onMarker && BeginDragCandidate(target, in p, out _);
        target = Renode(target);
        bool markerFocus = onMarker && IsTabsMode(markerContainer);
        Node focusable = !onMarker ? FocusableAncestorOrSelf(target) : markerFocus ? markerContainer : default;
        _navigationStart = onMarker ? markerOwner : target;
        _pressMayBeCancelled = !mayDrag && BeforeSelectionStart is not null;
        outcome |= SetFocus(focusable, FocusReason.PointingDevice, scroll: false);
        _pressMayBeCancelled = false;
        if (markerFocus)
        {
            FocusMarker(markerKey, visible: false);
        }

        target = Renode(target);
        _navigationStart = Renode(_navigationStart);
        focusable = Renode(focusable);
        outcome |= TemporalPointerDown(focusable.IsNull ? target : focusable, in p, default);
        if (!touch)
        {
            outcome |= BeginRangeDrag(target, in p, default);
            target = Renode(target);
        }

        if (onMarker)
        {
            RemoveSelection();
        }
        else if (!mayDrag)
        {
            outcome |= EditPointerDown(target, in p, default);
            outcome |= HostPointerDown(target, in p);
            outcome |= PagePointerDown(target, in p);
        }

        return outcome;
    }

    private InputOutcome PointerUp(Node target, Node realHit, PointerSlot? slot, bool touch, in PointerInput p)
    {
        int button = Math.Clamp(p.Button, 0, 4);
        ReleaseDefaultPrevented = !FirePointerOnly("pointerup", true, true, target, in p, default);
        bool touchEndCanceled = touch && !FireTouch("touchend", slot, in p);
        // Only a tap is followed by the legacy mouse events and a click: not a contact that moved away, even one that came back.
        bool dragged = touch && slot is { Moved: true };
        if (touchEndCanceled || dragged || (touch && slot is { PanBlocked: true } && slot.TouchCanceled))
        {
            _touchMouse = false;
        }

        if (!_suppressMouse && !InDisabledControl(target))
        {
            ReleaseDefaultPrevented |= !FireMouseOnly("mouseup", true, true, target, in p, _clickCount, default);
        }

        InputOutcome outcome = button == 0 ? LightDismiss(Renode(target), in p, default) : InputOutcome.None;
        Node down = _downTarget[button];
        _downTarget[button] = default;

        // Pointer Events §9.5: capture ends with the pointerup, and a pointer that can hover is then over what is really under it. One that
        // cannot (touch) leaves the element: pointerout and pointerleave come before the click (§11.3).
        outcome |= ReleaseImplicitCapture(slot, touch ? default : realHit, in p);
        if (touch)
        {
            outcome |= SetHovered(default, in p, HoverEvents.Pointer);
        }

        EndContact(slot, in p);

        // A listener of the pointer events may have committed edits, which renumbers the page's nodes.
        target = Renode(target);
        down = Renode(down);

        InputOutcome tap = InputOutcome.None;
        if (touch && _touchMouse)
        {
            // Pointer Events §11.3: a tap that was not canceled is followed by the legacy mouse events, entering the element first.
            _touchMouse = false;
            if (!target.IsNull)
            {
                SetHovered(target, in p, HoverEvents.Mouse);
                target = Renode(target);
                if (!target.IsNull)
                {
                    FireMouseOnly("mousemove", true, true, target, in p, 0, default);
                    // The tap's press is replayed: the primary button is down for mousedown and up again for mouseup.
                    PointerInput pressed = p with { Buttons = MouseButtons.Primary };
                    if (!FireMouseOnly("mousedown", true, true, target, in pressed, _clickCount, default))
                    {
                        tap |= InputOutcome.DefaultPrevented;
                        LeaveFocusWithEmbedder();
                    }
                    else if (button == 0)
                    {
                        // As after a mouse's mousedown: edits of its listeners are applied, and the window has the focus again.
                        if (_mutable is not null && HasPendingChanges)
                        {
                            FlushPending();
                        }

                        TakeFocusFromEmbedder(default);
                        tap |= LeaveFrameFocus(default);
                        target = Renode(target);
                        // A tap on a slider sets its value and leaves the focus where it was, as in Chrome.
                        if (!target.IsNull && !IsRange(target))
                        {
                            PointerInput press = pressed with { Action = PointerAction.Down };
                            tap |= PressDefault(ref target, in press);
                            // The finger is already up: nothing is left to drag a selection with.
                            _dragEdit = _hostDrag = _pageDrag = false;
                        }
                    }

                    target = Renode(target);
                    ReleaseDefaultPrevented |= !FireMouseOnly("mouseup", true, true, target, in p, _clickCount, default);
                }

                target = Renode(target);
                down = Renode(down);
            }
        }

        outcome |= tap;

        // Click goes to the nearest common inclusive ancestor of the press and release targets (UI Events, click).
        if (!down.IsNull && !touchEndCanceled && !dragged && !(touch && slot is { TouchCanceled: true }))
        {
            Node clickTarget = CommonAncestor(down, target);
            if (!clickTarget.IsNull && !InDisabledControl(clickTarget))
            {
                if (button == 0)
                {
                    FirePointerClick(clickTarget, in p, _clickCount, ref outcome);
                    if (_clickCount == 2)
                    {
                        clickTarget = Renode(clickTarget);
                        FireMouseOnly("dblclick", true, true, clickTarget, in p, 2, default);
                    }
                }
                else
                {
                    // UI Events §3.5: auxclick for every button but the primary one (the secondary's contextmenu came with its press).
                    FirePointerOnly("auxclick", true, true, clickTarget, in p, default, detail: _clickCount);
                }
            }
        }

        if (p.Buttons == MouseButtons.None)
        {
            _suppressMouse = false;
        }

        return outcome | FinishPress(in p, target);
    }

    // The element or an ancestor is a disabled form control (HTML §4.10.18.5).
    private static bool InDisabledControl(Node n)
    {
        for (Node a = n; !a.IsNull; a = a.Parent)
        {
            if (a.IsElement && (FocusRules.IsHtml(a, "input") || FocusRules.IsHtml(a, "button") || FocusRules.IsHtml(a, "select") || FocusRules.IsHtml(a, "textarea")) && IsDisabledControl(a))
            {
                return true;
            }
        }

        return false;
    }

    private InputOutcome FinishPress(in PointerInput p, Node target)
    {
        if (p.Action == PointerAction.Cancel)
        {
            Array.Clear(_downTarget);
        }

        if ((p.Action == PointerAction.Cancel || (p.Action == PointerAction.Up && p.Button == 0)) && !_active.IsNull)
        {
            _active = default;
            MarkDirty();
        }

        return InputOutcome.None;
    }

    // The nearest common inclusive ancestor in the flat tree (a click after a press and a release in different shadow trees lands on the
    // host or the slot they share).
    private static Node CommonAncestor(Node a, Node b)
    {
        int da = Depth(a), db = Depth(b);
        while (da > db)
        {
            a = a.FlatParent;
            da--;
        }

        while (db > da)
        {
            b = b.FlatParent;
            db--;
        }

        while (!a.IsNull && !a.Equals(b))
        {
            a = a.FlatParent;
            b = b.FlatParent;
        }

        return a.IsElement ? a : default;
    }

    private static int Depth(Node n)
    {
        int d = 0;
        for (Node p = n; !p.IsNull; p = p.FlatParent)
        {
            d++;
        }

        return d;
    }

    // ------------------------------------------------------------------ firing

    private bool FirePair(string pointerType, string mouseType, bool bubbles, bool cancelable, Node target, in PointerInput p, int detail, Node related, bool suppressible = true)
    {
        bool ok = FirePointerOnly(pointerType, bubbles, cancelable, target, in p, related, detail);
        if (!(suppressible && _suppressMouse))
        {
            ok &= FireMouseOnly(mouseType, bubbles, cancelable, target, in p, detail, related);
        }

        return ok;
    }

    private static int MouseSlot(string type) => type switch
    {
        "mouseover" => 0,
        "mouseout" => 1,
        "mouseenter" => 2,
        "mouseleave" => 3,
        "mousemove" => 4,
        "mousedown" => 5,
        "mouseup" => 6,
        _ => 7,
    };

    private static int PointerEventSlot(string type) => type switch
    {
        "pointerover" => 0,
        "pointerout" => 1,
        "pointerenter" => 2,
        "pointerleave" => 3,
        "pointermove" => 4,
        "pointerdown" => 5,
        "pointerup" => 6,
        "pointercancel" => 7,
        "auxclick" => 8,
        "contextmenu" => 9,
        "pointerrawupdate" => 11,
        _ => 10,
    };

    private bool FirePointerOnly(string type, bool bubbles, bool cancelable, Node target, in PointerInput p, Node related, int detail = 0)
    {
        PointerEvent e = _peByType[PointerEventSlot(type)];
        if (e.IsDispatching)
        {
            e = new PointerEvent("pointermove", true, true);
        }

        // The related target is stored as the bridge numbers it, which a reused event only knows after its first dispatch; an event
        // nobody listened to has had none.
        e.Ctx ??= _bridge;
        e.Reset(type, bubbles, cancelable, p.Time);
        FillPointer(e, in p, detail, related);
        return _events.Dispatch(e, TargetOf(target));
    }

    private void FillPointer(PointerEvent e, in PointerInput p, int detail, Node related)
    {
        FillMouse(e, in p, detail, related);
        // Pointer Events §5.2.1 (button): -1 for every pointer event that does not follow a change of button state. Events caused by a press
        // or release (including the boundary events fired just before the press) carry the button that changed.
        if (p.Action is not (PointerAction.Down or PointerAction.Up))
        {
            e.Button = -1;
        }

        e.PointerId = EffectivePointerId(in p);
        e.PointerType = p.PointerType ?? "mouse";
        e.IsPrimary = !p.NotPrimary;
        e.Pressure = p.Action == PointerAction.Cancel ? 0 : p.Pressure > 0 ? p.Pressure : (p.Buttons != MouseButtons.None ? 0.5 : 0);
        e.Width = p.Width > 0 ? p.Width : 1;
        e.Height = p.Height > 0 ? p.Height : 1;
        e.TiltX = p.TiltX;
        e.TiltY = p.TiltY;
        e.Twist = p.Twist;
        e.TangentialPressure = p.TangentialPressure;
    }

    // A click, with the default action of the control it activates.
    private bool FirePointerClick(Node target, in PointerInput p, int detail, ref InputOutcome outcome)
    {
        PointerEvent e = _pc.IsDispatching ? new PointerEvent("click", true, true) : _pc;
        // The related target is stored as the bridge numbers it, which a reused event only knows after its first dispatch; an event
        // nobody listened to has had none.
        e.Ctx ??= _bridge;
        e.Reset("click", true, true, p.Time);
        FillPointer(e, in p, detail, default);
        bool notCanceled = DispatchClick(target, e, ref outcome, default);
        if (notCanceled && p.Button == 0 && ScrollPartAt(p.X, p.Y) is var part and >= 0 && ActivateScrollPart(part))
        {
            outcome |= InputOutcome.Scrolled;
        }

        return notCanceled;
    }

    private bool FireMouseOnly(string type, bool bubbles, bool cancelable, Node target, in PointerInput p, int detail, Node related)
    {
        if (p.NotPrimary)
        {
            return true;
        }

        MouseEvent e = _meByType[MouseSlot(type)];
        if (e.IsDispatching)
        {
            e = new MouseEvent("mousemove", true, true);
        }

        // The related target is stored as the bridge numbers it, which a reused event only knows after its first dispatch; an event
        // nobody listened to has had none.
        e.Ctx ??= _bridge;
        e.Reset(type, bubbles, cancelable, p.Time);
        FillMouse(e, in p, detail, related);
        return _events.Dispatch(e, TargetOf(target));
    }

    private void FillMouse(MouseEvent e, in PointerInput p, int detail, Node related)
    {
        e.Detail = detail;
        // A pointer that has left the viewport reports (-1, -1), as the page-relative position of "no position" (Pointer Events §9.2, pointerleave).
        bool left = p.Action == PointerAction.Leave;
        double px = left ? -1 : p.X, py = left ? -1 : p.Y;
        if (!e.Type.StartsWith("pointer", StringComparison.Ordinal))
        {
            // UI Events §3.4: MouseEvent coordinates are long (whole CSS px); PointerEvent keeps the fraction (Pointer Events §5.1).
            px = Math.Truncate(px);
            py = Math.Truncate(py);
        }

        e.ClientX = px;
        e.ClientY = py;
        e.ScreenX = px + ScreenOffsetX;
        e.ScreenY = py + ScreenOffsetY;
        ViewportOffset(out double sx, out double sy);
        e.PageX = left ? -1 : px + sx;
        e.PageY = left ? -1 : py + sy;
        e.Button = p.Action is PointerAction.Down or PointerAction.Up ? p.Button : 0;
        // A canceled contact is over: no button is down in the events that report it (Pointer Events §4.1.2, pointercancel).
        e.Buttons = p.Action == PointerAction.Cancel ? MouseButtons.None : p.Buttons;
        e.Modifiers = p.Modifiers;
        e.RelatedTarget = related.IsNull ? default : EventTarget.Of(related);
    }
}
