using OneRender.Forms;
using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Mutation;

namespace OneRender.Interaction;

// Questions a host asks about editing without changing anything: where a point falls in a text control, and whether undo or redo has
// something to do (the "undo" and "redo" entries of document.queryCommandEnabled, HTML §6.8.3 / UI Events execCommand draft).
public sealed partial class InteractivePage
{
    /// <summary>
    /// The caret position a press at a viewport point would give inside a text field or textarea, for hosts that place a caret or test
    /// the current selection on a right click or a long press. It is the <c>caretPositionFromPoint</c> of CSSOM View §5 for the controls that
    /// query leaves out, whose text is not document text: the control and the UTF-16 offset into its value (the string <see cref="GetValue(Node)"/>
    /// returns, counted without the preedit of an IME composition). The offset is where <c>selectionStart</c> would land after a
    /// click there, so the point lies inside the selection when <see cref="GetSelection(Node, out int, out int)"/> gives
    /// <c>start &lt;= offset &lt; end</c>. It accounts for a single-line field's horizontal scroll and a textarea's vertical scroll, and wrapped
    /// lines. The control need not have focus; nothing changes on the page.
    /// </summary>
    /// <param name="x">Viewport x in CSS px.</param>
    /// <param name="y">Viewport y in CSS px.</param>
    /// <param name="control">The <c>input</c> or <c>textarea</c> under the point; the null node when there is none.</param>
    /// <param name="offset">The offset into the control's value, from 0 to its length; 0 when there is no control. A point below the last line gives the end of the text and one above the first the start.</param>
    /// <returns>True when the topmost element at the point belongs to an editable text control (a text, password, email, number, search, url or tel field, or a textarea, disabled or not).</returns>
    public bool TextControlCaretFromPoint(double x, double y, out Node control, out int offset)
    {
        FlushPending();
        control = default;
        offset = 0;
        if (!_hits.HitTest(x, y, out HitResult hit) || hit.Fragment.IsNull)
        {
            return false;
        }

        Node n = hit.Node;
        while (!n.IsNull && !IsEditableText(n))
        {
            n = n.Parent;
        }

        TextEditSession? s = n.IsNull ? null : SessionFor(n, create: true);
        if (s is null)
        {
            return false;
        }

        // The geometry reads the control being edited, so the control asked about stands in for it while the answer is computed.
        TextEditSession? savedEdit = _edit;
        Node savedElement = _editElement;
        _edit = s;
        _editElement = n;
        try
        {
            if (s.View.LineHeight <= 0)
            {
                ReadControlAttributes(n, s);
            }

            TextGeometry g = EditGeometry();
            if (!g.IsValid)
            {
                return false;
            }

            (double ox, double oy) = _page.Fragments.AbsoluteOrigin(hit.Fragment);
            double dx = ox + hit.LocalX + (s.Multiline ? 0 : s.View.ScrollX), dy = oy + hit.LocalY + OwnBoxScrollY(hit.Fragment, n);
            int display = Math.Min(g.OffsetAt(dx, dy), s.Display.Length);
            offset = Math.Clamp(s.ToCommitted(display), 0, s.Editor.Length);
            control = n;
            return true;
        }
        finally
        {
            _edit = savedEdit;
            _editElement = savedElement;
        }
    }

    /// <summary>
    /// Whether <see cref="Undo"/> would undo something now: in the focused text field or textarea, when it is editable, no composition is
    /// open and it has an edit to take back; in an editing host (<c>contenteditable</c>) holding the selection, when its history has an entry.
    /// This is what <c>document.queryCommandEnabled("undo")</c> reports in a browser, for greying an Undo menu item. It allocates nothing.
    /// </summary>
    public bool CanUndo => HistoryAvailable(redo: false);

    /// <summary>Whether <see cref="Redo"/> would redo something now: the counterpart of <see cref="CanUndo"/> for edits that were undone. A new edit empties it.</summary>
    public bool CanRedo => HistoryAvailable(redo: true);

    private bool HistoryAvailable(bool redo)
    {
        TextEditSession? s = Active();
        if (s is not null)
        {
            return !s.Composing
                && !FocusRules.HasAttribute(_editElement, "readonly")
                && !IsDisabledControl(_editElement)
                && (redo ? s.Editor.CanRedo : s.Editor.CanUndo);
        }

        if (_mutable is null || _selAnchor.IsNull || _snap is null)
        {
            return false;
        }

        Node host = HostOf(_selFocus);
        if (host.IsNull || !HostOf(_selAnchor).Equals(host) || !HostAcceptsKeys(host))
        {
            return false;
        }

        MutableNode hm = _snap.ToMutable(host);
        List<HostHistoryEntry> list = redo ? _redoStack : _undoStack;
        for (int i = list.Count - 1; i >= 0; i--)
        {
            if (!list[i].Host.IsStale && list[i].Host.Equals(hm))
            {
                return true;
            }
        }

        return false;
    }
}
