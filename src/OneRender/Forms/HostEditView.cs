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

    /// <summary>True while the caret is drawn: the selection is collapsed and the blink phase is on.</summary>
    public bool CaretVisible { get; internal set; }

    /// <summary>The caret color, or transparent for the text's own color (<c>caret-color: auto</c>).</summary>
    public PaintColor CaretColor { get; internal set; }

    internal Forms.CaretLook Caret { get; set; }

    /// <summary>The line height used for a caret in an empty element, in CSS px.</summary>
    public double LineHeight { get; internal set; }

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

    internal void Clear()
    {
        CaretTextSource = -1;
        CaretElementSource = -1;
        CaretEdge = 0;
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
