using System.Numerics;
using OneRender.Forms;
using OneRender.Layout;
using OneRender.Style;
using OneRender.Tree;

namespace OneRender.Painting;

// Editing overlay (HTML §4.10.5.1 text fields, §4.10.11 textarea; CSS UI 4 §5 caret-color; CSS Pseudo 4 §3.2 ::selection): the selection
// highlight under the control's text, the underline of an IME preedit, the caret on top, and the clip and horizontal scroll of a
// single-line field. Only the control named by PaintOptions.Editing is touched; everything else paints as before.
public sealed partial class Painter
{
    private const int EditPart = 10;

    private TextEditView? _edit;
    private StyledNode _editControl;
    private StyledNode _editTextNode;
    private int _editControlBox = -1;
    private int _editTextBox = -1;

    // The first text fragment of the edited control's text, found when the first fragment is painted (-2: not looked up yet).
    private int _editFirst = -2;

    // Kept between paints so a caret or selection change allocates nothing.
    private readonly List<RectF> _editRects = [];
    private bool _recolor;
    private int _hlFrom = -1, _hlTo;
    private SpellingShadow[]? _recolorShadows;
    private PaintColor _recolorColor;
    private ItemId _recolorId;

    private void ResolveEditing(in PaintOptions options)
    {
        _edit = null;
        _editControlBox = -1;
        _editTextBox = -1;
        _editFirst = -2;
        TextEditView? view = options.Editing;
        if (view is null)
        {
            return;
        }

        StyledTree styled = _boxes.Styled;
        StyledNode control = view.SourceElement >= 0 ? styled.FindBySource(view.SourceElement) : view.ControlNode;
        if (!control.IsValid || !ReferenceEquals(control.Tree, styled))
        {
            return;
        }

        StyledNode text = default;
        for (StyledNode c = control.FirstChild; !c.IsNull; c = c.NextSibling)
        {
            if (c.Kind == StyledNodeKind.Text)
            {
                text = c;
                break;
            }
        }

        if (text.IsNull)
        {
            return;
        }

        Box cb = _boxes.PrincipalBox(control);
        if (cb.IsNull)
        {
            return;
        }

        _edit = view;
        _editControl = control;
        _editTextNode = text;
        _editControlBox = cb.Index;
        Box tb = _boxes.PrincipalBox(text);
        _editTextBox = tb.IsNull ? -1 : tb.Index;
    }

    private TextGeometry EditGeometry(double lineHeight) => new(_tree, _editControl, _editTextNode, lineHeight, _edit!.Multiline);

    private void PaintText(int f)
    {
        if (_hostEdit is not null && PaintHostText(f))
        {
            return;
        }

        if (_edit is null || _editTextBox < 0 || _tree.BoxOf(f) != _editTextBox || _recolor)
        {
            PaintTextSpelled(f);
            return;
        }

        PaintEditedText(f);
    }

    private void PaintBoxDecoration(int f)
    {
        PaintBoxDecorationCore(f);
        if (_hostEdit is not null)
        {
            PaintHostEmptyCaret(f);
        }

        if (_edit is not null && _tree.BoxOf(f) == _editControlBox && _editTextNode.Text.IsEmpty)
        {
            PaintEmptyCaret(f);
        }
    }

    // An empty field has no text fragment to hang the caret on: it sits at the start of the content box. The item is there in both blink
    // phases (transparent in the off one) so that a blink, or a later change of the caret, rewrites it in place.
    private void PaintEmptyCaret(int f)
    {
        TextEditView e = _edit!;
        Box box = _boxes.Make(_tree.BoxOf(f));
        TextGeometry g = EditGeometry(e.LineHeight > 0 ? e.LineHeight : box.Values.FontSize * 1.15);
        if (g.TryCaret(0, out double x, out double y, out double h))
        {
            if (e.CompositionStart < 0)
            {
                EmitCaret(f, x, y, h, in box.Values, empty: true);
            }
            else if (e.CaretVisible)
            {
                FillCaret(f, x, y, h, in box.Values);
            }
        }
    }

    private RectF CaretRectOf(double x, double y, double h)
    {
        RectF r = SnapRect(x, y, 1, h);
        return r.Width < 1f ? new RectF(r.X, r.Y, 1f, r.Height) : r;
    }

    private PaintColor CaretColorOf(in ComputedValues v)
    {
        PaintColor c = _edit!.CaretColor;
        return c.IsTransparent ? new PaintColor(v.Color.R, v.Color.G, v.Color.B, v.Color.A) : c;
    }

    // Paints the caret as an item of its own, present while the control is edited and transparent when the caret is off or the selection is
    // not empty, and notes where it went for TryPatchCaret.
    private void EmitCaret(int f, double x, double y, double h, in ComputedValues v, bool empty)
    {
        TextEditView e = _edit!;
        ItemId id = ControlId(f, EditPart + 3);
        _edCaretItem = _list.Count;
        _edCaretId = id;
        _edCaretFrag = f;
        _edEmpty = empty;
        _list.FillRect(id, CaretRectOf(x, y, h), e.CaretVisible ? CaretColorOf(in v) : default(PaintColor));
    }

    private void FillCaret(int f, double x, double y, double h, in ComputedValues v)
    {
        _list.FillRect(ControlId(f, EditPart + 3), CaretRectOf(x, y, h), CaretColorOf(in v));
    }

    // The selection highlight of fragment i of the edited text, or false when the selection does not touch it.
    private bool EditSelectionRect(in TextGeometry g, TextEditView e, int i, out RectF rect)
    {
        rect = default;
        int start = _tree.TextStartOf(i), end = start + _tree.TextLengthOf(i);
        int ss = Math.Max(e.SelectionStart, start), se = Math.Min(e.SelectionEnd, end);
        if (!(se > ss && e.SelectionEnd > e.SelectionStart))
        {
            return false;
        }

        Rect bb = _tree.AbsoluteBorderBox(_tree.Make(i));
        double x0 = bb.X + g.LocalX(i, ss), x1 = bb.X + g.LocalX(i, se);
        rect = SnapRect(Math.Min(x0, x1), bb.Y, Math.Abs(x1 - x0), bb.Height);
        return true;
    }

    // Every fragment of the edited text that the selection touches, in order, found from the first fragment.
    private void CollectSelection(in TextGeometry g, TextEditView e, int first, List<RectF> into)
    {
        if (e.SelectionEnd <= e.SelectionStart)
        {
            return;
        }

        for (int i = first; i >= 0; i = g.NextFragment(i))
        {
            if (_tree.TextStartOf(i) >= e.SelectionEnd)
            {
                break;
            }

            if (EditSelectionRect(in g, e, i, out RectF r))
            {
                into.Add(r);
            }
        }
    }

    // The highlight rectangles sit in a block of slots before the text, as many as an in-place update can fill; a selection of more lines
    // paints extra items after them and is repainted in full when it changes.
    private void EmitSelectionSlots(int first, in TextGeometry g, TextEditView e)
    {
        List<RectF> rects = _editRects;
        rects.Clear();
        CollectSelection(in g, e, first, rects);
        _edSlotFirst = _list.Count;
        _edFirst = first;
        _edSlotsOk = rects.Count <= SelectionSlots;
        for (int k = 0; k < Math.Max(SelectionSlots, rects.Count); k++)
        {
            ItemId id = ControlId(first, EditPart + 200 + k);
            if (k < SelectionSlots)
            {
                _edSlotIds[k] = id;
            }

            _list.FillRect(id, k < rects.Count ? rects[k] : default, k < rects.Count ? e.SelectionBackground : default(PaintColor));
        }
    }

    private void PaintEditedText(int f)
    {
        TextEditView e = _edit!;
        Box box = _boxes.Make(_tree.BoxOf(f));
        ref readonly ComputedValues v = ref box.Values;
        TextGeometry g = EditGeometry(e.LineHeight > 0 ? e.LineHeight : v.FontSize * 1.15);
        bool clipped = false;
        if (!e.Multiline && g.TryContentRect(out Rect content))
        {
            // The field shows a window onto its text that follows the caret (HTML §15.5.1: the inner editor scrolls horizontally).
            e.FollowCaret(g, _editTextNode.Text.Length);
            double sx = e.ScrollX;

            if (_scopes + 2 < MaxScopes)
            {
                _list.PushClipRect(ControlId(f, EditPart), SnapRect(content.X, content.Y, content.Width, content.Height));
                _list.PushTransform(ControlId(f, EditPart + 1), Matrix3x2.CreateTranslation(-(float)sx, 0));
                _scopes += 2;
                clipped = true;
            }
        }

        // With no IME text in progress and no ::selection color, the items a caret or selection change touches have a fixed number, so
        // they can be rewritten in place (TryPatchCaret). Otherwise the control is painted as it always was.
        bool fixedItems = e.CompositionStart < 0 && e.SelectionForeground.IsTransparent && clipped == !e.Multiline;
        Rect bb = _tree.AbsoluteBorderBox(_tree.Make(f));
        int start = _tree.TextStartOf(f), end = start + _tree.TextLengthOf(f);
        int ss = Math.Max(e.SelectionStart, start), se = Math.Min(e.SelectionEnd, end);
        bool hasSel = se > ss && e.SelectionEnd > e.SelectionStart;
        RectF selRect = default;
        if (fixedItems)
        {
            if (_editFirst == -2)
            {
                _editFirst = g.FirstTextFragment();
            }

            if (f == _editFirst)
            {
                EmitSelectionSlots(f, in g, e);
            }
        }
        else if (hasSel)
        {
            double x0 = bb.X + g.LocalX(f, ss), x1 = bb.X + g.LocalX(f, se);
            selRect = SnapRect(Math.Min(x0, x1), bb.Y, Math.Abs(x1 - x0), bb.Height);
            _list.FillRect(ControlId(f, EditPart + 2), selRect, e.SelectionBackground);
        }

        PaintTextSpelled(f);
        if (!fixedItems && hasSel && !e.SelectionForeground.IsTransparent)
        {
            // CSS Pseudo 4 §3.2: ::selection can change the text color; the selected glyphs are drawn again, clipped to the highlight.
            _list.PushClipRect(ControlId(f, EditPart + 4), selRect);
            _list.FillRect(ControlId(f, EditPart + 5), selRect, e.SelectionBackground);
            _recolor = true;
            _recolorColor = e.SelectionForeground;
            _recolorId = ControlId(f, EditPart + 6);
            PaintTextCore(f);
            _recolor = false;
            _list.PopClip();
        }

        if (e.CompositionStart >= 0)
        {
            int cs = Math.Max(e.CompositionStart, start), ce = Math.Min(e.CompositionEnd, end);
            if (ce > cs)
            {
                PaintColor c = new(v.Color.R, v.Color.G, v.Color.B, v.Color.A);
                double x0 = bb.X + g.LocalX(f, cs), x1 = bb.X + g.LocalX(f, ce);
                double y = _baseY[f] + 1.5;
                _list.FillRect(ControlId(f, EditPart + 7), SnapRect(Math.Min(x0, x1), y, Math.Abs(x1 - x0), 1), c);
                int ts = Math.Max(e.TargetStart, cs), te = Math.Min(e.TargetEnd, ce);
                if (te > ts)
                {
                    double t0 = bb.X + g.LocalX(f, ts), t1 = bb.X + g.LocalX(f, te);
                    _list.FillRect(ControlId(f, EditPart + 8), SnapRect(Math.Min(t0, t1), y, Math.Abs(t1 - t0), 2), c);
                }
            }
        }

        if (g.NextFragment(f) < 0 && g.TryCaret(e.CaretOffset, out double x, out double y2, out double h))
        {
            if (fixedItems)
            {
                EmitCaret(f, x, y2, h, in v, empty: false);
            }
            else if (e.CaretVisible)
            {
                FillCaret(f, x, y2, h, in v);
            }
        }

        if (clipped)
        {
            _list.PopTransform();
            _list.PopClip();
            _scopes -= 2;
        }
    }
}
