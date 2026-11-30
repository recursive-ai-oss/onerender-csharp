namespace OneRender.Style;

/// <summary><c>scrollbar-width</c> (CSS Scrollbars 1 §3).</summary>
public enum ScrollbarWidthKind : byte
{
    /// <summary><c>auto</c>: the platform's default thickness (15 px).</summary>
    Auto,

    /// <summary><c>thin</c>: a thinner scrollbar (10 px).</summary>
    Thin,

    /// <summary><c>none</c>: no scrollbar is shown and none takes space; the box still scrolls.</summary>
    None,
}

/// <summary><c>scrollbar-gutter</c> (CSS Overflow 4 §3): space kept for a scrollbar whether or not one shows.</summary>
public enum ScrollbarGutterKind : byte
{
    /// <summary><c>auto</c>: the gutter exists only while a scrollbar does.</summary>
    Auto,

    /// <summary><c>stable</c>: the gutter at the end edge is always reserved on a box whose <c>overflow</c> can scroll.</summary>
    Stable,

    /// <summary><c>stable both-edges</c>: the gutter is reserved at the start edge as well.</summary>
    StableBothEdges,
}
