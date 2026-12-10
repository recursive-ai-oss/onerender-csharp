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

    /// <summary>
    /// The interactive page that shows the document of an <c>iframe</c>, <c>object</c> or <c>embed</c> element, so a host can attach listeners
    /// in it, move its focus or read its state. It exists once the element has been painted at its current size.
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
        return !node.IsNull && frames.TryFindLive(node, out page);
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

        if (_focusFrame is not null && !frames.Contains(_focusFrame))
        {
            _focusFrame = null;
        }

        _pointerFrame = null;
        _generation++;
        return InputOutcome.Relaid;
    }

    // The frame under a viewport point: its page, the point in the frame's viewport, and the element of this page that holds it.
    private bool TryFrameAt(double x, double y, out InteractivePage? frame, out double originX, out double originY, out Node holder)
    {
        frame = null;
        originX = originY = 0;
        holder = default;
        if (_page.Styled.Frames is not { } frames || !_hits.HitTest(x, y, out HitResult hit))
        {
            return false;
        }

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
        bool inside = input.Action != PointerAction.Leave && TryFrameAt(input.X, input.Y, out frame, out ox, out oy, out holder);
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

            if (input.Action == PointerAction.Down && _focusFrame is not null)
            {
                outcome |= FromFrame(_focusFrame.Blur(ct));
                _focusFrame = null;
            }

            return false;
        }

        if (_pointerFrame is not null && !ReferenceEquals(_pointerFrame, frame))
        {
            outcome |= FromFrame(_pointerFrame.HandlePointer(input with { Action = PointerAction.Leave }, ct));
        }

        _pointerFrame = frame;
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

        if (input.Action == PointerAction.Down)
        {
            if (!ReferenceEquals(_focusFrame, frame))
            {
                if (_focusFrame is not null)
                {
                    outcome |= FromFrame(_focusFrame.Blur(ct));
                }

                // Focus moves into the frame: nothing in this document keeps it.
                outcome |= Focus(default(Node), FocusReason.PointingDevice, false, ct);
                _focusFrame = frame;
            }
        }

        PointerInput inner = input with { X = input.X - ox, Y = input.Y - oy };
        outcome |= FromFrame(frame!.HandlePointer(in inner, ct));
        return true;
    }

    // A wheel turn over a frame goes to it first; what it cannot scroll (it is at its end) chains to this document.
    private bool TryRouteWheelToFrame(in WheelInput input, CancellationToken ct, out InputOutcome outcome)
    {
        outcome = InputOutcome.None;
        if (!TryFrameAt(input.X, input.Y, out InteractivePage? frame, out double ox, out double oy, out _))
        {
            return false;
        }

        WheelInput inner = input with { X = input.X - ox, Y = input.Y - oy };
        InputOutcome o = frame!.HandleWheel(in inner, ct);
        if ((o & (InputOutcome.Scrolled | InputOutcome.DefaultPrevented)) == 0)
        {
            return false;
        }

        outcome = FromFrame(o);
        return true;
    }

    // Keys go to the frame that has focus.
    private bool TryRouteKeyToFrame(in KeyInput input, CancellationToken ct, out InputOutcome outcome)
    {
        outcome = InputOutcome.None;
        if (_focusFrame is null || !_focused.IsNull)
        {
            return false;
        }

        outcome = FromFrame(_focusFrame.HandleKey(in input, ct));
        return true;
    }

    // Focus given to an element of this document takes it from a frame.
    private InputOutcome LeaveFrameFocus(CancellationToken ct)
    {
        if (_focusFrame is null)
        {
            return InputOutcome.None;
        }

        InteractivePage frame = _focusFrame;
        _focusFrame = null;
        return FromFrame(frame.Blur(ct));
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

    private bool FramesAnimating => _page.Styled.Frames is { } frames && frames.IsAnimating;
}
