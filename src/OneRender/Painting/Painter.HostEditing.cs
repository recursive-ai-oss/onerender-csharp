using System.Numerics;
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
        ResolvePageSelection(v);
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
        if (segs == 0 && _hostCaretBox < 0 && _hostEmptyBox < 0 && _hostCompBox < 0 && !_selRange)
        {
            return;
        }

        _hostEdit = v;
        if (_hostCaretBox >= 0)
        {
            // The fragment that holds the caret (found in the off phase of the blink too, where it paints a transparent item so that a blink rewrites it in place): the one whose text covers its offset, else the last one that ends there.
            for (int i = 0; i < _tree.Count; i++)
            {
                if (_tree.BoxOf(i) != _hostCaretBox || (FragmentKind)_tree.KindOf(i) != FragmentKind.Text)
                {
                    continue;
                }

                int start = _tree.TextStartOf(i), end = start + _tree.TextLengthOf(i);
                if (v.CaretOffset >= start && v.CaretOffset < end && !(v.CaretUpstream && v.CaretOffset == start))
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

        if (_selRange && PaintSelectedText(f))
        {
            return true;
        }

        int box = _tree.BoxOf(f);
        bool caret = f == _hostCaretFragment;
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
        double caretX = 0, next = 0, origin = bb.X;
        FlowFrame frame = v.OwnFrame;
        if (caret)
        {
            // A vertical line's caret is placed in the frame its text is drawn in, and turned onto the page with it.
            origin = frame == FlowFrame.HorizontalTb ? bb.X : 0;
            caretX = origin + g.LocalX(f, e.CaretOffset);
            if (e.Caret.Shape != CaretShape.Bar && e.CaretOffset < end)
            {
                next = NextAdvance(in g, f, e.CaretOffset, ref caretX, origin);
            }

            if (e.Caret.Shape == CaretShape.Block)
            {
                // The block lies behind the character it covers.
                FillLineCaret(f, frame, caretX, bb, next, in v);
            }
        }

        PaintTextSpelled(f);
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
            FillLineCaret(f, frame, caretX, bb, next, in v);
        }

        return true;
    }

    // An empty line has no text fragment: the caret sits at the start of the element's content box.
    private void PaintHostEmptyCaret(int f)
    {
        HostEditView e = _hostEdit!;
        if (_hostEmptyBox < 0 || _hostEmptyDone || _tree.BoxOf(f) != _hostEmptyBox)
        {
            return;
        }

        _hostEmptyDone = true;
        Box box = _boxes.Make(_hostEmptyBox);
        ref readonly ComputedValues v = ref box.Values;
        // Asked again here: a face that arrived after the caret was placed changes the line.
        double lh = _fonts is not null ? FormMetrics.LineSpacing(_fonts, in v, withGap: false) : e.LineHeight > 0 ? e.LineHeight : v.FontSize * 1.15;
        (double ascent, double leading) = CaretLook.Placement(_fonts, in v, lh);
        if (e.CaretEdge != 0)
        {
            // Between two elements with no text beside the caret: it stands at the edge of the element it touches, as tall as that element
            // when it is inline and one line when it is a block. An inline element broken over lines is measured by its first fragment.
            Rect eb = _tree.AbsoluteBorderBox(_tree.Make(f));
            double cx = e.CaretEdge == 2 ? eb.Right : eb.X;
            if (v.Display.IsInlineLevel && LineBaseline(f, out double baseline))
            {
                // The caret keeps the font's own height and stands on the line's baseline, as it does beside text, whatever the height of the
                // element it touches (an inline block or image sits on the baseline and may be taller or shorter than the font).
                FillHostCaret(f, cx, baseline - ascent, lh, in v);
                return;
            }

            FillHostCaret(f, cx, eb.Y, v.Display.IsInlineLevel ? eb.Height : lh, in v);
            return;
        }

        var g = new TextGeometry(_tree, _hostEmptyNode, default, lh, true);
        if (g.TryContentRect(out Rect content))
        {
            FillHostCaret(f, content.X, content.Y + leading, lh, in v);
        }
    }

    // The baseline of the line that holds fragment f, in document px.
    private bool LineBaseline(int f, out double baseline)
    {
        for (int p = _tree.ParentOf(f); p >= 0; p = _tree.ParentOf(p))
        {
            if ((FragmentKind)_tree.KindOf(p) == FragmentKind.Line)
            {
                baseline = _baseY[p];
                return !double.IsNaN(baseline);
            }
        }

        baseline = 0;
        return false;
    }

    // The caret beside the text of fragment f, whose box is bb; x runs along the line.
    private void FillLineCaret(int f, FlowFrame frame, double x, Rect bb, double next, in ComputedValues v)
    {
        if (frame == FlowFrame.HorizontalTb)
        {
            FillHostCaret(f, x, bb.Y, bb.Height, in v, next);
            return;
        }

        if (_scopes + 1 >= MaxScopes)
        {
            return;
        }

        Matrix3x2 m = TurnMatrix(frame, _baseY[f], _absY[f], bb.Height);
        double top = frame == FlowFrame.SidewaysLr ? _absX[f] - m.M31 : m.M31 - _absX[f] - bb.Width;
        _list.PushTransform(ControlId(f, HostPart + 3), m);
        _scopes++;
        FillHostCaret(f, x, top, bb.Width, in v, next, clip: false);
        _list.PopTransform();
        _scopes--;
    }

    private void FillHostCaret(int f, double x, double y, double h, in ComputedValues v, double next = 0, bool clip = true)
    {
        CaretLook look = _hostEdit!.Caret;
        if (look.Hidden)
        {
            return;
        }

        PaintColor c = _hostEdit.CaretVisible ? look.Color(_hostEdit.CaretColor, in v) : default;
        _list.FillRect(ControlId(f, HostPart + 2), CaretRectOf(clip ? InsideClip(f, x) : x, y, h, look, CaretWidth(look, next, in v)), c);
    }

    // A caret at the end of a line that exactly fills a clipping box would lie wholly outside it: it is drawn 1 px inside (Chrome 156).
    private double InsideClip(int f, double x)
    {
        for (int p = _tree.ParentOf(f); p >= 0; p = _tree.ParentOf(p))
        {
            int box = _tree.BoxOf(p);
            if (box < 0)
            {
                continue;
            }

            ref readonly ComputedValues v = ref _boxes.Make(box).Values;
            if (v.OverflowX != OverflowKind.Visible)
            {
                double edge = _tree.AbsoluteBorderBox(_tree.Make(p)).Right - v.BorderRightWidth;
                return x >= edge - 0.5 && x <= edge + 1 ? edge - 1 : x;
            }
        }

        return x;
    }

    // What the last paint or patch resolved, so that a patch can repaint what the editing view used to touch as well as what it touches now.
    private int _jhCaretFragment = -1;
    private int _jhEmptyBox = -1;
    private int _jhCompBox = -1;
    private int _jhSegCount;
    private readonly int[] _jhSegBox = new int[HostEditView.MaxSegments];

    private void SnapshotHostEditing()
    {
        SnapshotPageSelection();
        _jhCaretFragment = _hostEdit is null ? -1 : _hostCaretFragment;
        _jhEmptyBox = _hostEdit is null ? -1 : _hostEmptyBox;
        _jhCompBox = _hostEdit is null ? -1 : _hostCompBox;
        _jhSegCount = 0;
        if (_hostEdit is not null)
        {
            for (int i = 0; i < _hostEdit.SegmentCount; i++)
            {
                _jhSegBox[_jhSegCount++] = _hostSegBox[i];
            }
        }
    }

    // Marks for repainting the fragments the editing view touched at the last paint and those it touches now. Text fragments are not chained
    // by box, so the boxes of text are left for the caller's single scan (it reads _tbMark).
    private bool MarkHostEditing(ref bool textTouched)
    {
        if (!MarkPageSelection())
        {
            return false;
        }

        if (_jhCaretFragment >= 0)
        {
            Mark(_jhCaretFragment);
        }

        if (_hostEdit is not null && _hostCaretFragment >= 0)
        {
            Mark(_hostCaretFragment);
        }

        MarkHostBox(_jhEmptyBox, ref textTouched);
        MarkHostBox(_jhCompBox, ref textTouched);
        for (int i = 0; i < _jhSegCount; i++)
        {
            MarkHostBox(_jhSegBox[i], ref textTouched);
        }

        if (_hostEdit is not null)
        {
            MarkHostBox(_hostEmptyBox, ref textTouched);
            MarkHostBox(_hostCompBox, ref textTouched);
            for (int i = 0; i < _hostEdit.SegmentCount; i++)
            {
                MarkHostBox(_hostSegBox[i], ref textTouched);
            }
        }

        return _rCount <= _n / 2;
    }

    private void MarkHostBox(int box, ref bool textTouched)
    {
        if (box < 0)
        {
            return;
        }

        if (_boxes.KindOf(box) == (byte)BoxKind.Text)
        {
            if (_tbMark.Length < _boxes.Count)
            {
                _tbMark = new int[Math.Max(_boxes.Count, _tbMark.Length * 2)];
            }

            _tbMark[box] = _rStamp;
            textTouched = true;
            return;
        }

        for (int f = _tree.FirstFragmentOfBox(box); f >= 0; f = _tree.NextOfBoxOf(f))
        {
            Mark(f);
        }
    }
}
