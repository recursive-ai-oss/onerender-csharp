using RecursiveAI.OneHtml;
using H = RecursiveAI.OneHtml.Events;

namespace OneRender.Interaction;

/// <summary>The phase an event is in while it is dispatched (DOM Standard §2.2, <c>Event.eventPhase</c>).</summary>
public enum EventPhase : byte
{
    /// <summary>The event is not being dispatched.</summary>
    None = 0,

    /// <summary>Travelling from the window down to the target's parent.</summary>
    Capturing = 1,

    /// <summary>At the target.</summary>
    AtTarget = 2,

    /// <summary>Travelling from the target's parent up to the window.</summary>
    Bubbling = 3,
}

/// <summary>Modifier keys held during an input event (UI Events §3.7.3, <c>KeyboardEvent.getModifierState</c>).</summary>
[Flags]
public enum KeyModifiers : byte
{
    /// <summary>None held.</summary>
    None = 0,

    /// <summary>Alt (Option).</summary>
    Alt = 1,

    /// <summary>Control.</summary>
    Control = 2,

    /// <summary>Meta (Command, Windows key).</summary>
    Meta = 4,

    /// <summary>Shift.</summary>
    Shift = 8,
}

/// <summary>The mouse buttons that are down, as the <c>buttons</c> bit field of UI Events §3.4.1 numbers them.</summary>
[Flags]
public enum MouseButtons : ushort
{
    /// <summary>No button.</summary>
    None = 0,

    /// <summary>Primary (usually left).</summary>
    Primary = 1,

    /// <summary>Secondary (usually right).</summary>
    Secondary = 2,

    /// <summary>Auxiliary (usually the wheel button).</summary>
    Auxiliary = 4,

    /// <summary>The fourth button (back).</summary>
    Back = 8,

    /// <summary>The fifth button (forward).</summary>
    Forward = 16,
}

/// <summary>
/// Something an event can be dispatched at: a node of the document (an element, or the document node) or the window.
/// The default value refers to nothing.
/// </summary>
public readonly struct EventTarget : IEquatable<EventTarget>
{
    private readonly Node _node;
    private readonly bool _window;

    private EventTarget(Node node, bool window)
    {
        _node = node;
        _window = window;
    }

    /// <summary>The window, the last target of every event path except <c>load</c>.</summary>
    public static EventTarget Window => new(default, true);

    /// <summary>A node as a target.</summary>
    /// <param name="node">An element or the document node; the null node gives the null target.</param>
    public static EventTarget Of(Node node) => new(node, false);

    /// <summary>The node, or the null node for the window and the null target.</summary>
    public Node Node => _node;

    /// <summary>True for the window.</summary>
    public bool IsWindow => _window;

    /// <summary>True for the default value.</summary>
    public bool IsNull => !_window && _node.IsNull;

    /// <summary>True when the target is an element.</summary>
    public bool IsElement => !_window && _node.IsElement;

    /// <summary>True when the target is the document node.</summary>
    public bool IsDocument => !_window && !_node.IsNull && _node.Kind == NodeKind.Document;

    /// <summary>Wraps a node as a target.</summary>
    /// <param name="node">The node.</param>
    public static implicit operator EventTarget(Node node) => Of(node);

    /// <inheritdoc />
    public bool Equals(EventTarget other) => _window == other._window && _node.Equals(other._node);

    /// <inheritdoc />
    public override bool Equals(object? obj) => obj is EventTarget t && Equals(t);

    /// <inheritdoc />
    public override int GetHashCode() => _window ? -1 : _node.GetHashCode();

    /// <summary>Equality.</summary>
    public static bool operator ==(EventTarget left, EventTarget right) => left.Equals(right);

    /// <summary>Inequality.</summary>
    public static bool operator !=(EventTarget left, EventTarget right) => !left.Equals(right);

    /// <inheritdoc />
    public override string ToString() => _window ? "window" : _node.IsNull ? "(null)" : _node.ToString();
}


/// <summary>
/// A DOM <c>Event</c> (named <c>DomEvent</c> because <c>Event</c> is a reserved word in some .NET languages) (DOM Standard §2.2). The engine dispatches events of its own kind (<see cref="MouseEvent"/>, <see cref="KeyboardEvent"/>
/// and so on) and a host, or a later script runtime, can create and dispatch any other with <see cref="EventDispatcher.Dispatch"/>.
/// </summary>
/// <remarks>
/// To keep input handling free of allocations the engine reuses its event objects: an event the engine dispatched is valid only
/// inside the listener call. A listener that wants to keep data copies it. The event is a view of the DOM event OneHtml dispatches,
/// so listeners added here and listeners added to the mutable document see the same dispatch.
/// </remarks>
public class DomEvent
{
    // The event OneHtml dispatches; this object is its host-side view (its HostData points back here).
    internal readonly H.DomEvent Inner;
    internal EventBridge? Ctx;
    private EventTarget[] _pathBuffer = [];
    private H.EventTargetRef[] _refBuffer = [];

    /// <summary>Creates an event that is not yet dispatched.</summary>
    /// <param name="type">The event type, such as <c>click</c>. Compared ordinally and case-sensitively.</param>
    /// <param name="bubbles">Whether the event bubbles. Default false.</param>
    /// <param name="cancelable">Whether <see cref="PreventDefault"/> has an effect. Default false.</param>
    /// <exception cref="ArgumentNullException"><paramref name="type"/> is null.</exception>
    public DomEvent(string type, bool bubbles = false, bool cancelable = false)
        : this(new H.DomEvent(), type, bubbles, cancelable)
    {
    }

    private protected DomEvent(H.DomEvent inner, string type, bool bubbles, bool cancelable)
    {
        ArgumentNullException.ThrowIfNull(type);
        Inner = inner;
        inner.Reset(type, bubbles, cancelable, false);
        inner.HostData = this;
    }

    // The view of an event OneHtml made itself (a forwarded label click, a focus event, input and change after a toggle).
    private protected DomEvent(H.DomEvent inner, EventBridge ctx)
    {
        Inner = inner;
        Ctx = ctx;
        inner.HostData = this;
    }

    /// <summary>The event type.</summary>
    public string Type => Inner.Type;

    /// <summary>Whether the event goes through the bubbling phase.</summary>
    public bool Bubbles => Inner.Bubbles;

    /// <summary>Whether <see cref="PreventDefault"/> can cancel the event.</summary>
    public bool Cancelable => Inner.Cancelable;

    /// <summary>
    /// Whether the event crosses shadow root boundaries (DOM Standard §2.2). False by default for events a caller creates; the engine sets
    /// it as UI Events says for each type it dispatches (true for pointer, mouse, wheel, key, focus, composition and input events, except
    /// <c>mouseenter</c>, <c>mouseleave</c>, <c>pointerenter</c> and <c>pointerleave</c>).
    /// </summary>
    public bool Composed
    {
        get => Inner.Composed;
        init => Inner.Reset(Inner.Type, Inner.Bubbles, Inner.Cancelable, value);
    }

    /// <summary>True for events the engine made from host input, false for events created by a caller.</summary>
    public bool IsTrusted
    {
        get => Inner.IsTrusted;
        internal set => Inner.IsTrusted = value;
    }

    /// <summary>The time the event was created, in the host's clock (milliseconds); 0 when the host gave none.</summary>
    public double TimeStamp
    {
        get => Inner.TimeStamp;
        internal set => Inner.TimeStamp = value;
    }

    /// <summary>
    /// The target the event was dispatched at, as the listener that is running sees it: retargeted to the shadow host when the listener
    /// is outside a shadow tree that holds the real target (DOM Standard §2.9). After dispatch it keeps the last value, except that it is
    /// null when that was inside a shadow tree.
    /// </summary>
    public EventTarget Target => Ctx is null ? default : Ctx.ToTarget(Inner.Target);

    /// <summary>The target whose listeners are running; null outside dispatch.</summary>
    public EventTarget CurrentTarget => Ctx is null ? default : Ctx.ToTarget(Inner.CurrentTarget);

    /// <summary>The current phase.</summary>
    public EventPhase Phase => (EventPhase)(byte)Inner.EventPhase;

    /// <summary>True when a cancelable event had <see cref="PreventDefault"/> called by a non-passive listener.</summary>
    public bool DefaultPrevented => Inner.DefaultPrevented;

    /// <summary>True while the event is being dispatched.</summary>
    public bool IsDispatching => Inner.IsDispatching;

    /// <summary>The legacy alias of <see cref="StopPropagation"/>: reading it tells whether propagation was stopped; setting it true stops it.</summary>
    public bool CancelBubble
    {
        get => Inner.CancelBubble;
        set
        {
            if (value)
            {
                Inner.StopPropagation();
            }
        }
    }

    /// <summary>
    /// The targets of the event path from the target outward, valid during dispatch; empty otherwise (DOM Standard §2.9,
    /// <c>composedPath()</c>). Nodes inside a closed shadow tree are left out for listeners outside it.
    /// </summary>
    /// <returns>The path. The span is only valid until the event dispatch ends.</returns>
    public ReadOnlySpan<EventTarget> ComposedPath()
    {
        if (!Inner.IsDispatching || Ctx is null)
        {
            return default;
        }

        int n = Inner.ComposedPath(_refBuffer);
        if (n > _refBuffer.Length)
        {
            _refBuffer = new H.EventTargetRef[n];
            _pathBuffer = new EventTarget[n];
            n = Inner.ComposedPath(_refBuffer);
        }

        if (_pathBuffer.Length < n)
        {
            _pathBuffer = new EventTarget[Math.Max(n, 8)];
            _refBuffer = new H.EventTargetRef[_pathBuffer.Length];
            n = Inner.ComposedPath(_refBuffer);
        }

        for (int i = 0; i < n; i++)
        {
            _pathBuffer[i] = Ctx.ToTarget(_refBuffer[i]);
        }

        return new ReadOnlySpan<EventTarget>(_pathBuffer, 0, n);
    }

    /// <summary>Cancels the event's default action when it is cancelable and the current listener is not passive.</summary>
    public void PreventDefault() => Inner.PreventDefault();

    /// <summary>Stops the event from reaching the listeners of later targets on the path. Listeners of the current target still run.</summary>
    public void StopPropagation() => Inner.StopPropagation();

    /// <summary>Stops the event from reaching any further listener, including later ones on the current target.</summary>
    public void StopImmediatePropagation() => Inner.StopImmediatePropagation();

    // Prepares a reused event for its next dispatch. The engine's events are user agent events, so they are trusted.
    internal void Reset(string type, bool bubbles, bool cancelable, double timeStamp)
    {
        Inner.Reset(type, bubbles, cancelable, ComposedFor(type));
        Inner.IsTrusted = true;
        Inner.TimeStamp = timeStamp;
    }

    // Finishes what needs the page's node numbering, just before the dispatch.
    internal virtual void Prepare()
    {
    }

    // UI Events: which of the types the engine fires cross shadow boundaries. mouseenter and the like are fired at each element and do not.
    internal static bool ComposedFor(string type)
    {
        // HTML §6.11.4: every drag-and-drop event crosses shadow boundaries, dragenter and dragleave included.
        if (type.StartsWith("drag", StringComparison.Ordinal) || type == "drop")
        {
            return true;
        }

        if (type.EndsWith("enter", StringComparison.Ordinal) || type.EndsWith("leave", StringComparison.Ordinal))
        {
            return false;
        }

        return type.StartsWith("mouse", StringComparison.Ordinal) || type.StartsWith("pointer", StringComparison.Ordinal)
            || type.StartsWith("key", StringComparison.Ordinal) || type.StartsWith("composition", StringComparison.Ordinal)
            || type.StartsWith("focus", StringComparison.Ordinal)
            || type is "click" or "dblclick" or "auxclick" or "contextmenu" or "wheel" or "focus" or "blur" or "input" or "beforeinput"
                or "copy" or "cut" or "paste" or "gotpointercapture" or "lostpointercapture" or "touchstart" or "touchmove" or "touchend" or "touchcancel";
    }

    internal static KeyModifiers FromHtml(H.EventModifiers m) =>
        ((m & H.EventModifiers.Alt) != 0 ? KeyModifiers.Alt : 0) | ((m & H.EventModifiers.Control) != 0 ? KeyModifiers.Control : 0)
        | ((m & H.EventModifiers.Meta) != 0 ? KeyModifiers.Meta : 0) | ((m & H.EventModifiers.Shift) != 0 ? KeyModifiers.Shift : 0);

    internal static H.EventModifiers ToHtml(KeyModifiers m) =>
        ((m & KeyModifiers.Alt) != 0 ? H.EventModifiers.Alt : 0) | ((m & KeyModifiers.Control) != 0 ? H.EventModifiers.Control : 0)
        | ((m & KeyModifiers.Meta) != 0 ? H.EventModifiers.Meta : 0) | ((m & KeyModifiers.Shift) != 0 ? H.EventModifiers.Shift : 0);

    // The view of an event that OneHtml made: the most specific public type.
    internal static DomEvent Wrap(H.DomEvent h, EventBridge ctx) => h switch
    {
        H.TouchEvent t => new TouchEvent(t, ctx),
        H.PointerEvent p => new PointerEvent(p, ctx),
        H.WheelEvent w => new WheelEvent(w, ctx),
        H.DragEvent d => new DragEvent(d, ctx),
        H.MouseEvent m => new MouseEvent(m, ctx),
        H.KeyboardEvent k => new KeyboardEvent(k, ctx),
        H.FocusEvent f => new FocusEvent(f, ctx),
        H.InputEvent i => new InputEvent(i, ctx),
        H.CompositionEvent c => new CompositionEvent(c, ctx),
        H.SubmitEvent s => new SubmitEvent(s, ctx),
        H.UiEvent u => new UIEvent(u, ctx),
        _ => new DomEvent(h, ctx),
    };
}

/// <summary>A UI Events <c>UIEvent</c>: an event with a <see cref="Detail"/> (UI Events §3.2).</summary>
public class UIEvent : DomEvent
{
    private readonly H.UiEvent _ui;

    /// <summary>Creates a UI event.</summary>
    /// <param name="type">The type.</param>
    /// <param name="bubbles">Whether it bubbles.</param>
    /// <param name="cancelable">Whether it is cancelable.</param>
    public UIEvent(string type, bool bubbles = false, bool cancelable = false)
        : this(new H.UiEvent(), type, bubbles, cancelable)
    {
    }

    private protected UIEvent(H.UiEvent inner, string type, bool bubbles, bool cancelable)
        : base(inner, type, bubbles, cancelable) => _ui = inner;

    internal UIEvent(H.UiEvent inner, EventBridge ctx)
        : base(inner, ctx) => _ui = inner;

    /// <summary>The click count for mouse events, and 0 for events that carry no detail.</summary>
    public int Detail
    {
        get => _ui.Detail;
        internal set => _ui.Detail = value;
    }
}

/// <summary>One point of contact of a <see cref="TouchEvent"/> (Touch Events §5, <c>Touch</c>). Coordinates are CSS px.</summary>
public sealed class Touch
{
    internal Touch(EventTarget target, int identifier, double x, double y, double pageX, double pageY, double screenX, double screenY, double radiusX, double radiusY, double rotationAngle, double force)
    {
        Target = target;
        Identifier = identifier;
        ClientX = x;
        ClientY = y;
        PageX = pageX;
        PageY = pageY;
        ScreenX = screenX;
        ScreenY = screenY;
        RadiusX = radiusX;
        RadiusY = radiusY;
        RotationAngle = rotationAngle;
        Force = force;
    }

    /// <summary>Identifies the contact for as long as it lasts: a small integer counted from 0 within a touch sequence and reused once every contact has lifted, as Chrome numbers them. It is not the pointer id (<c>PointerEvent.pointerId</c> is unchanged).</summary>
    public int Identifier { get; }

    /// <summary>The element the contact started on, retargeted for the listener that is running.</summary>
    public EventTarget Target { get; }

    /// <summary>X in the viewport.</summary>
    public double ClientX { get; }

    /// <summary>Y in the viewport.</summary>
    public double ClientY { get; }

    /// <summary>X in the page, which is the viewport position plus the scroll offset.</summary>
    public double PageX { get; }

    /// <summary>Y in the page.</summary>
    public double PageY { get; }

    /// <summary>X on the screen.</summary>
    public double ScreenX { get; }

    /// <summary>Y on the screen.</summary>
    public double ScreenY { get; }

    /// <summary>Half the width of the contact area; 0.5 times the pointer's width.</summary>
    public double RadiusX { get; }

    /// <summary>Half the height of the contact area.</summary>
    public double RadiusY { get; }

    /// <summary>Rotation of the contact ellipse in degrees, from 0 up to 90; the input's twist modulo 90, 0 when the host gives none.</summary>
    public double RotationAngle { get; }

    /// <summary>Pressure from 0 to 1.</summary>
    public double Force { get; }
}

/// <summary>The OneHtml touch event the engine fires: it keeps the values OneHtml's touch points do not carry.</summary>
internal sealed class TouchHtmlEvent : H.TouchEvent
{
    internal double[] Extra = [];
}

/// <summary>A Touch Events <c>TouchEvent</c> (Touch Events §4): <c>touchstart</c>, <c>touchmove</c>, <c>touchend</c> and <c>touchcancel</c>, fired after the pointer event of the same contact.</summary>
public sealed class TouchEvent : UIEvent
{
    private readonly H.TouchEvent _t;

    /// <summary>Creates a touch event with no touches.</summary>
    /// <param name="type">The type.</param>
    /// <param name="bubbles">Whether it bubbles.</param>
    /// <param name="cancelable">Whether it is cancelable.</param>
    public TouchEvent(string type, bool bubbles = false, bool cancelable = false)
        : base(new TouchHtmlEvent(), type, bubbles, cancelable) => _t = (H.TouchEvent)Inner;

    internal TouchEvent(H.TouchEvent inner, EventBridge ctx)
        : base(inner, ctx) => _t = inner;

    internal H.TouchEvent Html => _t;

    /// <summary>Every contact on the surface.</summary>
    public IReadOnlyList<Touch> Touches => Make(_t.Touches, 0);

    /// <summary>The contacts that started on the event's target.</summary>
    public IReadOnlyList<Touch> TargetTouches => Make(_t.TargetTouches, _t.Touches.Length);

    /// <summary>The contacts this event is about.</summary>
    public IReadOnlyList<Touch> ChangedTouches => Make(_t.ChangedTouches, _t.Touches.Length + _t.TargetTouches.Length);

    /// <summary>The modifier keys held.</summary>
    public KeyModifiers Modifiers => FromHtml(_t.Modifiers);

    private Touch[] Make(H.TouchPoint[] points, int offset)
    {
        var list = new Touch[points.Length];
        double[] extra = _t is TouchHtmlEvent e ? e.Extra : [];
        for (int i = 0; i < points.Length; i++)
        {
            int k = (offset + i) * 8;
            double At(int j) => k + j < extra.Length ? extra[k + j] : 0;
            list[i] = new Touch(Ctx is null ? default : Ctx.ToTarget(points[i].Target), points[i].Identifier, points[i].ClientX, points[i].ClientY,
                At(0), At(1), At(2), At(3), At(4), At(5), At(6), At(7));
        }

        return list;
    }

    internal void Fill(EventBridge ctx, TouchRecord[] all, int allCount, TouchRecord[] onTarget, int targetCount, TouchRecord[] changed, int changedCount, KeyModifiers modifiers)
    {
        Ctx ??= ctx;
        int total = allCount + targetCount + changedCount;
        var points = new H.TouchPoint[total];
        var extra = new double[total * 8];
        int n = 0;
        for (int g = 0; g < 3; g++)
        {
            TouchRecord[] group = g == 0 ? all : g == 1 ? onTarget : changed;
            int count = g == 0 ? allCount : g == 1 ? targetCount : changedCount;
            for (int i = 0; i < count; i++)
            {
                TouchRecord r = group[i];
                points[n] = new H.TouchPoint { Identifier = r.Id, Target = ctx.ToRef(EventTarget.Of(r.Target)), ClientX = r.X, ClientY = r.Y };
                int k = n * 8;
                extra[k] = r.PageX;
                extra[k + 1] = r.PageY;
                extra[k + 2] = r.ScreenX;
                extra[k + 3] = r.ScreenY;
                extra[k + 4] = r.RadiusX;
                extra[k + 5] = r.RadiusY;
                extra[k + 6] = r.Rotation;
                extra[k + 7] = r.Force;
                n++;
            }
        }

        _t.Touches = points[..allCount];
        _t.TargetTouches = points[allCount..(allCount + targetCount)];
        _t.ChangedTouches = points[(allCount + targetCount)..];
        ((TouchHtmlEvent)_t).Extra = extra;
        _t.Modifiers = ToHtml(modifiers);
    }
}

/// <summary>What the page keeps of one touch contact for the touch events it fires.</summary>
internal readonly record struct TouchRecord(int Id, Node Target, double X, double Y, double PageX, double PageY, double ScreenX, double ScreenY, double RadiusX, double RadiusY, double Rotation, double Force);

/// <summary>A UI Events <c>FocusEvent</c> (UI Events §3.3).</summary>
public sealed class FocusEvent : UIEvent
{
    /// <summary>Creates a focus event.</summary>
    /// <param name="type">The type: <c>focus</c>, <c>blur</c>, <c>focusin</c> or <c>focusout</c>.</param>
    /// <param name="bubbles">Whether it bubbles.</param>
    public FocusEvent(string type, bool bubbles = false)
        : base(new H.FocusEvent(), type, bubbles, false)
    {
    }

    internal FocusEvent(H.FocusEvent inner, EventBridge ctx)
        : base(inner, ctx)
    {
    }

    /// <summary>The element losing focus (for <c>focus</c>/<c>focusin</c>) or gaining it (for <c>blur</c>/<c>focusout</c>), or null; retargeted for the listener that is running.</summary>
    public EventTarget RelatedTarget
    {
        get => Ctx is null ? default : Ctx.ToTarget(Inner.RelatedTarget);
        internal set => Inner.RelatedTarget = Ctx is null ? default : Ctx.ToRef(value);
    }
}

/// <summary>A UI Events <c>MouseEvent</c> (UI Events §3.4). Coordinates are CSS px.</summary>
public class MouseEvent : UIEvent
{
    private readonly H.MouseEvent _m;

    /// <summary>Creates a mouse event.</summary>
    /// <param name="type">The type.</param>
    /// <param name="bubbles">Whether it bubbles.</param>
    /// <param name="cancelable">Whether it is cancelable.</param>
    public MouseEvent(string type, bool bubbles = false, bool cancelable = false)
        : this(new H.MouseEvent(), type, bubbles, cancelable)
    {
    }

    private protected MouseEvent(H.MouseEvent inner, string type, bool bubbles, bool cancelable)
        : base(inner, type, bubbles, cancelable) => _m = inner;

    internal MouseEvent(H.MouseEvent inner, EventBridge ctx)
        : base(inner, ctx)
    {
        _m = inner;
        PageX = inner.ClientX;
        PageY = inner.ClientY;
    }

    /// <summary>The pointer's x in the viewport.</summary>
    public double ClientX
    {
        get => _m.ClientX;
        internal set => _m.ClientX = value;
    }

    /// <summary>The pointer's y in the viewport.</summary>
    public double ClientY
    {
        get => _m.ClientY;
        internal set => _m.ClientY = value;
    }

    /// <summary>The pointer's x in the document: <see cref="ClientX"/> plus the viewport's scroll offset.</summary>
    public double PageX { get; internal set; }

    /// <summary>The pointer's y in the document.</summary>
    public double PageY { get; internal set; }

    /// <summary>The pointer's x on the screen; the engine has no screen, so this equals <see cref="ClientX"/> unless the host supplies an origin.</summary>
    public double ScreenX
    {
        get => _m.ScreenX;
        internal set => _m.ScreenX = value;
    }

    /// <summary>The pointer's y on the screen.</summary>
    public double ScreenY
    {
        get => _m.ScreenY;
        internal set => _m.ScreenY = value;
    }

    /// <summary>The button that changed state: 0 primary, 1 auxiliary, 2 secondary, 3 back, 4 forward; 0 for events that change no button (UI Events §3.4.1).</summary>
    public int Button
    {
        get => _m.Button;
        internal set => _m.Button = (short)value;
    }

    /// <summary>The buttons down after the event.</summary>
    public MouseButtons Buttons
    {
        get => (MouseButtons)_m.Buttons;
        internal set => _m.Buttons = (ushort)value;
    }

    /// <summary>The modifier keys held.</summary>
    public KeyModifiers Modifiers
    {
        get => FromHtml(_m.Modifiers);
        internal set => _m.Modifiers = ToHtml(value);
    }

    /// <summary>The other element involved: the one left (<c>mouseover</c>, <c>mouseenter</c>) or entered (<c>mouseout</c>, <c>mouseleave</c>); null otherwise. Retargeted for the listener that is running.</summary>
    public EventTarget RelatedTarget
    {
        get => Ctx is null ? default : Ctx.ToTarget(Inner.RelatedTarget);
        internal set => Inner.RelatedTarget = Ctx is null ? default : Ctx.ToRef(value);
    }

    /// <summary>True when Alt was held.</summary>
    public bool AltKey => (Modifiers & KeyModifiers.Alt) != 0;

    /// <summary>True when Control was held.</summary>
    public bool CtrlKey => (Modifiers & KeyModifiers.Control) != 0;

    /// <summary>True when Meta was held.</summary>
    public bool MetaKey => (Modifiers & KeyModifiers.Meta) != 0;

    /// <summary>True when Shift was held.</summary>
    public bool ShiftKey => (Modifiers & KeyModifiers.Shift) != 0;
}

/// <summary>A Pointer Events <c>PointerEvent</c> (Pointer Events §4.1).</summary>
public sealed class PointerEvent : MouseEvent
{
    private readonly H.PointerEvent _p;

    /// <summary>Creates a pointer event.</summary>
    /// <param name="type">The type.</param>
    /// <param name="bubbles">Whether it bubbles.</param>
    /// <param name="cancelable">Whether it is cancelable.</param>
    public PointerEvent(string type, bool bubbles = false, bool cancelable = false)
        : this(new H.PointerEvent(), type, bubbles, cancelable)
    {
    }

    private PointerEvent(H.PointerEvent inner, string type, bool bubbles, bool cancelable)
        : base(inner, type, bubbles, cancelable)
    {
        _p = inner;
        inner.PointerType = "mouse";
    }

    internal PointerEvent(H.PointerEvent inner, EventBridge ctx)
        : base(inner, ctx) => _p = inner;

    /// <summary>The pointer's identifier; 1 for the mouse.</summary>
    public int PointerId
    {
        get => _p.PointerId;
        internal set => _p.PointerId = value;
    }

    /// <summary><c>mouse</c>, <c>pen</c> or <c>touch</c>.</summary>
    public string PointerType
    {
        get => _p.PointerType;
        internal set => _p.PointerType = value;
    }

    /// <summary>True for the primary pointer of its type.</summary>
    public bool IsPrimary
    {
        get => _p.IsPrimary;
        internal set => _p.IsPrimary = value;
    }

    /// <summary>Normalised pressure, 0 to 1.</summary>
    public double Pressure
    {
        get => _p.Pressure;
        internal set => _p.Pressure = (float)value;
    }

    /// <summary>The contact width in CSS px; 1 for a mouse.</summary>
    public double Width
    {
        get => _p.Width;
        internal set => _p.Width = value;
    }

    /// <summary>The contact height in CSS px; 1 for a mouse.</summary>
    public double Height
    {
        get => _p.Height;
        internal set => _p.Height = value;
    }

    /// <summary>The plane angle in degrees (-90 to 90) between the Y-Z plane and the plane that holds the pen's axis and the Y axis; 0 for a mouse or touch.</summary>
    public double TiltX
    {
        get => _p.TiltX;
        internal set => _p.TiltX = value;
    }

    /// <summary>The plane angle in degrees (-90 to 90) between the X-Z plane and the plane that holds the pen's axis and the X axis; 0 for a mouse or touch.</summary>
    public double TiltY
    {
        get => _p.TiltY;
        internal set => _p.TiltY = value;
    }

    /// <summary>The clockwise rotation of a pen around its own axis in degrees (0 to 359); 0 when the device reports none.</summary>
    public double Twist
    {
        get => _p.Twist;
        internal set => _p.Twist = value;
    }

    /// <summary>The normalized tangential (barrel) pressure, -1 to 1; 0 when the device reports none.</summary>
    public double TangentialPressure
    {
        get => _p.TangentialPressure;
        internal set => _p.TangentialPressure = (float)value;
    }
}

/// <summary>The unit of the deltas of a <see cref="WheelEvent"/> (UI Events §3.4.4, <c>deltaMode</c>).</summary>
public enum WheelDeltaMode : byte
{
    /// <summary>CSS px.</summary>
    Pixel = 0,

    /// <summary>Lines of text.</summary>
    Line = 1,

    /// <summary>Pages.</summary>
    Page = 2,
}

/// <summary>The <c>submit</c> event of a form (HTML §4.10.21.3): it bubbles and can be canceled; no navigation happens whatever the listeners do.</summary>
public sealed class SubmitEvent : DomEvent
{
    private readonly H.SubmitEvent _s;
    private readonly EventTarget _submitter;

    /// <summary>Creates the event.</summary>
    /// <param name="submitter">The button that submitted the form.</param>
    public SubmitEvent(EventTarget submitter)
        : base(new H.SubmitEvent("submit", true, true), "submit", true, true)
    {
        _s = (H.SubmitEvent)Inner;
        _submitter = submitter;
    }

    internal SubmitEvent(H.SubmitEvent inner, EventBridge ctx)
        : base(inner, ctx) => _s = inner;

    /// <summary>The button whose activation submitted the form.</summary>
    public EventTarget Submitter => Ctx is not null && !_s.Submitter.IsNull ? Ctx.ToTarget(_s.Submitter) : _submitter;

    internal override void Prepare()
    {
        if (!_submitter.IsNull && Ctx is not null)
        {
            _s.Submitter = Ctx.ToMutable(_submitter.Node);
        }
    }
}

/// <summary>A UI Events <c>WheelEvent</c> (UI Events §3.4.4). Positive deltas scroll content toward the start (the page moves down for a positive <see cref="DeltaY"/>).</summary>
public sealed class WheelEvent : MouseEvent
{
    private readonly H.WheelEvent _w;

    /// <summary>Creates a wheel event.</summary>
    /// <param name="type">The type, <c>wheel</c>.</param>
    public WheelEvent(string type = "wheel")
        : this(new H.WheelEvent(), type)
    {
    }

    private WheelEvent(H.WheelEvent inner, string type)
        : base(inner, type, true, true) => _w = inner;

    internal WheelEvent(H.WheelEvent inner, EventBridge ctx)
        : base(inner, ctx) => _w = inner;

    /// <summary>The horizontal delta in <see cref="DeltaMode"/> units.</summary>
    public double DeltaX
    {
        get => _w.DeltaX;
        internal set => _w.DeltaX = value;
    }

    /// <summary>The vertical delta in <see cref="DeltaMode"/> units.</summary>
    public double DeltaY
    {
        get => _w.DeltaY;
        internal set => _w.DeltaY = value;
    }

    /// <summary>The z delta in <see cref="DeltaMode"/> units.</summary>
    public double DeltaZ
    {
        get => _w.DeltaZ;
        internal set => _w.DeltaZ = value;
    }

    /// <summary>The unit of the deltas.</summary>
    public WheelDeltaMode DeltaMode
    {
        get => (WheelDeltaMode)_w.DeltaMode;
        internal set => _w.DeltaMode = (int)value;
    }
}

/// <summary>A UI Events <c>KeyboardEvent</c> (UI Events §3.7).</summary>
public sealed class KeyboardEvent : UIEvent
{
    private readonly H.KeyboardEvent _k;

    /// <summary>Creates a keyboard event.</summary>
    /// <param name="type">The type: <c>keydown</c> or <c>keyup</c>.</param>
    public KeyboardEvent(string type)
        : this(new H.KeyboardEvent(), type)
    {
    }

    private KeyboardEvent(H.KeyboardEvent inner, string type)
        : base(inner, type, true, true) => _k = inner;

    internal KeyboardEvent(H.KeyboardEvent inner, EventBridge ctx)
        : base(inner, ctx) => _k = inner;

    /// <summary>The key value (UI Events Key Values), such as <c>a</c>, <c>Enter</c>, <c>ArrowDown</c>.</summary>
    public string Key
    {
        get => _k.Key;
        internal set => _k.Key = value;
    }

    /// <summary>The physical key code (UI Events Code Values), such as <c>KeyA</c>.</summary>
    public string Code
    {
        get => _k.Code;
        internal set => _k.Code = value;
    }

    /// <summary>True when the key is held down and repeating.</summary>
    public bool Repeat
    {
        get => _k.Repeat;
        internal set => _k.Repeat = value;
    }

    /// <summary>True during IME composition.</summary>
    public bool IsComposing
    {
        get => _k.IsComposing;
        internal set => _k.IsComposing = value;
    }

    /// <summary>0 standard, 1 left, 2 right, 3 numpad.</summary>
    public int Location
    {
        get => _k.Location;
        internal set => _k.Location = value;
    }

    /// <summary>The legacy <c>keyCode</c> (UI Events, Legacy key models): the key's code on <c>keydown</c> and <c>keyup</c> (65 to 90 for letters whatever the case), the character code on <c>keypress</c>; 0 when the key has none.</summary>
    public int KeyCode
    {
        get => _k.KeyCode;
        internal set => _k.KeyCode = value;
    }

    /// <summary>The legacy <c>charCode</c>: the UTF-16 code unit of the character a <c>keypress</c> produces, 0 on <c>keydown</c> and <c>keyup</c>.</summary>
    public int CharCode
    {
        get => _k.CharCode;
        internal set => _k.CharCode = value;
    }

    /// <summary>The modifier keys held.</summary>
    public KeyModifiers Modifiers
    {
        get => FromHtml(_k.Modifiers);
        internal set => _k.Modifiers = ToHtml(value);
    }

    /// <summary>True when Alt was held.</summary>
    public bool AltKey => (Modifiers & KeyModifiers.Alt) != 0;

    /// <summary>True when Control was held.</summary>
    public bool CtrlKey => (Modifiers & KeyModifiers.Control) != 0;

    /// <summary>True when Meta was held.</summary>
    public bool MetaKey => (Modifiers & KeyModifiers.Meta) != 0;

    /// <summary>True when Shift was held.</summary>
    public bool ShiftKey => (Modifiers & KeyModifiers.Shift) != 0;
}
