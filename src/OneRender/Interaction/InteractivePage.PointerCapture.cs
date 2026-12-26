using OneRender.Style;
using RecursiveAI.OneHtml;

namespace OneRender.Interaction;

// Pointer capture (Pointer Events §9), the pointers a page knows about, and the window's place on the screen.
public sealed partial class InteractivePage
{
    private const int MaxPointers = 16;

    // What the page remembers of one pointer id: whether it is active, which buttons are down, and its capture state. The pending override
    // is what script asked for; the target is the override events are actually routed to (Pointer Events §4.1.3.2).
    private sealed class PointerSlot
    {
        public int Id;
        public bool Active;
        public bool IsTouch;
        public MouseButtons Buttons;
        public Node Pending;
        public bool HasPending;
        public Node Target;
        public bool HasTarget;

        // Touch panning (Pointer Events 3, touch-action): where the contact went down, where it was last, the gestures the touch-action values
        // of the target's ancestors allow, and whether the browser has taken the contact over to scroll with it.
        public double DownX, DownY, LastX, LastY;
        public TouchActionKinds Allowed;
        public bool Panning;

        // Touch events: where the contact started, where it is, and whether a touch listener has taken the gesture (touchstart or touchmove canceled).
        public Node TouchTarget;
        public double TouchX, TouchY, Width, Height, Force, Rotation;
        public int TouchId;
        public bool PanBlocked, TouchCanceled;

        // The contact has been farther than the touch slop from where it went down: it is no longer a tap, so it clicks nothing.
        public bool Moved;
    }

    private readonly PointerSlot?[] _slots = new PointerSlot?[MaxPointers];
    private int _slotCount;

    /// <summary>
    /// The window's distance from the screen's origin in CSS px, added to the viewport position to give <c>screenX</c> and <c>screenY</c> of
    /// mouse, pointer and wheel events (CSSOM View §4). The host sets it from its window's position. Default 0 for both.
    /// </summary>
    /// <remarks>Non-finite values are stored as 0.</remarks>
    public double ScreenOffsetX
    {
        get => _screenX;
        set => _screenX = double.IsFinite(value) ? value : 0;
    }

    /// <inheritdoc cref="ScreenOffsetX"/>
    public double ScreenOffsetY
    {
        get => _screenY;
        set => _screenY = double.IsFinite(value) ? value : 0;
    }

    private double _screenX;
    private double _screenY;

    private void InitPointers()
    {
        // The mouse always exists (id 1), so script can capture it before any input arrives.
        _slots[0] = new PointerSlot { Id = 1, Active = true };
        _slotCount = 1;
    }

    private PointerSlot? FindSlot(int id)
    {
        for (int i = 0; i < _slotCount; i++)
        {
            PointerSlot s = _slots[i]!;
            if (s.Id == id)
            {
                return s;
            }
        }

        return null;
    }

    // Pointer Events 3 §5.2.1: the mouse is pointer 1 and no other pointer shares its id, so a touch or pen contact the host numbers 1 (or leaves
    // unnumbered) is reported as pointer 2.
    private static int EffectivePointerId(in PointerInput p)
    {
        int id = p.PointerId == 0 ? 1 : p.PointerId;
        return id == 1 && p.PointerType is { } t && !t.Equals("mouse", StringComparison.Ordinal) ? 2 : id;
    }

    // The slot of a pointer input, made on first sight and refreshed with the input's buttons. Null only when more pointers than the cap are
    // down at once (the extra ones get no capture and no touch events).
    private PointerSlot? SlotFor(in PointerInput input)
    {
        int id = EffectivePointerId(in input);
        PointerSlot? s = FindSlot(id);
        if (s is null)
        {
            if (_slotCount == MaxPointers && !DropEndedPointer())
            {
                return null;
            }

            s = new PointerSlot { Id = id };
            _slots[_slotCount++] = s;
        }

        bool touch = IsTouch(in input);

        // Pointer Events 3 §4.1: a touch pointer has no hover state, so a move with no contact is not a contact and starts nothing.
        if (!(touch && input.Action == PointerAction.Move && input.Buttons == MouseButtons.None))
        {
            s.Active = true;
        }

        s.IsTouch = touch;
        s.Buttons = input.Buttons;
        return s;
    }

    // A host may give every contact a new id (Pointer Events 3 section 4.1: retired ids need not come back), so a full table gives up the
    // oldest pointer that is over: not active, with no capture left that still owes its lostpointercapture. The mouse, first, stays.
    private bool DropEndedPointer()
    {
        for (int i = 1; i < _slotCount; i++)
        {
            PointerSlot s = _slots[i]!;
            if (!s.Active && !s.HasPending && !s.HasTarget)
            {
                // The others keep their order, which is the order of the touch lists.
                Array.Copy(_slots, i + 1, _slots, i, _slotCount - i - 1);
                _slots[--_slotCount] = null;
                return true;
            }
        }

        return false;
    }

    // A touch contact is over when it lifts, is canceled or leaves; a pen when it is canceled or leaves the range of the screen. The mouse
    // stays active for the page's life.
    private static void EndContact(PointerSlot? slot, in PointerInput p)
    {
        string? type = p.PointerType;
        bool touch = type is not null && type.Equals("touch", StringComparison.Ordinal);
        bool pen = type is not null && type.Equals("pen", StringComparison.Ordinal);
        if (slot is null || !(touch || pen))
        {
            return;
        }

        if (p.Action is PointerAction.Cancel or PointerAction.Leave || (touch && p.Action == PointerAction.Up))
        {
            slot.Active = false;
            slot.Buttons = MouseButtons.None;
        }
    }

    /// <summary>
    /// Asks for the pointer to be captured by an element (<c>Element.setPointerCapture</c>, Pointer Events §9.2). Capture takes effect before
    /// the pointer's next event: <c>gotpointercapture</c> fires at the element, and the pointer's events, with their compatibility mouse
    /// events, go to it until it is released, whatever is under the pointer. The boundary events treat the pointer as having moved onto the
    /// element, and back to what is under it on release.
    /// </summary>
    /// <param name="pointerId">The pointer's id: 1 for the mouse, else the id the host gives its <see cref="PointerInput"/>.</param>
    /// <param name="element">The element that will capture; it must be in the document.</param>
    /// <returns><see cref="PointerCaptureResult.Applied"/>; <see cref="PointerCaptureResult.NoEffect"/> when the pointer has no button down;
    /// <see cref="PointerCaptureResult.InvalidPointerId"/> or <see cref="PointerCaptureResult.NotConnected"/> where script throws.</returns>
    public PointerCaptureResult SetPointerCapture(int pointerId, Node element)
    {
        PointerSlot? slot = FindSlot(pointerId);
        if (slot is null || !slot.Active)
        {
            return PointerCaptureResult.InvalidPointerId;
        }

        Node current = Renode(element);
        if (current.IsNull || !current.IsElement)
        {
            return PointerCaptureResult.NotConnected;
        }

        if (slot.Buttons == MouseButtons.None)
        {
            return PointerCaptureResult.NoEffect;
        }

        SetPendingCapture(slot, current);
        return PointerCaptureResult.Applied;
    }

    /// <summary>
    /// Releases a capture an element asked for (<c>Element.releasePointerCapture</c>, Pointer Events §9.3). <c>lostpointercapture</c> fires
    /// before the pointer's next event.
    /// </summary>
    /// <param name="pointerId">The pointer's id.</param>
    /// <param name="element">The element that holds the capture; releasing for any other element has no effect.</param>
    /// <returns><see cref="PointerCaptureResult.Applied"/> when the element held the capture (pending or active),
    /// <see cref="PointerCaptureResult.NoEffect"/> when it did not, <see cref="PointerCaptureResult.InvalidPointerId"/> for an unknown pointer.</returns>
    public PointerCaptureResult ReleasePointerCapture(int pointerId, Node element)
    {
        PointerSlot? slot = FindSlot(pointerId);
        if (slot is null || !slot.Active)
        {
            return PointerCaptureResult.InvalidPointerId;
        }

        if (slot.HasPending && slot.Pending.Equals(Renode(element)))
        {
            slot.HasPending = false;
            slot.Pending = default;
            return PointerCaptureResult.Applied;
        }

        return PointerCaptureResult.NoEffect;
    }

    /// <summary>
    /// Whether an element has, or is about to receive, the pointer's capture (<c>Element.hasPointerCapture</c>, Pointer Events §9): true from
    /// <see cref="SetPointerCapture"/> on, before <c>gotpointercapture</c> has fired.
    /// </summary>
    /// <param name="pointerId">The pointer's id.</param>
    /// <param name="element">The element to ask about.</param>
    /// <returns>True when the element is the pending capture target of the pointer.</returns>
    public bool HasPointerCapture(int pointerId, Node element)
    {
        PointerSlot? slot = FindSlot(pointerId);
        return slot is not null && slot.HasPending && slot.Pending.Equals(Renode(element));
    }

    private static void SetPendingCapture(PointerSlot slot, Node element)
    {
        slot.Pending = element;
        slot.HasPending = true;
    }

    // Pointer Events §4.1.3.2: fire lostpointercapture at the old target when it is no longer the pending one, gotpointercapture at the new.
    // A captured element that left the document loses the capture at the document (§9.5).
    private InputOutcome ProcessPendingCapture(PointerSlot slot, in PointerInput p)
    {
        if (!slot.HasTarget && !slot.HasPending)
        {
            return InputOutcome.None;
        }

        Node current = slot.HasTarget ? Renode(slot.Target) : default;
        bool currentGone = slot.HasTarget && current.IsNull;
        if (slot.HasPending && Renode(slot.Pending).IsNull)
        {
            slot.HasPending = false;
            slot.Pending = default;
        }

        Node pending = slot.HasPending ? Renode(slot.Pending) : default;
        bool same = slot.HasTarget && slot.HasPending && !currentGone && current.Equals(pending);
        if (same)
        {
            return InputOutcome.None;
        }

        PointerInput q = p;
        if (slot.HasTarget)
        {
            slot.HasTarget = false;
            slot.Target = default;
            Node at = currentGone ? _page.Document.Root : current;
            FirePointerOnly("lostpointercapture", true, false, at, in q, default);
        }

        if (slot.HasPending)
        {
            Node gotAt = Renode(slot.Pending);
            if (!gotAt.IsNull)
            {
                slot.HasTarget = true;
                slot.Target = gotAt;
                FirePointerOnly("gotpointercapture", true, false, gotAt, in q, default);
            }
        }

        return InputOutcome.None;
    }

    // Pointer Events §9.5: right after pointerup or pointercancel the pending override is cleared and lostpointercapture fires; a pointer
    // that can hover is then over what is really under it, with the boundary events that takes.
    private InputOutcome ReleaseImplicitCapture(PointerSlot? slot, Node realHit, in PointerInput p)
    {
        if (slot is null || !(slot.HasTarget || slot.HasPending))
        {
            return InputOutcome.None;
        }

        bool had = slot.HasTarget;
        slot.HasPending = false;
        slot.Pending = default;
        InputOutcome outcome = ProcessPendingCapture(slot, in p);
        if (had)
        {
            // A touch contact has no mouse to move: only its pointer events leave the element (Pointer Events §11.3).
            outcome |= SetHovered(Renode(realHit), in p, slot.IsTouch ? HoverEvents.Pointer : HoverEvents.Both);
        }

        return outcome;
    }

    // A commit renumbered the page: the capture nodes follow, and one that left the document stays set so the loss reaches the document.
    private void RemapPointers(Func<Node, Node> re)
    {
        for (int i = 0; i < _slotCount; i++)
        {
            PointerSlot s = _slots[i]!;
            s.Pending = re(s.Pending);
            s.Target = re(s.Target);
            // The element a touch contact started on is held from the finger going down until it lifts, across any number of flushes.
            s.TouchTarget = re(s.TouchTarget);
        }
    }
}
