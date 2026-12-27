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
    private int _editPlaceholderBox = -1; // the box of the placeholder shown, -1 when none is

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
        _editPlaceholderBox = -1;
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
        if (text.Text.IsEmpty)
        {
            for (StyledNode c = text.NextSibling; !c.IsNull; c = c.NextSibling)
            {
                if (c.Kind == StyledNodeKind.Text && !c.Text.IsEmpty)
                {
                    Box pb = _boxes.PrincipalBox(c);
                    _editPlaceholderBox = pb.IsNull ? -1 : pb.Index;
                    break;
                }
            }
        }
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

            // The caret of an empty field is drawn over its placeholder, so it follows the placeholder's last fragment.
            if (_edit is not null && _editPlaceholderBox >= 0 && _tree.BoxOf(f) == _editPlaceholderBox && _tree.Make(f).NextOfBox.IsNull)
            {
                for (int c = _tree.ParentOf(f); c >= 0; c = _tree.ParentOf(c))
                {
                    if (_tree.BoxOf(c) == _editControlBox && (FragmentKind)_tree.KindOf(c) == FragmentKind.Box)
                    {
                        PaintEmptyCaret(c);
                        break;
                    }
                }
            }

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

        if (_edit is not null && _tree.BoxOf(f) == _editControlBox && !HoldsPlaceholder(f) && (_editTextNode.Text.IsEmpty || EditGeometry(0).FirstTextFragment() < 0))
        {
            PaintEmptyCaret(f);
        }
    }

    // Whether the placeholder shown has a fragment under fragment f.
    private bool HoldsPlaceholder(int f)
    {
        if (_editPlaceholderBox < 0)
        {
            return false;
        }

        for (int c = _tree.FirstChildOf(f); c >= 0;)
        {
            if (_tree.BoxOf(c) == _editPlaceholderBox && (FragmentKind)_tree.KindOf(c) == FragmentKind.Text)
            {
                return true;
            }

            int next = _tree.FirstChildOf(c);
            while (next < 0 && c != f)
            {
                next = _tree.NextSiblingOf(c);
                c = next < 0 ? _tree.ParentOf(c) : c;
            }

            c = next;
        }

        return false;
    }

    // An empty field has no text fragment to hang the caret on: it sits at the start of the content box. The item is there in both blink
    // phases (transparent in the off one) so that a blink, or a later change of the caret, rewrites it in place.
    private void PaintEmptyCaret(int f)
    {
        TextEditView e = _edit!;
        Box box = _boxes.Make(_tree.BoxOf(f));
        TextGeometry g = EditGeometry(e.LineHeight > 0 ? e.LineHeight : box.Values.FontSize * 1.15);
        if (g.TryCaret(_editTextNode.Text.IsEmpty ? 0 : e.CaretOffset, out double x, out double y, out double h, painted: true))
        {
            if (e.CompositionStart < 0 && e.Caret.IsPlainBar)
            {
                EmitCaret(f, x, y, h, in box.Values, empty: true);
            }
            else if (e.CaretVisible)
            {
                FillCaret(f, x, y, h, in box.Values);
            }
        }
    }

    // The window onto a single-line field may be scrolled so that the end of the text is 1 px past its edge; the caret is drawn inside it.
    private static double CaretInWindow(in TextGeometry g, TextEditView e, double x) =>
        !e.Multiline && g.TryContentRect(out Rect content) && x - content.X - e.ScrollX <= content.Width + 1
            ? Math.Min(x, content.X + e.ScrollX + content.Width - 1)
            : x;

    private RectF CaretRectOf(double x, double y, double h, CaretLook look = default, double next = 0)
    {
        Rect area = look.Area(x, y, h, next);
        RectF r = SnapRect(area.X, area.Y, area.Width, area.Height);
        return r.Width < 1f || r.Height < 1f ? new RectF(r.X, r.Y, Math.Max(1f, r.Width), Math.Max(1f, r.Height)) : r;
    }

    // Where no character follows the caret (the end of a line, an empty element, before an atomic inline) a block or underscore is 1ch wide
    // (Chrome 156). Asked at each paint, since the face may have arrived after the caret was placed.
    private double CaretWidth(CaretLook look, double next, in ComputedValues v)
    {
        if (next > 0 || look.Shape == CaretShape.Bar)
        {
            return next;
        }

        double zero = _fonts?.GetMetrics(in v).ZeroAdvance ?? 0;
        return zero > 0 ? zero : v.FontSize / 2;
    }

    private PaintColor CaretColorOf(in ComputedValues v) => _edit!.Caret.Color(_edit.CaretColor, in v);

    // How far the character after the caret reaches, or zero at the end of the fragment; in right-to-left text it lies before the caret, so
    // the caret's left edge moves to it.
    private static double NextAdvance(in TextGeometry g, int f, int offset, ref double x, double origin)
    {
        // A surrogate pair or a combining mark has no advance of its own, so look past a few code units.
        for (int k = 1; k <= 3; k++)
        {
            double to = origin + g.LocalX(f, offset + k);
            if (Math.Abs(to - x) > 0.01)
            {
                double advance = Math.Abs(to - x);
                x = Math.Min(x, to);
                return advance;
            }
        }

        return 0;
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

    private void FillCaret(int f, double x, double y, double h, in ComputedValues v, double next = 0)
    {
        if (!_edit!.Caret.Hidden)
        {
            _list.FillRect(ControlId(f, EditPart + 3), CaretRectOf(x, y, h, _edit.Caret, CaretWidth(_edit.Caret, next, in v)), CaretColorOf(in v));
        }
    }

    // The selection highlight of fragment i of the edited text and of the empty lines after it. A line break the selection takes in shows as
    // the width of a space, as browsers draw it.
    private void FragmentSelection(in TextGeometry g, TextEditView e, int i, List<RectF> into)
    {
        int start = _tree.TextStartOf(i), end = start + _tree.TextLengthOf(i);
        int ss = Math.Max(e.SelectionStart, start), se = Math.Min(e.SelectionEnd, end);
        if (e.SelectionEnd <= e.SelectionStart || e.SelectionStart > end)
        {
            return;
        }

        int next = e.Multiline ? g.NextFragment(i) : -1;
        int nextStart = next >= 0 ? _tree.TextStartOf(next) : _editTextNode.Text.Length;
        int breaks = e.Multiline ? g.CountBreaks(end > start && _editTextNode.Text[end - 1] == '\n' ? end - 1 : end, nextStart) : 0;
        bool goesOn = e.Multiline && e.SelectionEnd > end && (next >= 0 || breaks > 0);
        if (se <= ss && !goesOn)
        {
            return;
        }

        Rect bb = _tree.AbsoluteBorderBox(_tree.Make(i));
        double x0 = bb.X + g.LocalX(i, Math.Min(ss, end)), x1 = bb.X + g.LocalX(i, Math.Max(se, start));
        double space = goesOn ? SpaceWidth(i) : 0;
        bool rtl = _boxes.Make(_tree.BoxOf(i)).Values.Direction == DirectionKind.Rtl;
        double left = Math.Min(x0, x1) - (rtl ? space : 0), right = Math.Max(x0, x1) + (rtl ? 0 : space);
        (double top, double height) = SelectionExtent(i, bb.Y, bb.Height);
        into.Add(SnapRect(left, top, right - left, height));
        if (breaks > 1 && g.TryContentRect(out Rect content))
        {
            double line = g.LinePitchAt(start);
            int at = end > start && _editTextNode.Text[end - 1] == '\n' ? end - 1 : end;
            for (int k = 1; k < breaks && k <= MaxEmptyLines; k++)
            {
                // The k-th empty line is selected when the selection takes in its line break.
                int feed = IndexOfBreak(at, k);
                if (feed >= e.SelectionStart && feed < e.SelectionEnd)
                {
                    into.Add(SnapRect(g.AlignedStart(content), top + (k * line), space > 0 ? space : SpaceWidth(i), height));
                }
            }
        }
    }

    private const int MaxEmptyLines = 256;

    // The offset of the line feed that follows the k-th one at or after `from`.
    private int IndexOfBreak(int from, int k)
    {
        ReadOnlySpan<char> all = _editTextNode.Text;
        for (int i = from; i < all.Length; i++)
        {
            if (all[i] == '\n' && k-- == 0)
            {
                return i;
            }
        }

        return -1;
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

            FragmentSelection(in g, e, i, into);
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
        _edRecolorIds = 0;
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

    // CSS Pseudo 4 section 3.2: the selected glyphs are drawn again in the ::selection color, clipped to the highlight. They sit in a
    // block of their own after the text, one slot for each line of text (up to the number of highlight slots), so that the block has the
    // same shape whatever is selected; a slot that is not needed is transparent and clipped to nothing.
    private void EmitRecolorSlots(in TextGeometry g, TextEditView e)
    {
        _edRecolorFirst = _list.Count;
        _edRecolorSlots = 0;
        _edRecolorTemplate = -1;
        if (e.SelectionForeground.IsTransparent)
        {
            return;
        }

        int lines = 0;
        for (int i = _edFirst; i >= 0 && (lines < SelectionSlots || _edRecolorTemplate < 0); i = g.NextFragment(i))
        {
            _edRecolorTemplate = _edRecolorTemplate < 0 && HasInk(i) ? i : _edRecolorTemplate;
            lines++;
        }

        // Every line counts, with ink or without: typing on a line then leaves the number of slots as it was.
        lines = _edRecolorTemplate < 0 ? 0 : Math.Min(lines, SelectionSlots);
        _edRecolorSlots = lines;
        int used = 0;
        List<RectF> rects = _editRects;
        for (int i = _edFirst; i >= 0 && e.SelectionEnd > e.SelectionStart && _tree.TextStartOf(i) < e.SelectionEnd; i = g.NextFragment(i))
        {
            if (!HasInk(i))
            {
                continue;
            }

            rects.Clear();
            FragmentSelection(in g, e, i, rects);
            if (rects.Count == 0 || rects[0].IsEmpty)
            {
                continue;
            }

            if (used >= lines)
            {
                // More selected lines than slots: they are all drawn, and the next change paints the control again.
                _edSlotsOk = false;
            }

            EmitRecolorSlot(used++, i, rects[0], e);
        }

        for (; used < lines; used++)
        {
            EmitRecolorSlot(used, _edRecolorTemplate, default, e);
        }
    }

    private bool HasInk(int f)
    {
        GlyphRun run = _tree.GetGlyphRun(_tree.GlyphRunOf(f));
        return run.GlyphCount > 0 && run.FontSize > 0 && _boxes.Make(_tree.BoxOf(f)).Values.Visibility == VisibilityKind.Visible;
    }

    private void EmitRecolorSlot(int slot, int f, RectF rect, TextEditView e)
    {
        bool kept = slot < SelectionSlots;
        ItemId clip = kept && slot < _edRecolorIds ? _edRecolorClipIds[slot] : ControlId(_edFirst, EditPart + 600 + slot);
        ItemId fill = kept && slot < _edRecolorIds ? _edRecolorFillIds[slot] : ControlId(_edFirst, EditPart + 900 + slot);
        ItemId glyphs = kept && slot < _edRecolorIds ? _edRecolorGlyphIds[slot] : ControlId(_edFirst, EditPart + 1200 + slot);
        if (kept && slot >= _edRecolorIds)
        {
            _edRecolorClipIds[slot] = clip;
            _edRecolorFillIds[slot] = fill;
            _edRecolorGlyphIds[slot] = glyphs;
            _edRecolorIds = slot + 1;
        }

        _list.PushClipRect(clip, rect);
        // An unused slot is empty; it is transparent too, like an unused highlight slot.
        _list.FillRect(fill, rect, rect.IsEmpty ? default(PaintColor) : e.SelectionBackground);
        _recolor = true;
        _recolorColor = e.SelectionForeground;
        _recolorId = glyphs;
        PaintTextCore(f);
        _recolor = false;
        _list.PopClip();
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

        Rect bb = _tree.AbsoluteBorderBox(_tree.Make(f));
        int start = _tree.TextStartOf(f), end = start + _tree.TextLengthOf(f);

        // With no IME text in progress, the items a caret or selection change touches have a fixed number, so they can be rewritten in
        // place (TryPatchCaret). Otherwise the control is painted as it always was.
        bool hasSel = e.SelectionEnd > e.SelectionStart;
        bool fixedItems = e.CompositionStart < 0 && clipped == !e.Multiline && e.Caret.IsPlainBar;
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
            List<RectF> rects = _editRects;
            rects.Clear();
            FragmentSelection(in g, e, f, rects);
            for (int k = 0; k < rects.Count; k++)
            {
                _list.FillRect(ControlId(f, EditPart + 300 + k), rects[k], e.SelectionBackground);
            }

            selRect = rects.Count > 0 ? rects[0] : default;
        }

        // A block caret lies behind the character it covers, so it is painted with the fragment that holds it, before the glyphs.
        if (e.Caret.Shape == CaretShape.Block && e.CaretVisible && (g.NextFragment(f) < 0 || (e.CaretOffset >= start && e.CaretOffset < end))
            && (e.CaretOffset >= start || start == 0) && g.TryCaret(e.CaretOffset, out double bx, out double by, out double bh, painted: true))
        {
            double next = e.CaretOffset >= start && e.CaretOffset < end ? NextAdvance(in g, f, e.CaretOffset, ref bx, bb.X) : 0;
            FillCaret(f, CaretInWindow(in g, e, bx), by, bh, in v, next);
        }

        PaintTextSpelled(f);
        if (!fixedItems && hasSel && !selRect.IsEmpty && !e.SelectionForeground.IsTransparent)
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

        if (fixedItems && g.NextFragment(f) < 0)
        {
            EmitRecolorSlots(in g, e);
        }

        if (e.Caret.Shape != CaretShape.Block && g.NextFragment(f) < 0 && g.TryCaret(e.CaretOffset, out double x, out double y2, out double h, painted: true))
        {
            x = CaretInWindow(in g, e, x);
            if (fixedItems)
            {
                EmitCaret(f, x, y2, h, in v, empty: false);
            }
            else if (e.CaretVisible)
            {
                // An underscore is as wide as the character after the caret, when this fragment holds it.
                double next = e.Caret.Shape == CaretShape.Underscore && e.CaretOffset >= start && e.CaretOffset < end
                    ? NextAdvance(in g, f, e.CaretOffset, ref x, bb.X)
                    : 0;
                FillCaret(f, x, y2, h, in v, next);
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
