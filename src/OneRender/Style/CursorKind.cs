namespace OneRender.Style;

/// <summary>The keywords of <c>cursor</c> (CSS UI 4 §5.1), in the order of the specification's grammar.</summary>
public enum CursorKind : byte
{
    /// <summary><c>auto</c>: the user agent picks by context. A page resolves it to <see cref="Text"/> or <see cref="Default"/> at a point.</summary>
    Auto,

    /// <summary><c>default</c>: the platform's ordinary arrow.</summary>
    Default,

    /// <summary><c>none</c>: no cursor is shown.</summary>
    None,

    /// <summary><c>context-menu</c>: a context menu is available.</summary>
    ContextMenu,

    /// <summary><c>help</c>: help is available.</summary>
    Help,

    /// <summary><c>pointer</c> (named for the hand it usually draws): a link or other clickable thing.</summary>
    PointingHand,

    /// <summary><c>progress</c>: busy, but the user can still interact.</summary>
    Progress,

    /// <summary><c>wait</c>: busy.</summary>
    Wait,

    /// <summary><c>cell</c>: a table cell or set of cells can be selected.</summary>
    Cell,

    /// <summary><c>crosshair</c>.</summary>
    Crosshair,

    /// <summary><c>text</c>: selectable or editable horizontal text.</summary>
    Text,

    /// <summary><c>vertical-text</c>: selectable or editable vertical text.</summary>
    VerticalText,

    /// <summary><c>alias</c>: an alias or shortcut will be created.</summary>
    Alias,

    /// <summary><c>copy</c>: something will be copied.</summary>
    Copy,

    /// <summary><c>move</c>: something will be moved.</summary>
    Move,

    /// <summary><c>no-drop</c>: the dragged item cannot be dropped here.</summary>
    NoDrop,

    /// <summary><c>not-allowed</c>: the action is not allowed.</summary>
    NotAllowed,

    /// <summary><c>grab</c>: something can be grabbed.</summary>
    Grab,

    /// <summary><c>grabbing</c>: something is being grabbed.</summary>
    Grabbing,

    /// <summary><c>e-resize</c>.</summary>
    EResize,

    /// <summary><c>n-resize</c>.</summary>
    NResize,

    /// <summary><c>ne-resize</c>.</summary>
    NeResize,

    /// <summary><c>nw-resize</c>.</summary>
    NwResize,

    /// <summary><c>s-resize</c>.</summary>
    SResize,

    /// <summary><c>se-resize</c>.</summary>
    SeResize,

    /// <summary><c>sw-resize</c>.</summary>
    SwResize,

    /// <summary><c>w-resize</c>.</summary>
    WResize,

    /// <summary><c>ew-resize</c>.</summary>
    EwResize,

    /// <summary><c>ns-resize</c>.</summary>
    NsResize,

    /// <summary><c>nesw-resize</c>.</summary>
    NeswResize,

    /// <summary><c>nwse-resize</c>.</summary>
    NwseResize,

    /// <summary><c>col-resize</c>.</summary>
    ColResize,

    /// <summary><c>row-resize</c>.</summary>
    RowResize,

    /// <summary><c>all-scroll</c>: scrolling in any direction.</summary>
    AllScroll,

    /// <summary><c>zoom-in</c>.</summary>
    ZoomIn,

    /// <summary><c>zoom-out</c>.</summary>
    ZoomOut,
}

/// <summary>The CSS spelling of each <see cref="CursorKind"/>, indexed by its value.</summary>
internal static class CursorWords
{
    public static readonly string[] All =
    [
        "auto", "default", "none", "context-menu", "help", "pointer", "progress", "wait", "cell", "crosshair", "text", "vertical-text",
        "alias", "copy", "move", "no-drop", "not-allowed", "grab", "grabbing", "e-resize", "n-resize", "ne-resize", "nw-resize",
        "s-resize", "se-resize", "sw-resize", "w-resize", "ew-resize", "ns-resize", "nesw-resize", "nwse-resize", "col-resize",
        "row-resize", "all-scroll", "zoom-in", "zoom-out",
    ];

    public static string Of(CursorKind kind) => All[(int)kind];
}
