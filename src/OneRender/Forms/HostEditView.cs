using OneRender.Tree;
using OneRender.Painting;

namespace OneRender.Forms;

/// <summary>
/// What the painter draws for an editing host: the caret, the highlight of a non-collapsed selection and the underline of an IME preedit. The
/// text lives in the document, so every position is a document node index (<c>Node.Index</c>) and an offset into that node's data. A page that
/// follows a mutable document keeps one up to date and hands it to the painter through <see cref="PaintOptions.HostEditing"/>
/// (<see cref="Interaction.InteractivePage.Repaint"/> and <see cref="HtmlPage.Paint"/> do so by themselves).
/// </summary>
public sealed class HostEditView
{
    /// <summary>The most selected text nodes the highlight covers; the rest of a longer selection is not highlighted.</summary>
    public const int MaxSegments = 256;

    internal int[] SegmentSource = new int[MaxSegments];
    internal int[] SegmentFrom = new int[MaxSegments];
    internal int[] SegmentTo = new int[MaxSegments];

    /// <summary>The index of the text node that holds the caret, or -1 when the caret is at an element position.</summary>
    public int CaretTextSource { get; internal set; } = -1;

    /// <summary>The caret's UTF-16 offset in <see cref="CaretTextSource"/>.</summary>
    public int CaretOffset { get; internal set; }

    /// <summary>The index of the element the caret sits in when it is not in a text node (an empty line), or -1.</summary>
    public int CaretElementSource { get; internal set; } = -1;

    /// <summary>
    /// Where the caret sits relative to <see cref="CaretElementSource"/>: 0 at the start of its content box (an empty line), 1 at its start edge
    /// (the caret is just before that element) and 2 at its end edge (just after it, for an inline element).
    /// </summary>
    public int CaretEdge { get; internal set; }

    // True when the caret stands at the end of a wrapped line although its offset is also the start of the next one.
    internal bool CaretUpstream;

    /// <summary>True while the caret is drawn: the selection is collapsed and the blink phase is on.</summary>
    public bool CaretVisible { get; internal set; }

    /// <summary>The caret color, or transparent for the text's own color (<c>caret-color: auto</c>).</summary>
    public PaintColor CaretColor { get; internal set; }

    /// <summary>The line height used for a caret in an empty element, in CSS px.</summary>
    public double LineHeight { get; internal set; }

    // The ascent of the caret's font and the half-leading above its glyphs in a line of the element's line height, in CSS px: where a caret with no
    // text beside it stands in its line.
    internal double CaretAscent;
    internal double CaretLeading;

    /// <summary>How many text nodes the selection highlight covers.</summary>
    public int SegmentCount { get; internal set; }

    /// <summary>The selection highlight color. Default the selection blue of a light scheme.</summary>
    public PaintColor SelectionBackground { get; set; } = new(51 / 255f, 144 / 255f, 255 / 255f, 1f);

    /// <summary>The index of the text node that holds the IME preedit, or -1 when no composition is in progress.</summary>
    public int CompositionTextSource { get; internal set; } = -1;

    /// <summary>Start of the preedit in <see cref="CompositionTextSource"/>.</summary>
    public int CompositionStart { get; internal set; }

    /// <summary>End of the preedit.</summary>
    public int CompositionEnd { get; internal set; }

    /// <summary>
    /// True while the view carries the page's selected text (a selection that is not in an editing host and not collapsed). The painter then fills the selected
    /// text with its <c>::selection</c> background, draws it in the <c>::selection</c> color and tints selected images, as a browser does; the selection is
    /// a range of document positions, so its size is not bounded.
    /// </summary>
    public bool HasSelectionRange { get; internal set; }

    // The range as two boundary points in document order. A point is a text node's index with an offset into its data; a point that is not in a text node
    // is the index of the first node after it in document order with offset 0 (int.MaxValue after the last), so one comparison of (index, offset) places
    // any text before, in or after the range. The end is exclusive.
    internal int RangeStartSource, RangeStartOffset, RangeEndSource, RangeEndOffset;

    // The highlight of a text's parent element, or null to use the browser defaults; set by the page that owns the view.
    internal Func<StyledNode, SelectionHighlight>? Highlights;

    internal void Clear()
    {
        HasSelectionRange = false;
        CaretTextSource = -1;
        CaretElementSource = -1;
        CaretEdge = 0;
        CaretUpstream = false;
        CaretOffset = 0;
        CaretVisible = false;
        SegmentCount = 0;
        CompositionTextSource = -1;
        CompositionStart = CompositionEnd = 0;
    }

    internal bool AddSegment(int source, int from, int to)
    {
        if (SegmentCount >= MaxSegments)
        {
            return false;
        }

        SegmentSource[SegmentCount] = source;
        SegmentFrom[SegmentCount] = from;
        SegmentTo[SegmentCount] = to;
        SegmentCount++;
        return true;
    }
}

/// <summary>What <c>::selection</c> gives the text of one element: the highlight fill and the color the selected glyphs are drawn in.</summary>
/// <param name="Background">The fill behind the selected text; transparent for none.</param>
/// <param name="Foreground">The color of the selected glyphs, when <paramref name="ForegroundSet"/>.</param>
/// <param name="Selectable">False when <c>user-select</c> keeps the text out of the selection.</param>
/// <param name="Default">True when no <c>::selection</c> rule applies and the colors are the browser's.</param>
/// <param name="Paint">The rules as a highlight layer, with their decorations and shadows; null when they give nothing to paint.</param>
/// <param name="ForegroundSet">Whether <paramref name="Foreground"/> is the color of the selected text; false leaves the text its own.</param>
internal readonly record struct SelectionHighlight(PaintColor Background, PaintColor Foreground, bool Selectable, bool Default = false, HighlightPaint? Paint = null, bool ForegroundSet = false);
