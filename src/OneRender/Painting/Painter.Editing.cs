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
    private bool _recolor;
    private PaintColor _recolorColor;
    private ItemId _recolorId;

    private void ResolveEditing(in PaintOptions options)
    {
        _edit = null;
        _editControlBox = -1;
        _editTextBox = -1;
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
            PaintTextCore(f);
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

        if (_edit is not null && _tree.BoxOf(f) == _editControlBox && _edit.CaretVisible && _editTextNode.Text.IsEmpty)
        {
            PaintEmptyCaret(f);
        }
    }

    // An empty field has no text fragment to hang the caret on: it sits at the start of the content box.
    private void PaintEmptyCaret(int f)
    {
        TextEditView e = _edit!;
        Box box = _boxes.Make(_tree.BoxOf(f));
        TextGeometry g = EditGeometry(e.LineHeight > 0 ? e.LineHeight : box.Values.FontSize * 1.15);
        if (g.TryCaret(0, out double x, out double y, out double h))
        {
            FillCaret(f, x, y, h, 0, in box.Values);
        }
    }

    private void FillCaret(int f, double x, double y, double h, double next, in ComputedValues v)
    {
        CaretLook look = _edit!.Caret;
        if (!look.Hidden)
        {
            FillCaretArea(ControlId(f, EditPart + 3), look, x, y, h, next, _edit.CaretColor, in v);
        }
    }

    private void FillCaretArea(ItemId id, CaretLook look, double x, double y, double h, double next, PaintColor declared, in ComputedValues v)
    {
        Rect area = look.Area(x, y, h, next);
        RectF r = SnapRect(area.X, area.Y, area.Width, area.Height);
        if (r.Width < 1f || r.Height < 1f)
        {
            r = new RectF(r.X, r.Y, Math.Max(1f, r.Width), Math.Max(1f, r.Height));
        }

        _list.FillRect(id, r, look.Color(declared, in v));
    }

    // How far the character after the caret reaches, or zero at the end of the fragment; in right-to-left text it lies before the caret, so
    // the caret's left edge moves to it.
    private static double NextAdvance(TextGeometry g, int f, int offset, ref double x, double origin)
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

    // A caret at the end of a line that exactly fills a clipping box would lie wholly outside it: it is drawn 1 px inside (Chrome 156).
    private double InsideClip(int f, double x)
    {
        for (Fragment at = _tree.Make(f).Parent; !at.IsNull; at = at.Parent)
        {
            int box = _tree.BoxOf(at.Index);
            if (box < 0)
            {
                continue;
            }

            ref readonly ComputedValues v = ref _boxes.Make(box).Values;
            if (v.OverflowX != OverflowKind.Visible)
            {
                double edge = _tree.AbsoluteBorderBox(at).Right - v.BorderRightWidth;
                return x >= edge - 0.5 && x <= edge + 1 ? edge - 1 : x;
            }
        }

        return x;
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
            double sx = e.ScrollX;
            if (g.TryCaret(e.CaretOffset, out double cx, out _, out _) && g.TryCaret(_editTextNode.Text.Length, out double endX, out _, out _))
            {
                double local = cx - content.X, total = endX - content.X, w = content.Width;
                // Chrome 156 lets the caret sit 1 px past the content edge, in the padding (probe: scrollLeft 284 for a caret at the end).
                if (local - sx > w + 1)
                {
                    sx = Math.Ceiling(local - w - 1);
                }

                if (local < sx)
                {
                    sx = local;
                }

                sx = Math.Clamp(sx, 0, Math.Max(0, Math.Ceiling(total - w - 1)));
                e.ScrollX = sx;
            }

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
        int ss = Math.Max(e.SelectionStart, start), se = Math.Min(e.SelectionEnd, end);
        bool hasSel = se > ss && e.SelectionEnd > e.SelectionStart;
        RectF selRect = default;
        if (hasSel)
        {
            double x0 = bb.X + g.LocalX(f, ss), x1 = bb.X + g.LocalX(f, se);
            selRect = SnapRect(Math.Min(x0, x1), bb.Y, Math.Abs(x1 - x0), bb.Height);
            _list.FillRect(ControlId(f, EditPart + 2), selRect, e.SelectionBackground);
        }

        // The caret is painted with the last fragment, on top of the text; a block lies behind the character it covers, so it is painted
        // with the fragment that holds that character, before its glyphs.
        bool block = e.Caret.Shape == CaretShape.Block;
        double caretX = 0, caretY = 0, caretHeight = 0;
        bool caret = e.CaretVisible && (g.NextFragment(f) < 0 || (block && e.CaretOffset >= start && e.CaretOffset < end))
            && g.TryCaret(e.CaretOffset, out caretX, out caretY, out caretHeight);
        double next = caret && e.Caret.Shape != CaretShape.Bar && e.CaretOffset >= start && e.CaretOffset < end
            ? NextAdvance(g, f, e.CaretOffset, ref caretX, bb.X)
            : 0;
        if (caret && block)
        {
            FillCaret(f, caretX, caretY, caretHeight, next, in v);
        }

        PaintTextCore(f);
        if (hasSel && !e.SelectionForeground.IsTransparent)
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

        if (caret && !block)
        {
            FillCaret(f, caretX, caretY, caretHeight, next, in v);
        }

        if (clipped)
        {
            _list.PopTransform();
            _list.PopClip();
            _scopes -= 2;
        }
    }
}
