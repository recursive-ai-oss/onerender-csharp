using OneRender.Style;
using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Css;

namespace OneRender.Interaction;

/// <summary>Why an element received focus. It decides <c>:focus-visible</c> (Selectors 4 §11, HTML §6.6.4).</summary>
public enum FocusReason : byte
{
    /// <summary>A script (the host calling <see cref="InteractivePage.Focus(Node, FocusReason, bool, CancellationToken)"/>). The element shows focus unless the last user input was a pointer and the previously focused element did not show it.</summary>
    Script = 0,

    /// <summary>A pointer press. Only text-entry controls and editing hosts then match <c>:focus-visible</c>.</summary>
    PointingDevice = 1,

    /// <summary>The keyboard (Tab navigation or another key). The element matches <c>:focus-visible</c>.</summary>
    Keyboard = 2,
}

/// <summary>The interaction pseudo-classes of an element, as a set.</summary>
[Flags]
public enum ElementStates : byte
{
    /// <summary>None.</summary>
    None = 0,

    /// <summary><c>:hover</c>: the element is the hovered one or an ancestor of it.</summary>
    Hover = 1,

    /// <summary><c>:active</c>: the element is the pressed one or an ancestor of it.</summary>
    Active = 2,

    /// <summary><c>:focus</c>: the element is the focused one.</summary>
    Focus = 4,

    /// <summary><c>:focus-within</c>: the element is the focused one or an ancestor of it.</summary>
    FocusWithin = 8,

    /// <summary><c>:focus-visible</c>: the element is focused and the focus should be shown.</summary>
    FocusVisible = 16,
}

/// <summary>One element whose interaction states changed.</summary>
public readonly struct ElementStateChange
{
    internal ElementStateChange(Node element, ElementStates before, ElementStates after)
    {
        Element = element;
        Before = before;
        After = after;
    }

    /// <summary>The element.</summary>
    public Node Element { get; }

    /// <summary>The states it had before.</summary>
    public ElementStates Before { get; }

    /// <summary>The states it has now.</summary>
    public ElementStates After { get; }

    /// <summary>The states that differ.</summary>
    public ElementStates Changed => Before ^ After;
}

/// <summary>
/// The seam for incremental restyling: after hover, active or focus changes, the page tells the handler which elements' states
/// changed and with which new <see cref="StyleContext"/>. A handler that restyles, relays out and repaints only what is affected
/// returns true. When there is no handler, or it returns false, the page restyles and relays out the whole document.
/// </summary>
public interface IStateChangeHandler
{
    /// <summary>Called once per input event that changed states, before the page applies them itself.</summary>
    /// <param name="page">The page.</param>
    /// <param name="changes">The elements whose states changed (each at most once), valid during the call.</param>
    /// <param name="context">The style context that now holds the hover, active and focus elements.</param>
    /// <returns>True when the handler has brought the page up to date, so the page does nothing more.</returns>
    bool ElementStatesChanged(InteractivePage page, ReadOnlySpan<ElementStateChange> changes, StyleContext context);
}

/// <summary>What an input call did, for the host to decide what to repaint.</summary>
[Flags]
public enum InputOutcome : byte
{
    /// <summary>Nothing visible happened.</summary>
    None = 0,

    /// <summary>A listener (or the engine) canceled the main event, so its default action did not run.</summary>
    DefaultPrevented = 1,

    /// <summary>Some scroll position changed; the display list can be brought up to date with <c>Painter.PatchScroll</c>.</summary>
    Scrolled = 2,

    /// <summary>Hover, active or focus states changed.</summary>
    StatesChanged = 4,

    /// <summary>The page was restyled and laid out again: <see cref="InteractivePage.Page"/> is a new object and the display list must be painted again. Also set when a document shown in a frame of the page changed (the frame is painted into this page's list, so paint again; <see cref="InteractivePage.Page"/> may be the same object).</summary>
    Relaid = 8,

    /// <summary>Focus moved to another element or was cleared.</summary>
    FocusChanged = 16,

    /// <summary>
    /// <see cref="InteractivePage.Advance"/> changed the page. Without <see cref="Relaid"/> only transform or opacity changed and
    /// <see cref="InteractivePage.PatchAnimations"/> brings the display list up to date; with it, paint again.
    /// </summary>
    Animated = 32,

    /// <summary>The caret, selection or IME preedit of a text control changed (or the caret blinked): paint again. <see cref="Relaid"/> is set as well when the text itself changed.</summary>
    EditChanged = 64,

    /// <summary>A control asked the host for something (a file chooser) and no host took the request; see <see cref="InteractivePage.UnavailableRequest"/>.</summary>
    HostUnavailable = 128,
}

/// <summary>Values for the host-dependent numbers of input handling.</summary>
public sealed class InteractionOptions
{
    /// <summary>Longest time between two presses that count as a double click, in the host's time units (milliseconds). Default 500.</summary>
    public double DoubleClickInterval { get; init; } = 500;

    /// <summary>Furthest the pointer may move between two presses of a double click, in CSS px. Default 5.</summary>
    public double DoubleClickDistance { get; init; } = 5;

    /// <summary>
    /// Whether the page runs HTML §6.11 drag and drop itself: a press on a draggable element or a selection, followed by pointer movement, fires
    /// <c>dragstart</c> and the rest as <see cref="DragEvent"/>s with a <see cref="DataTransfer"/>. Default false, so a host that implements drag
    /// from pointer events (or a script runtime that supplies its own <c>DataTransfer</c>) sees only the pointer events it always did.
    /// </summary>
    public bool DragAndDrop { get; init; }

    /// <summary>CSS px the pointer must travel with the primary button held, from where it went down on a draggable element or a selection, before a drag starts (<c>dragstart</c>). Default 4.</summary>
    public double DragStartDistance { get; init; } = 4;

    /// <summary>
    /// CSS px a touch contact must travel from where it went down before the browser may take it over to scroll (and then fire
    /// <c>pointercancel</c>). Default 15, the touch slop of a phone-sized screen.
    /// </summary>
    public double TouchSlop { get; init; } = 15;

    /// <summary>CSS px that one line of wheel or arrow-key scrolling covers. Default 40.</summary>
    public double LineScrollPixels { get; init; } = 40;

    /// <summary>The fraction of the scrollport that a page-wise scroll covers. Default 0.875.</summary>
    public double PageScrollFraction { get; init; } = 0.875;

    /// <summary>
    /// Whether Tab past the last (or first) focusable element wraps around to the other end. Default false, as in a browser: focus leaves the
    /// page (the element fires <c>blur</c> and <c>focusout</c>, then the window fires <c>blur</c>) so a host can move it to its own controls,
    /// and the next Tab enters the page again at the first element (a window <c>focus</c> first). Set true to cycle inside the page.
    /// </summary>
    public bool WrapTabNavigation { get; init; }

    /// <summary>
    /// How long the page may stay unchanged, in the host's milliseconds, before it frees what only makes its next update quick
    /// (<see cref="InteractivePage.TrimMemory"/>): the spare layout tree, the records that let a layout reuse the one before, the
    /// painter's working arrays, the hit-test index and the spare display list. The first change after that is laid out and painted in
    /// full, which takes noticeable time on a page of tens of thousands of boxes. The trim runs inside <see cref="InteractivePage.Advance"/>;
    /// <see cref="InteractivePage.NextIdleTrimTime"/> tells a host when to call it. Default 0: never.
    /// </summary>
    public double IdleTrimMs { get; init; }

    /// <summary>The page's animation clock at creation, in the host's milliseconds. Animations and transitions started by the first style begin at this time. Default 0.</summary>
    public double AnimationStartTime { get; init; }

    /// <summary>Receives the exceptions listeners throw during dispatch (set on <see cref="InteractivePage.Events"/> as <see cref="EventDispatcher.ListenerExceptionHandler"/>). Default null: they are counted and dropped.</summary>
    public ListenerExceptionHandler? ListenerExceptionHandler { get; init; }
}

/// <summary>The kind of a <see cref="PointerInput"/>.</summary>
public enum PointerAction : byte
{
    /// <summary>The pointer moved (or its properties changed without a button change).</summary>
    Move,

    /// <summary>A button went down; <see cref="PointerInput.Button"/> says which.</summary>
    Down,

    /// <summary>A button went up.</summary>
    Up,

    /// <summary>The system canceled the pointer (for example a touch taken over by a gesture).</summary>
    Cancel,

    /// <summary>The pointer left the viewport.</summary>
    Leave,
}

/// <summary>A pointer input from the host. Positions are viewport CSS px; times are in the host's clock, in milliseconds.</summary>
public readonly struct PointerInput
{
    /// <summary>What happened.</summary>
    public PointerAction Action { get; init; }

    /// <summary>Viewport x.</summary>
    public double X { get; init; }

    /// <summary>Viewport y.</summary>
    public double Y { get; init; }

    /// <summary>For <see cref="PointerAction.Down"/> and <see cref="PointerAction.Up"/>: the button that changed, numbered as UI Events does (0 primary, 1 auxiliary, 2 secondary, 3 back, 4 forward).</summary>
    public int Button { get; init; }

    /// <summary>The buttons that are down after this input.</summary>
    public MouseButtons Buttons { get; init; }

    /// <summary>The modifier keys held.</summary>
    public KeyModifiers Modifiers { get; init; }

    /// <summary>The host's time in milliseconds; used for event time stamps and the double-click interval.</summary>
    public double Time { get; init; }

    /// <summary>The pointer id; 1 for the mouse.</summary>
    public int PointerId { get; init; }

    /// <summary>
    /// <c>mouse</c> (default), <c>pen</c> or <c>touch</c>. Null means <c>mouse</c>. A pen hovers like a mouse; a touch contact does not: its
    /// boundary events come with the press and release, its compatibility mouse events follow Pointer Events §11.3, and a press is captured by
    /// the element it lands on (Pointer Events §9.4).
    /// </summary>
    public string? PointerType { get; init; }

    /// <summary>Pressure 0 to 1; 0.5 while a button is down and 0 otherwise when left at 0 for a mouse.</summary>
    public double Pressure { get; init; }

    /// <summary>
    /// The click count the system reports for a <see cref="PointerAction.Down"/> (1 for a single press, 2 for a double press, and so on), as an
    /// operating system gives it. It becomes <c>detail</c> of <c>mousedown</c>, <c>mouseup</c> and <c>click</c>; a count of 2 also fires
    /// <c>dblclick</c> (UI Events §3.5). 0, the default, means the host gives none: the page counts presses of the same button that stay
    /// within <see cref="InteractionOptions.DoubleClickInterval"/> and <see cref="InteractionOptions.DoubleClickDistance"/>.
    /// </summary>
    public int ClickCount { get; init; }

    /// <summary>The width of the contact geometry in CSS px; 0, the default, means 1 (a mouse). A touch contact reports its size here.</summary>
    public double Width { get; init; }

    /// <summary>The height of the contact geometry in CSS px; 0, the default, means 1.</summary>
    public double Height { get; init; }

    /// <summary>Pen tilt in degrees from -90 to 90 around the Y axis (Pointer Events §4.1). Default 0.</summary>
    public double TiltX { get; init; }

    /// <summary>Pen tilt in degrees from -90 to 90 around the X axis. Default 0.</summary>
    public double TiltY { get; init; }

    /// <summary>Pen rotation around its own axis in degrees, 0 to 359. Default 0.</summary>
    public double Twist { get; init; }

    /// <summary>Pen barrel pressure, -1 to 1. Default 0.</summary>
    public double TangentialPressure { get; init; }

    /// <summary>
    /// True when the pointer is not the primary pointer of its type (the second finger of a multi-touch gesture). Only a primary pointer
    /// produces compatibility mouse events (Pointer Events §4.1.2). Default false: the pointer is primary.
    /// </summary>
    public bool NotPrimary { get; init; }
}

/// <summary>What <see cref="InteractivePage.SetPointerCapture"/> and <see cref="InteractivePage.ReleasePointerCapture"/> did (Pointer Events §9.2, §9.3).</summary>
public enum PointerCaptureResult : byte
{
    /// <summary>The call took effect. For release: capture was pending or active for the element and is now cleared.</summary>
    Applied,

    /// <summary>Nothing happened and nothing is wrong: the pointer has no button down (set), or the element did not hold the capture (release).</summary>
    NoEffect,

    /// <summary>The pointer id names no active pointer; script reports a <c>NotFoundError</c>.</summary>
    InvalidPointerId,

    /// <summary>The element is not in the document; script reports an <c>InvalidStateError</c>.</summary>
    NotConnected,
}

/// <summary>A wheel input from the host.</summary>
public readonly struct WheelInput
{
    /// <summary>Pointer x in the viewport.</summary>
    public double X { get; init; }

    /// <summary>Pointer y in the viewport.</summary>
    public double Y { get; init; }

    /// <summary>Horizontal delta; positive scrolls toward the end (right).</summary>
    public double DeltaX { get; init; }

    /// <summary>Vertical delta; positive scrolls toward the end (down).</summary>
    public double DeltaY { get; init; }

    /// <summary>The unit of the deltas. Default pixels.</summary>
    public WheelDeltaMode Mode { get; init; }

    /// <summary>The buttons down.</summary>
    public MouseButtons Buttons { get; init; }

    /// <summary>The modifier keys held.</summary>
    public KeyModifiers Modifiers { get; init; }

    /// <summary>The host's time in milliseconds.</summary>
    public double Time { get; init; }

    /// <summary>
    /// True when the host has taken the wheel turn for itself (Ctrl+wheel as page zoom, say): the <c>wheel</c> event still reaches the page's
    /// listeners, which may see it, but the turn causes no default scroll. Default false.
    /// </summary>
    public bool HostConsumed { get; init; }
}

/// <summary>A key input from the host.</summary>
public readonly struct KeyInput
{
    /// <summary>True for a key press, false for a release.</summary>
    public bool Down { get; init; }

    /// <summary>The key value (UI Events Key Values): <c>a</c>, <c>Tab</c>, <c>Enter</c>, <c>ArrowDown</c>, <c>PageDown</c>, <c> </c> for space.</summary>
    public string Key { get; init; }

    /// <summary>The physical key (UI Events Code Values), such as <c>KeyA</c> or <c>Space</c>; may be empty.</summary>
    public string? Code { get; init; }

    /// <summary>True when the key repeats because it is held.</summary>
    public bool Repeat { get; init; }

    /// <summary>The modifier keys held.</summary>
    public KeyModifiers Modifiers { get; init; }

    /// <summary>
    /// The Latin letter, <c>a</c> to <c>z</c> in either case, that the keyboard layout gives this key for shortcuts, for a layout whose
    /// <see cref="Key"/> is not Latin (Ctrl+C on a Russian keyboard reports <c>с</c>). Editing shortcuts match it when it is set and
    /// <see cref="Key"/> otherwise, and <c>keyCode</c> is its upper case; when it is not set, <see cref="Key"/> alone settles <c>keyCode</c>
    /// for letters, digits and unshifted punctuation, with <see cref="Code"/> for the rest. <c>key</c>, <c>code</c> and the events are
    /// unchanged, and it is no shortcut with Alt or AltGr held. Default <c>'\0'</c>, not set; any other character is ignored.
    /// </summary>
    public char ShortcutLetter { get; init; }

    private static readonly string[] LatinLetters = ["a", "b", "c", "d", "e", "f", "g", "h", "i", "j", "k", "l", "m", "n", "o", "p", "q", "r", "s", "t", "u", "v", "w", "x", "y", "z"];

    // What an editing shortcut matches: the layout's Latin letter where the host gives one, else the key.
    internal string ShortcutKey =>
        char.IsAsciiLetter(ShortcutLetter) && (Modifiers & KeyModifiers.Alt) == 0 ? LatinLetters[(ShortcutLetter | 0x20) - 'a'] : Key ?? string.Empty;

    /// <summary>True during IME composition.</summary>
    public bool IsComposing { get; init; }

    /// <summary>
    /// True when this key produces text that the host delivers separately, right after it, through <see cref="InteractivePage.InsertText"/>
    /// (a key event followed by its own text event, as Win32, Wayland and X11 report a typed letter). The key still fires <c>keydown</c> and
    /// <c>keypress</c> with <c>isComposing</c> false and a page may cancel them, but it does not edit a field itself; the text does. A
    /// cancelled <c>keydown</c> or <c>keypress</c> makes the next <see cref="InteractivePage.InsertText"/> do nothing (UI Events: a canceled
    /// keydown cancels the character input that follows). Ignored for keys that type no character (Enter, Tab, arrows, Backspace) and for
    /// Ctrl or Meta shortcuts. Default false: the key types its own character.
    /// </summary>
    public bool TextFollows { get; init; }

    /// <summary>The host's time in milliseconds.</summary>
    public double Time { get; init; }
}
