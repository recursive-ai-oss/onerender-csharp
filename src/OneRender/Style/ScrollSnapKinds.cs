namespace OneRender.Style;

/// <summary>
/// <c>touch-action</c> (Pointer Events 3 §touch-action; CSS Pan and Zoom): the browser's own touch gestures the element permits. A bit set
/// means the gesture is allowed; <see cref="Auto"/> allows all, <see cref="None"/> none.
/// </summary>
[Flags]
public enum TouchActionKinds : byte
{
    /// <summary><c>none</c>: the browser handles no touch gesture here.</summary>
    None = 0,

    /// <summary>Panning with the finger moving left: <c>pan-left</c>, and half of <c>pan-x</c>.</summary>
    PanLeft = 1,

    /// <summary><c>pan-right</c>, and half of <c>pan-x</c>.</summary>
    PanRight = 2,

    /// <summary><c>pan-up</c>, and half of <c>pan-y</c>.</summary>
    PanUp = 4,

    /// <summary><c>pan-down</c>, and half of <c>pan-y</c>.</summary>
    PanDown = 8,

    /// <summary><c>pinch-zoom</c>.</summary>
    PinchZoom = 16,

    /// <summary><c>auto</c>: every gesture.</summary>
    Auto = 31,

    /// <summary><c>manipulation</c>: panning and pinch-zoom (it differs from <see cref="Auto"/> only in the double-tap zoom the engine has no part in).</summary>
    Manipulation = 31 | 32,
}

/// <summary><c>scroll-behavior</c> (CSSOM View §7.1): how a scroll box scrolls when a script or a fragment navigation moves it.</summary>
public enum ScrollBehaviorKind : byte
{
    /// <summary><c>auto</c>: the position changes at once.</summary>
    Auto,

    /// <summary><c>smooth</c>: the position moves over time, on the host's clock.</summary>
    Smooth,
}

/// <summary><c>overflow-anchor</c> (CSS Scroll Anchoring 1 §3).</summary>
public enum OverflowAnchorKind : byte
{
    /// <summary><c>auto</c>: the element may be chosen as a scroll anchor.</summary>
    Auto,

    /// <summary><c>none</c>: the element and its descendants are not eligible, and a scroll container with it is not anchored.</summary>
    None,
}

/// <summary>The axis of <c>scroll-snap-type</c> (CSS Scroll Snap 1 §4.1).</summary>
public enum ScrollSnapAxis : byte
{
    /// <summary><c>none</c>: the box is not a snap container.</summary>
    None,

    /// <summary><c>x</c>: snaps on the horizontal axis.</summary>
    X,

    /// <summary><c>y</c>: snaps on the vertical axis.</summary>
    Y,

    /// <summary><c>block</c>: the block axis (the vertical one, as only horizontal writing is laid out).</summary>
    Block,

    /// <summary><c>inline</c>: the inline axis (the horizontal one).</summary>
    Inline,

    /// <summary><c>both</c>: snaps on both axes.</summary>
    Both,

    /// <summary><c>pair</c>: snaps on both axes together, to one snap area that aligns on both.</summary>
    Pair,
}

/// <summary>The strictness of <c>scroll-snap-type</c> (CSS Scroll Snap 1 §4.1).</summary>
public enum ScrollSnapStrictness : byte
{
    /// <summary><c>proximity</c>: the box snaps only when a snap position is near (the default).</summary>
    Proximity,

    /// <summary><c>mandatory</c>: the box always rests on a snap position.</summary>
    Mandatory,
}

/// <summary>One axis of <c>scroll-snap-align</c> (CSS Scroll Snap 1 §5.1).</summary>
public enum ScrollSnapAlignKind : byte
{
    /// <summary><c>none</c>: the box defines no snap position on this axis.</summary>
    None,

    /// <summary><c>start</c>: the box's start edge aligns with the snapport's start edge.</summary>
    Start,

    /// <summary><c>end</c>: the end edges align.</summary>
    End,

    /// <summary><c>center</c>: the centers align.</summary>
    Center,
}

// overscroll-behavior (CSS Overscroll Behavior 1 §3): whether a scroll a box cannot use goes on to the boxes around it.
internal enum OverscrollKind : byte
{
    Auto,
    Chain,
    Contain,
    None,
}

/// <summary><c>scroll-snap-stop</c> (CSS Scroll Snap 1 §5.2).</summary>
public enum ScrollSnapStopKind : byte
{
    /// <summary><c>normal</c>: a scroll may pass this snap position.</summary>
    Normal,

    /// <summary><c>always</c>: a scroll that would pass this snap position stops at it.</summary>
    Always,
}
