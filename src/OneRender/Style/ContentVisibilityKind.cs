namespace OneRender.Style;

/// <summary><c>content-visibility</c> (CSS Containment 2 §3).</summary>
public enum ContentVisibilityKind : byte
{
    /// <summary><c>visible</c>: the initial value; the element's contents are rendered.</summary>
    Visible,

    /// <summary><c>auto</c>: the contents may be skipped while the element is away from the viewport and not relevant to the user.</summary>
    Auto,

    /// <summary><c>hidden</c>: the contents are skipped.</summary>
    Hidden,
}
