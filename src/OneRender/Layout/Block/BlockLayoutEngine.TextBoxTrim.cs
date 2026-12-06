using OneRender.Style;
using OneRender.Tree;

namespace OneRender.Layout;

public sealed partial class BlockLayoutEngine
{
    private const int MaxTrimDepth = 256;

    // CSS Inline 3 section 6.2 (text-box-trim) on a block container: the block-start side of its first formatted line and the block-end side
    // of its last are cut back to the text-box-edge metrics of the block that holds the line, by moving the content up and taking the
    // trimmed space off the content height. Called as the container closes, when its children are final. Padding or a border of the
    // container itself does not count as intervening; that of a block between it and the line does (the trim then has no effect).
    private void ApplyTextBoxTrim(ref Frame t, ref double cursor)
    {
        if (t.Box < 0)
        {
            return;
        }

        Box c = _boxes.Make(t.Box);
        int trim = c.Values.Ext.TextBoxTrim;
        if (trim == 0 || c.Kind != BoxKind.Container || c.Context is not (FormattingContext.Block or FormattingContext.FlowRoot))
        {
            return;
        }

        // In vertical-lr the lines have their over side at the block-end side (Writing Modes 4 section 7.5), so the block-start edge is
        // the line's under side and the block-end edge its over side.
        bool swap = c.Values.Frame == FlowFrame.VerticalLr;

        int frag = t.Frag;
        double startTrim = 0, endTrim = 0;
        bool any = false;
        double lineEnd = double.PositiveInfinity;
        if ((trim & 1) != 0 && FindEdgeLine(frag, true, out int sl, out double sTop))
        {
            // A negative margin can put the line above the content edge; the line's own over side is still what is cut, no more.
            // When a block between has trimmed itself, the line sits where that trim left it and the original distance is what remains.
            startTrim = (_edgeThroughTrim ? sTop - t.ContentTop : Math.Max(0, sTop - t.ContentTop)) + (swap ? _out.LineEdgeOf(sl).Under : _out.LineEdgeOf(sl).Over);
            any = true;
        }

        if ((trim & 2) != 0 && FindEdgeLine(frag, false, out int el, out double eTop))
        {
            lineEnd = eTop + _out.BorderBoxOf(el).Height;
            double endGap = t.ContentTop + cursor - (eTop + _out.BorderBoxOf(el).Height);
            endTrim = (_edgeThroughTrim ? endGap : Math.Max(0, endGap)) + (swap ? _out.LineEdgeOf(el).Over : _out.LineEdgeOf(el).Under);
            ClearKind br = ClearOfLastBreak(el);
            if (br != ClearKind.None && _bsp > 0)
            {
                // The clearance a <br clear> asks for stays: the end edge may not move above the floats it clears.
                double clearTo = ClearEdge(in _bfcs[_bsp - 1], br) - t.BfcTop;
                endTrim = Math.Max(0, Math.Min(endTrim, cursor - clearTo));
            }

            any = true;
        }

        if (!any || (startTrim == 0 && endTrim == 0))
        {
            return;
        }

        if (startTrim != 0 && !t.MemoHit)
        {
            for (int ch = _out.FirstChildOf(frag); ch >= 0; ch = _out.NextSiblingOf(ch))
            {
                if (_out.KindOf(ch) == (byte)FragmentKind.Box && _out.BoxOf(ch) >= 0 && (_boxes.Make(_out.BoxOf(ch)).Flags & BoxTraits.OutOfFlow) != 0)
                {
                    continue;
                }

                Rect b = _out.BorderBoxOf(ch);
                _out.SetBorderBox(new Fragment(_out, ch), new Rect(b.X, b.Y - startTrim, b.Width, b.Height));
            }

            if (!double.IsNaN(t.FirstBaseline))
            {
                t.FirstBaseline -= startTrim;
            }

            t.OvT -= startTrim;
            t.OvB -= startTrim;
        }

        if ((t.Flags & FrameFlags.Bfc) != 0 && _bsp > 0 && !t.MemoHit)
        {
            ShiftTrimmedFloats(ref t, frag, startTrim, endTrim, lineEnd);
        }

        cursor -= startTrim + endTrim;
        t.Cursor = cursor;
    }

    // The floats of a block formatting context root follow its trimmed content: all move up with the start trim, and those that come after
    // the last line (floats at the end of the content) also with the end trim, so they stay at the end edge the trim leaves. The float
    // list and the extents derived from it are brought along (css-inline text-box-trim out-of-flow-002).
    private void ShiftTrimmedFloats(ref Frame t, int frag, double startTrim, double endTrim, double lineEnd)
    {
        ref BfcState s = ref _bfcs[_bsp - 1];
        for (int ch = _out.FirstChildOf(frag); ch >= 0; ch = _out.NextSiblingOf(ch))
        {
            if (_out.KindOf(ch) != (byte)FragmentKind.Box || _out.BoxOf(ch) < 0)
            {
                continue;
            }

            Box b = _boxes.Make(_out.BoxOf(ch));
            if ((b.Flags & BoxTraits.OutOfFlow) == 0 || b.Values.Floating == FloatKind.None)
            {
                continue;
            }

            Rect r = _out.BorderBoxOf(ch);
            double mt = b.Values.MarginTop.Kind == LengthKind.Px ? b.Values.MarginTop.Value : 0;
            double outerTop = r.Y - mt;
            double shift = startTrim + (outerTop >= lineEnd - 0.001 ? endTrim : 0);
            if (shift == 0)
            {
                continue;
            }

            double bfcTop = t.BfcTop + (outerTop - t.ContentTop);
            bool left = b.Values.Floating == FloatKind.Left;
            for (int i = s.FloatBase; i < _floatCount; i++)
            {
                if (_floats[i].IsLeft == left && Math.Abs(_floats[i].Top - bfcTop) < 0.001)
                {
                    _floats[i].Top -= shift;
                    _floats[i].Bottom -= shift;
                    break;
                }
            }

            _out.SetBorderBox(new Fragment(_out, ch), new Rect(r.X, r.Y - shift, r.Width, r.Height));
        }

        s.MaxBottom = s.MaxBottomLeft = s.MaxBottomRight = s.TopFloor = double.NegativeInfinity;
        for (int i = s.FloatBase; i < _floatCount; i++)
        {
            ref FloatRect f = ref _floats[i];
            s.MaxBottom = Math.Max(s.MaxBottom, f.Bottom);
            if (f.IsLeft)
            {
                s.MaxBottomLeft = Math.Max(s.MaxBottomLeft, f.Bottom);
            }
            else
            {
                s.MaxBottomRight = Math.Max(s.MaxBottomRight, f.Bottom);
            }

            s.TopFloor = Math.Max(s.TopFloor, f.Top);
        }
    }

    // The clear value of the <br> that ends a line, or none. Trimming the end of a container must not pull its end edge back across the
    // floats that break clears (css-inline text-box-trim float-clear-br tests).
    private ClearKind ClearOfLastBreak(int line)
    {
        for (int ch = _out.LastChildOf(line); ch >= 0; ch = _out.PreviousSiblingOf(ch))
        {
            if (_out.KindOf(ch) == (byte)FragmentKind.Box && _out.BoxOf(ch) >= 0)
            {
                Box b = _boxes.Make(_out.BoxOf(ch));
                if (b.Kind == BoxKind.LineBreak)
                {
                    return b.Values.Clear;
                }
            }
            else if (_out.KindOf(ch) == (byte)FragmentKind.Text)
            {
                return ClearKind.None;
            }
        }

        return ClearKind.None;
    }

    // The first (or last) formatted line box under the fragment through blocks that have no border or padding on that side, with the top of
    // that line in the fragment's border-box coordinates. Out-of-flow boxes are skipped, and so are lines with nothing on them (the empty
    // part of an inline box that a block splits, CSS2 section 9.2.1.1); any other box that is not a plain block ends the search.
    private bool _edgeThroughTrim;

    private bool FindEdgeLine(int frag, bool start, out int line, out double top)
    {
        _edgeThroughTrim = false;
        line = -1;
        top = 0;
        int cur = start ? _out.FirstChildOf(frag) : _out.LastChildOf(frag);
        for (int steps = 0; steps < MaxTrimDepth * 64; steps++)
        {
            if (cur < 0)
            {
                return false;
            }

            byte kind = _out.KindOf(cur);
            bool skip = false;
            if (kind == (byte)FragmentKind.Box && _out.BoxOf(cur) >= 0 && (_boxes.Make(_out.BoxOf(cur)).Flags & BoxTraits.OutOfFlow) != 0)
            {
                skip = true;
            }
            else if (kind == (byte)FragmentKind.Line)
            {
                if (LineHasContent(cur, start, out bool decorated))
                {
                    line = cur;
                    top = OffsetWithin(cur, frag);
                    return true;
                }

                if (decorated)
                {
                    return false; // an inline box with block-axis border or padding stands between the container and its text
                }

                skip = true;
            }
            else if (kind != (byte)FragmentKind.Box || _out.BoxOf(cur) < 0)
            {
                return false;
            }
            else
            {
                Box b = _boxes.Make(_out.BoxOf(cur));
                if (b.Kind == BoxKind.Inline)
                {
                    // The empty start or end of an inline box that a block splits (CSS2 section 9.2.1.1): nothing to trim to.
                    // Borders or padding of the box on that side are intervening (css-inline half-leading-block-box-003).
                    if (HasBlockDecoration(in b, start))
                    {
                        return false;
                    }

                    skip = true;
                }
                else
                {
                    if (b.Kind != BoxKind.Container || b.Context is not (FormattingContext.Block or FormattingContext.FlowRoot)
                        || !(b.Values.Display.IsBlockLevel || b.IsAnonymous) || (b.Parent.IsNull ? false : b.Values.WritingMode != b.Parent.Values.WritingMode))
                    {
                        return false;
                    }

                    if (b.Values.Ext.TextBoxTrim != 0)
                    {
                        _edgeThroughTrim = true;
                    }

                    Insets border = _out.BorderOf(cur), padding = _out.PaddingOf(cur);
                    if (start ? border.Top + padding.Top != 0 : border.Bottom + padding.Bottom != 0)
                    {
                        return false;
                    }
                }
            }

            if (!skip)
            {
                int inner = start ? _out.FirstChildOf(cur) : _out.LastChildOf(cur);
                if (inner >= 0)
                {
                    cur = inner;
                    continue;
                }

                // A block with nothing in it stands between the container and its lines (css-inline text-box-trim half-leading-block-box-001).
                if (kind == (byte)FragmentKind.Box)
                {
                    return false;
                }
            }

            // Next in flow order, climbing out of finished blocks (never above frag).
            int next = start ? _out.NextSiblingOf(cur) : _out.PreviousSiblingOf(cur);
            while (next < 0)
            {
                cur = _out.ParentOf(cur);
                if (cur < 0 || cur == frag)
                {
                    return false;
                }

                next = start ? _out.NextSiblingOf(cur) : _out.PreviousSiblingOf(cur);
            }

            cur = next;
        }

        return false;
    }

    // Border or padding on the block-start (or block-end) side of an inline box, from its computed style: an empty box lays out no
    // fragment size, but still stands between the container and its lines.
    private static bool HasBlockDecoration(in Box b, bool start)
    {
        ref readonly ComputedValues v = ref b.Values;
        return start
            ? v.BorderTopWidth != 0 || (v.PaddingTop.Kind == LengthKind.Px ? v.PaddingTop.Value != 0 : v.PaddingTop.Kind != LengthKind.Auto)
            : v.BorderBottomWidth != 0 || (v.PaddingBottom.Kind == LengthKind.Px ? v.PaddingBottom.Value != 0 : v.PaddingBottom.Kind != LengthKind.Auto);
    }

    private double OffsetWithin(int node, int frag)
    {
        double y = 0;
        for (int n = node; n >= 0 && n != frag; n = _out.ParentOf(n))
        {
            y += _out.BorderBoxOf(n).Y;
        }

        return y;
    }

    // A line has content when text, a break or an atomic inline sits on it; an inline box alone does not count.
    private bool LineHasContent(int line, bool start, out bool decorated)
    {
        decorated = false;
        int n = _out.FirstChildOf(line);
        for (int steps = 0; n >= 0 && steps < 100000; steps++)
        {
            byte kind = _out.KindOf(n);
            if (kind == (byte)FragmentKind.Text)
            {
                return true;
            }

            if (kind == (byte)FragmentKind.Box && _out.BoxOf(n) >= 0)
            {
                if (_boxes.Make(_out.BoxOf(n)).Kind != BoxKind.Inline)
                {
                    return true;
                }

                Box ib = _boxes.Make(_out.BoxOf(n));
                if (HasBlockDecoration(in ib, start))
                {
                    decorated = true;
                }
            }

            int inner = _out.FirstChildOf(n);
            if (inner >= 0)
            {
                n = inner;
                continue;
            }

            while (n >= 0 && n != line && _out.NextSiblingOf(n) < 0)
            {
                n = _out.ParentOf(n);
            }

            if (n < 0 || n == line)
            {
                return false;
            }

            n = _out.NextSiblingOf(n);
        }

        return false;
    }
}
