using System.Numerics;
using OneRender.Style;

namespace OneRender.Painting;

/// <summary>
/// The boxes of the element that establishes the containing block of an element with an offset path (CSS Motion Path 1 §2.1: "the
/// boxes being referenced are from the element that establishes the containing block"), in the same space as the element's own
/// border box. For the initial containing block every box is the viewport.
/// </summary>
internal readonly struct MotionContext
{
    /// <summary>Creates a context.</summary>
    /// <param name="border">The border box of the containing block's element.</param>
    /// <param name="padding">Its padding box.</param>
    /// <param name="content">Its content box.</param>
    /// <param name="radii">Its border radii, which the default path <c>inset(0 round X)</c> uses.</param>
    public MotionContext(in RectF border, in RectF padding, in RectF content, in CornerRadii radii)
    {
        Border = border;
        Padding = padding;
        Content = content;
        Radii = radii;
        Ks = CornerKs.Round;
        IsValid = true;
    }

    /// <summary>The inline svg shapes by id, as path data, for <c>offset-path: url(#id)</c>; null when the document has none.</summary>
    public Dictionary<string, string>? Shapes { get; init; }

    /// <summary>False for a default value: an element with no known containing block gets no offset transform.</summary>
    public bool IsValid { get; }

    /// <summary>The containing block element's border box.</summary>
    public RectF Border { get; }

    /// <summary>The containing block element's padding box.</summary>
    public RectF Padding { get; }

    /// <summary>The containing block element's content box.</summary>
    public RectF Content { get; }

    /// <summary>The containing block element's border radii.</summary>
    public CornerRadii Radii { get; }

    /// <summary>The containing block element's corner shapes (CSS Borders 4 §3.7); round unless it sets <c>corner-shape</c>.</summary>
    public CornerKs Ks { get; init; }
}

/// <summary>Reusable storage for building offset paths, so an animated offset allocates nothing once warm.</summary>
internal sealed class MotionScratch
{
    /// <summary>The path being measured.</summary>
    public PathBuffer Path { get; } = new();
}
