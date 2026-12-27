using RecursiveAI.OneHtml;

namespace OneRender.Interaction;

public sealed partial class InteractivePage
{
    /// <summary>
    /// Asked just before input starts a selection, with the node and offset it would start in; returning false cancels the start. A host that runs
    /// script fires <c>selectstart</c> at the node here (Selection API). Null by default: every selection starts.
    /// </summary>
    /// <remarks>
    /// Asked for a press of the primary button that would place or extend a selection (single, double, triple and Shift presses; in editing hosts,
    /// and with <see cref="PointerSelectsText"/> in other text), for a tap, for Shift with a movement key from a caret in an editing host, and for
    /// Ctrl+A in an editing host or a text field (the node is then the host or the field, offset 0). Not asked for a press or drag in a text field,
    /// for text that <c>user-select: none</c> excludes, for a press inside the selection that waits to see whether it becomes a drag
    /// (<see cref="InteractionOptions.DragAndDrop"/>), or by the selection methods. A cancelled press leaves the
    /// selection as it was and its drag selects nothing; focus moves as usual. The node may be in a shadow tree. The handler may change the
    /// document. It runs on the page's thread, during the input. Each page asks its own handler, so set it on frames' pages too.
    /// </remarks>
    public Func<Node, int, bool>? BeforeSelectionStart { get; set; }

    // False when the host cancelled the start. The handler may have changed the document: nodes the caller holds go through Renode.
    private bool MaySelectionStart(Node node, int offset)
    {
        if (BeforeSelectionStart is not { } ask)
        {
            return true;
        }

        bool start = ask(node, offset);
        if (_mutable is not null && HasPendingChanges)
        {
            FlushPending();
        }

        return start;
    }
}
