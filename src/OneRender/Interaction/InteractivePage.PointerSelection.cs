using OneFont;
using OneRender.Style;
using OneRender.Tree;
using RecursiveAI.OneHtml;

namespace OneRender.Interaction;

public sealed partial class InteractivePage
{
    private bool _pointerSelectsText;
    private bool _pageDrag;
    private int _pageDragUnit;
    private Node _pageDragAnchor;
    private int _pageDragAnchorOffset;
    private int _pageDragUnitStart;
    private int _pageDragUnitEnd;

    /// <summary>
    /// Whether the page selects its text under the pointer the way a browser does. False by default: the host sets the selection through the Selection API
    /// (<see cref="SetBaseAndExtent(Node, int, Node, int)"/> and the others) and nothing here touches it.
    /// </summary>
    /// <remarks>
    /// With it true, a press of the primary button on non-editable text (inside an editing host or outside one) places a collapsed selection at the press
    /// without focusing a host; a drag extends it; a double press selects the word (UAX #29 word boundaries) and a triple press the paragraph; Shift extends the
    /// existing selection. A press on empty page area or on text that <c>user-select: none</c> keeps out of a selection removes the page's selection; a press on a
    /// form control leaves the selection to the control. Presses in an editing host are handled by the host as before.
    /// Not thread-safe: set it on the thread that owns the page. UI Events §3.5, Selection API, CSS UI 4 §6.1.
    /// </remarks>
    public bool PointerSelectsText
    {
        get => _pointerSelectsText;
        set
        {
            _pointerSelectsText = value;
            if (!value)
            {
                _pageDrag = false;
            }
        }
    }

    private InputOutcome PagePointerDown(Node target, in PointerInput p, bool ask = true)
    {
        if (!_pointerSelectsText || p.Button != 0 || target.IsNull || !HostOf(target).IsNull || InFormControl(target))
        {
            return InputOutcome.None;
        }

        bool atText = CaretPositionFromPoint(p.X, p.Y, out Node tn, out int off) && HostOf(tn).IsNull && !InFormControl(tn);
        bool excluded = atText && _queries.GetUsedUserSelect(tn.Parent) == UserSelectKind.None;
        if (!atText || excluded || !PointIsOnContent(target))
        {
            // A press on empty area would place a caret there in a browser, so it is asked about too; one on text that cannot be selected is not.
            if (ask && BeforeSelectionStart is not null && !excluded && _queries.GetUsedUserSelect(target.IsElement ? target : target.Parent) != UserSelectKind.None
                && !MaySelectionStart(atText ? tn : target, atText ? off : 0))
            {
                return InputOutcome.None;
            }

            return RemoveSelection() ? InputOutcome.EditChanged : InputOutcome.None;
        }

        if (ask && BeforeSelectionStart is not null)
        {
            if (!MaySelectionStart(tn, off) || (tn = Renode(tn)).IsNull)
            {
                return InputOutcome.None;
            }

            off = Math.Min(off, PointLength(tn));
        }

        int unit = Math.Min(_clickCount, 3);
        _pageDragUnit = unit;
        bool shift = (p.Modifiers & KeyModifiers.Shift) != 0;
        if (shift && !_selAnchor.IsNull)
        {
            ExtendSelection(tn, off);
            _pageDragAnchor = _selAnchor;
            _pageDragAnchorOffset = _selAnchorOffset;
            _pageDragUnit = 1;
        }
        else if (unit == 2)
        {
            WordAround(tn.Data.ToString(), off, out int ws, out int we);
            SetBaseAndExtent(tn, ws, tn, we);
            _pageDragUnitStart = ws;
            _pageDragUnitEnd = we;
            _pageDragAnchor = tn;
            _pageDragAnchorOffset = ws;
        }
        else if (unit >= 3)
        {
            Node block = BlockOfNode(tn);
            SelectAllChildren(block);
            _pageDragAnchor = block;
            _pageDragAnchorOffset = 0;
            _pageDragUnitStart = 0;
            _pageDragUnitEnd = PointLength(block);
        }
        else
        {
            CollapseSelection(tn, off);
            _pageDragAnchor = tn;
            _pageDragAnchorOffset = off;
        }

        _pageDrag = true;
        return InputOutcome.EditChanged;
    }

    private InputOutcome PagePointerDrag(in PointerInput p)
    {
        if (p.Action != PointerAction.Move)
        {
            _pageDrag = false;
            return InputOutcome.None;
        }

        if (_pageDragAnchor.IsNull || !IsInDocument(_pageDragAnchor) || !CaretPositionFromPoint(p.X, p.Y, out Node tn, out int off) || !HostOf(tn).IsNull)
        {
            return InputOutcome.None;
        }

        int ao = _pageDragAnchorOffset;
        if (_pageDragUnit == 2 && tn.Kind == NodeKind.Text)
        {
            WordAround(tn.Data.ToString(), off, out int ws, out int we);
            bool before = ComparePoints(tn, off, _pageDragAnchor, _pageDragUnitStart) < 0;
            off = before ? ws : we;
            ao = before ? _pageDragUnitEnd : _pageDragUnitStart;
        }
        else if (_pageDragUnit >= 3)
        {
            Node block = BlockOfNode(tn);
            bool before = ComparePoints(block, 0, _pageDragAnchor, 0) < 0;
            tn = block;
            off = before ? 0 : PointLength(block);
            ao = before ? _pageDragUnitEnd : 0;
        }

        return SetBaseAndExtent(_pageDragAnchor, ao, tn, off) ? InputOutcome.EditChanged : InputOutcome.None;
    }

    // The word of UAX #29 that holds the character at the offset, or before it at the end of the text.
    private static void WordAround(string text, int offset, out int start, out int end)
    {
        if (text.Length == 0)
        {
            start = end = 0;
            return;
        }

        int at = Math.Min(Math.Max(offset, 0), text.Length - 1);
        int[] bounds = TextSegmentation.GetWordBoundaries(text);
        start = 0;
        end = text.Length;
        for (int i = 0; i + 1 < bounds.Length; i++)
        {
            if (at >= bounds[i] && at < bounds[i + 1])
            {
                start = bounds[i];
                end = bounds[i + 1];
                return;
            }
        }
    }

    // The nearest ancestor that is a block (not inline-level), where the paragraph a triple press selects ends.
    private Node BlockOfNode(Node n)
    {
        for (Node e = n.Kind == NodeKind.Element ? n : n.Parent; !e.IsNull; e = e.Parent)
        {
            if (e.Kind != NodeKind.Element)
            {
                continue;
            }

            StyledNode s = _page.Styled.FindBySource(e.Index);
            if (s.IsNull ? e.Parent.IsNull : !s.Values.Display.IsInlineLevel && !s.Values.Display.IsNone && !s.Values.Display.IsContents)
            {
                return e;
            }
        }

        return n.Parent.IsNull ? n : n.Parent;
    }

    // A press that lands on the root element is in the empty space below or beside the content, and selects nothing.
    private static bool PointIsOnContent(Node target) => !FocusRules.IsHtml(target, "html");

    private static bool InFormControl(Node n)
    {
        for (Node e = n.IsElement ? n : n.Parent; !e.IsNull; e = e.Parent)
        {
            if (e.IsElement && (FocusRules.IsHtml(e, "input") || FocusRules.IsHtml(e, "textarea") || FocusRules.IsHtml(e, "select")
                || FocusRules.IsHtml(e, "button") || FocusRules.IsHtml(e, "option")))
            {
                return true;
            }
        }

        return false;
    }
}
