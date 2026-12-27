using OneRender.Forms;
using OneRender.Layout;
using OneRender.Style;
using OneRender.Tree;

namespace OneRender.Painting;

// Editing hosts (HTML §6.8, contenteditable): the selection highlight under the text, the IME preedit underline and the caret on top, drawn
// from the fragments of the text nodes that hold them so that clips, scrolling and transforms apply as they do to the text.
public sealed partial class Painter
{
    private const int HostPart = 24;

    private HostEditView? _hostEdit;
    private int _hostCaretBox = -1;
    private int _hostCaretFragment = -1;
    private int _hostEmptyBox = -1;
    private StyledNode _hostEmptyNode;
    private bool _hostEmptyDone;
    private int _hostCompBox = -1;
    private int[] _hostSegBox = new int[HostEditView.MaxSegments];

    private void ResolveHostEditing(in PaintOptions options)
    {
        _hostEdit = null;
        _hostCaretBox = _hostCaretFragment = _hostEmptyBox = _hostCompBox = -1;
        _hostEmptyDone = false;
        HostEditView? v = options.HostEditing;
        if (v is null)
        {
            return;
        }

        StyledTree styled = _boxes.Styled;
        int segs = 0;
        for (int i = 0; i < v.SegmentCount; i++)
        {
            _hostSegBox[i] = BoxOfSource(styled, v.SegmentSource[i]);
            segs += _hostSegBox[i] >= 0 ? 1 : 0;
        }

        _hostCaretBox = v.CaretTextSource >= 0 ? BoxOfSource(styled, v.CaretTextSource) : -1;
        _hostEmptyBox = v.CaretTextSource < 0 && v.CaretElementSource >= 0 ? BoxOfSource(styled, v.CaretElementSource) : -1;
        _hostEmptyNode = _hostEmptyBox >= 0 ? styled.FindBySource(v.CaretElementSource) : default;
        _hostCompBox = v.CompositionTextSource >= 0 ? BoxOfSource(styled, v.CompositionTextSource) : -1;
        if (segs == 0 && _hostCaretBox < 0 && _hostEmptyBox < 0 && _hostCompBox < 0)
        {
            return;
        }

        _hostEdit = v;
        if (_hostCaretBox >= 0 && v.CaretVisible)
        {
            // The fragment that holds the caret: the one whose text covers its offset, else the last one that ends there.
            for (int i = 0; i < _tree.Count; i++)
            {
                if (_tree.BoxOf(i) != _hostCaretBox || (FragmentKind)_tree.KindOf(i) != FragmentKind.Text)
                {
                    continue;
                }

                int start = _tree.TextStartOf(i), end = start + _tree.TextLengthOf(i);
                if (v.CaretOffset >= start && v.CaretOffset < end)
                {
                    _hostCaretFragment = i;
                    break;
                }

                if (v.CaretOffset == end && v.CaretOffset >= start)
                {
                    _hostCaretFragment = i;
                }
            }
        }
    }

    private int BoxOfSource(StyledTree styled, int source)
    {
        StyledNode n = styled.FindBySource(source);
        if (n.IsNull)
        {
            return -1;
        }

        Box b = _boxes.PrincipalBox(n);
        return b.IsNull ? -1 : b.Index;
    }

    // Returns false for a fragment the host view does not touch, which paints as usual.
    private bool PaintHostText(int f)
    {
        HostEditView e = _hostEdit!;
        if (_recolor || (FragmentKind)_tree.KindOf(f) != FragmentKind.Text)
        {
            return false;
        }

        int box = _tree.BoxOf(f);
        bool caret = f == _hostCaretFragment && e.CaretVisible;
        bool comp = box == _hostCompBox;
        bool sel = false;
        for (int i = 0; i < e.SegmentCount && !sel; i++)
        {
            sel = _hostSegBox[i] == box;
        }

        if (!caret && !comp && !sel)
        {
            return false;
        }

        var g = new TextGeometry(_tree, default, default, 0, false);
        Rect bb = _tree.AbsoluteBorderBox(_tree.Make(f));
        int start = _tree.TextStartOf(f), end = start + _tree.TextLengthOf(f);
        for (int i = 0; i < e.SegmentCount; i++)
        {
            if (_hostSegBox[i] != box)
            {
                continue;
            }

            int ss = Math.Max(e.SegmentFrom[i], start), se = Math.Min(e.SegmentTo[i], end);
            if (se > ss)
            {
                double x0 = bb.X + g.LocalX(f, ss), x1 = bb.X + g.LocalX(f, se);
                _list.FillRect(ControlId(f, HostPart), SnapRect(Math.Min(x0, x1), bb.Y, Math.Abs(x1 - x0), bb.Height), e.SelectionBackground);
            }
        }

        Box b = _boxes.Make(box);
        ref readonly ComputedValues v = ref b.Values;
        double caretX = 0, next = 0;
        if (caret)
        {
            caretX = bb.X + g.LocalX(f, e.CaretOffset);
            next = NextAdvance(g, f, e.CaretOffset, ref caretX, bb.X);
            if (e.Caret.Shape == CaretShape.Block)
            {
                // The block lies behind the character it covers.
                FillHostCaret(f, caretX, bb.Y, bb.Height, next, in v);
            }
        }

        PaintTextCore(f);
        if (comp)
        {
            int cs = Math.Max(e.CompositionStart, start), ce = Math.Min(e.CompositionEnd, end);
            if (ce > cs)
            {
                PaintColor c = new(v.Color.R, v.Color.G, v.Color.B, v.Color.A);
                double x0 = bb.X + g.LocalX(f, cs), x1 = bb.X + g.LocalX(f, ce);
                _list.FillRect(ControlId(f, HostPart + 1), SnapRect(Math.Min(x0, x1), _baseY[f] + 1.5, Math.Abs(x1 - x0), 1), c);
            }
        }

        if (caret && e.Caret.Shape != CaretShape.Block)
        {
            FillHostCaret(f, caretX, bb.Y, bb.Height, next, in v);
        }

        return true;
    }

    // An empty line has no text fragment: the caret sits at the start of the element's content box.
    private void PaintHostEmptyCaret(int f)
    {
        HostEditView e = _hostEdit!;
        if (_hostEmptyBox < 0 || _hostEmptyDone || !e.CaretVisible || _tree.BoxOf(f) != _hostEmptyBox)
        {
            return;
        }

        _hostEmptyDone = true;
        Box box = _boxes.Make(_hostEmptyBox);
        ref readonly ComputedValues v = ref box.Values;
        double lh = e.LineHeight > 0 ? e.LineHeight : v.FontSize * 1.15;
        if (e.CaretEdge != 0)
        {
            // Between two elements with no text beside the caret: it stands at the edge of the element it touches, as tall as that element
            // when it is inline and one line when it is a block. An inline element broken over lines is measured by its first fragment.
            Rect eb = _tree.AbsoluteBorderBox(_tree.Make(f));
            FillHostCaret(f, e.CaretEdge == 2 ? eb.Right : eb.X, eb.Y, v.Display.IsInlineLevel ? eb.Height : lh, 0, in v);
            return;
        }

        var g = new TextGeometry(_tree, _hostEmptyNode, default, lh, true);
        if (g.TryContentRect(out Rect content))
        {
            FillHostCaret(f, content.X, content.Y, lh, 0, in v);
        }
    }

    private void FillHostCaret(int f, double x, double y, double h, double next, in ComputedValues v)
    {
        CaretLook look = _hostEdit!.Caret;
        if (!look.Hidden)
        {
            FillCaretArea(ControlId(f, HostPart + 2), look, InsideClip(f, x), y, h, next, _hostEdit.CaretColor, in v);
        }
    }
}
