namespace OneRender.Style;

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

/// <summary><c>scroll-snap-stop</c> (CSS Scroll Snap 1 §5.2).</summary>
public enum ScrollSnapStopKind : byte
{
    /// <summary><c>normal</c>: a scroll may pass this snap position.</summary>
    Normal,

    /// <summary><c>always</c>: a scroll that would pass this snap position stops at it.</summary>
    Always,
}
