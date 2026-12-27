using OneRender.Style;
using OneRender.Tree;

namespace OneRender.Painting;

/// <summary>What one highlight pseudo-element gives the text of one element, ready to paint.</summary>
internal sealed class HighlightPaint
{
    /// <summary>The element's values with the highlight's declarations applied: what its decorations and shadows are drawn from.</summary>
    public ComputedValues Values;

    /// <summary>The fill behind the text; transparent for none. Unused when <see cref="BackgroundIsCurrent"/>.</summary>
    public PaintColor Background;

    /// <summary>True when the background is <c>currentcolor</c>: the text color in effect at this layer.</summary>
    public bool BackgroundIsCurrent;

    /// <summary>The text color, or null to keep the color of the layer below.</summary>
    public PaintColor? Color;

    /// <summary>True when the highlight declares a decoration line.</summary>
    public bool Decorated;

    /// <summary>True when the highlight declares a decoration color of its own.</summary>
    public bool DecorationColored;

    /// <summary>True when the highlight declares text shadows.</summary>
    public bool Shadowed;
}

/// <summary>
/// The custom highlights of a page as the painter reads them (CSS Custom Highlight API 1, CSS Pseudo-Elements 4 section 3): for each highlight,
/// bottom layer first, the merged stretches of the document it covers. A position is (preorder ordinal of a node, offset), so positions compare in
/// tree order whatever numbering the document's nodes have.
/// </summary>
internal sealed class HighlightView
{
    internal readonly record struct Interval(long Start, long End);

    /// <summary>The highlight's index that stands for <c>::selection</c> in <see cref="Style"/>.</summary>
    public const int Selection = -1;

    /// <summary>The merged, ordered stretches of each highlight, in paint order.</summary>
    public required Interval[][] Layers { get; init; }

    /// <summary>For each node index, its preorder ordinal, or -1 when the node is in no tree of the document.</summary>
    public required int[] Ordinal { get; init; }

    /// <summary>For each node index, the ordinal after its last descendant.</summary>
    public required int[] After { get; init; }

    /// <summary>The paint of a highlight (or <see cref="Selection"/>) for an element, or null when it changes nothing there.</summary>
    public required Func<StyledNode, int, HighlightPaint?> Style { get; init; }

    public static long Position(int ordinal, int offset) => ((long)ordinal << 32) | (uint)offset;

    /// <summary>The first stretch of a highlight that ends after a position, or the count.</summary>
    public static int FirstEndingAfter(Interval[] stretches, long position)
    {
        int lo = 0, hi = stretches.Length;
        while (lo < hi)
        {
            int mid = (int)(((uint)lo + (uint)hi) >> 1);
            if (stretches[mid].End > position)
            {
                hi = mid;
            }
            else
            {
                lo = mid + 1;
            }
        }

        return lo;
    }
}
