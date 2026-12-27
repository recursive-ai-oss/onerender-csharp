using OneRender.Tree;
using OneRender.Forms;
using OneRender.Painting;
using OneRender.Style;
using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Css;

namespace OneRender.Interaction;

// The document selection as the painter draws it (CSS Pseudo-Elements 4 section 3, highlight pseudo-elements): the selected text and images of the page
// are drawn selected, with `::selection` colors where a rule sets them and the browser's default highlight where none does. The painter reads a view
// this page keeps up to date; the host repaints after `SelectionChanged`, the same way it repaints after any other change.
public sealed partial class InteractivePage
{
    // What a browser draws for text no `::selection` rule reaches: a blue fill with white glyphs.
    private static readonly PaintColor s_defaultHighlight = new(51 / 255f, 103 / 255f, 209 / 255f, 1f);

    private Func<StyledNode, SelectionHighlight>? _highlightOf;
    private bool _highlightSelection = true;

    /// <summary>
    /// Whether the selected text and images of the page are drawn selected. True by default: after <see cref="SelectionChanged"/> the host paints the page again
    /// (<see cref="Repaint(Painter, RetainedDisplayList, in PaintOptions)"/>) and the selection shows with the page's <c>::selection</c> rules, or the browser's blue
    /// highlight and white text where none applies. A host that draws a selection of its own over some content (the active match of a find) sets it false for that
    /// time.
    /// </summary>
    /// <remarks>Not thread-safe: call it on the thread that owns the page. The host paints again afterwards.</remarks>
    public bool HighlightSelection
    {
        get => _highlightSelection;
        set
        {
            if (_highlightSelection != value)
            {
                _highlightSelection = value;
                RefreshHostView(_lastTime, restart: false);
            }
        }
    }

    // Puts the page's selected range on the view. False when the selection is collapsed or does not hold a range of this page's document.
    private bool SetPageSelectionRange(HostEditView v)
    {
        if (!_highlightSelection || !TryGetSelectionRange(out Node sn, out int so, out Node en, out int eo) || (sn.Equals(en) && so == eo))
        {
            return false;
        }

        BoundaryPoint(sn, so, out v.RangeStartSource, out v.RangeStartOffset);
        BoundaryPoint(en, eo, out v.RangeEndSource, out v.RangeEndOffset);
        if (v.RangeStartSource == v.RangeEndSource && v.RangeStartOffset >= v.RangeEndOffset)
        {
            return false;
        }

        v.HasSelectionRange = true;
        v.Highlights = _highlightOf ??= HighlightOf;
        return true;
    }

    // A boundary point as (index of a text node, offset), or (index of the first node after the point in document order, 0).
    private static void BoundaryPoint(Node node, int offset, out int source, out int sourceOffset)
    {
        sourceOffset = 0;
        if (node.Kind == NodeKind.Text)
        {
            source = node.Index;
            sourceOffset = offset;
            return;
        }

        if (node.Kind is NodeKind.Comment or NodeKind.ProcessingInstruction)
        {
            source = node.Index;
            return;
        }

        Node child = node.FirstChild;
        for (int i = 0; i < offset && !child.IsNull; i++)
        {
            child = child.NextSibling;
        }

        if (!child.IsNull)
        {
            source = child.Index;
            return;
        }

        source = int.MaxValue;
        for (Node c = node; !c.IsNull; c = c.Parent)
        {
            if (!c.NextSibling.IsNull)
            {
                source = c.NextSibling.Index;
                break;
            }

            if (c.IsShadowRoot)
            {
                // Nothing follows in a shadow tree, and the range must not run on into the document: it ends after the node's last descendant.
                Node last = node;
                while (!last.LastChild.IsNull)
                {
                    last = last.LastChild;
                }

                source = last.Index + 1;
                break;
            }
        }
    }

    private SelectionHighlight HighlightOf(StyledNode styled)
    {
        Node element = _page.Document.GetNode(styled.SourceIndex);
        bool selectable = _queries.GetUsedUserSelect(element) != UserSelectKind.None;
        Node inSnapshot = InSnapshot(element);
        ComputedStyle selection = _live is not null ? _live.GetHighlightStyle(inSnapshot, "::selection") : _view.GetHighlightStyle(inSnapshot, "::selection");
        HighlightPaint? paint = HighlightPaintOf(styled, "::selection");

        // CSS Pseudo-Elements 4 section 3.5: the browser's two highlight colors go together, and apply unless a rule gives either of them.
        bool defaults = !SetsColor(selection, "color") && !SetsColor(selection, "background-color");
        PaintColor background = s_defaultHighlight, foreground = PaintColor.White;
        if (!defaults)
        {
            foreground = paint?.Color ?? default;
            background = paint is null ? default : paint.Background;
            if (paint is { BackgroundIsCurrent: true })
            {
                ComputedStyle own = _live is not null ? _live.GetStyle(inSnapshot) : _view.GetStyle(inSnapshot);
                (double r, double g, double b, double a) = own.Color.ToSrgb();
                background = foreground.IsTransparent ? new PaintColor((float)r, (float)g, (float)b, (float)a) : foreground;
            }
        }

        // Custom highlights under the selection are painted by layers, which take the rules as they are: currentcolor is the color beneath.
        if (defaults && paint is not null)
        {
            paint.Background = background;
            paint.BackgroundIsCurrent = false;
            paint.Color = foreground;
        }

        // A declared transparent color hides the selected glyphs; an undeclared one, or currentcolor, leaves the text's own.
        return new SelectionHighlight(background, foreground, selectable, defaults, paint, defaults || paint?.Color is not null);
    }

    // Whether a rule gives the property a value: one that rolls back to the browser's own sheet, which has none, does not.
    private static bool SetsColor(ComputedStyle style, string property) =>
        style.IsDeclared(property) && style.GetSpecified(property).Keyword is not (CssWideKeyword.Revert or CssWideKeyword.RevertLayer);
}
