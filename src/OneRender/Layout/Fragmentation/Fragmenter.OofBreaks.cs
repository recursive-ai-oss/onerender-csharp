using OneRender.Style;
using OneRender.Tree;

namespace OneRender.Layout;

internal sealed partial class Fragmenter
{
    // CSS Position 3 §4.1 / Break 3 §5.1: an absolutely positioned box is fragmented in its containing block's fragmentation context
    // with its own content breaking by the usual rules (avoid, orphans and widows, forced breaks). The strip cut alone only knows where
    // the columns end, so each such box is sliced on its own first: the content after every break it takes moves down to the start
    // of the next fragmentainer (as flex containers are unfolded), the box grows by what moved, and the strip cut then falls exactly
    // between the pieces.
    private const int MaxOofBreakBoxes = 1024;
    private int[] _absNodes = new int[16];
    private int _absN;

    private void NoteAbsNode(int node)
    {
        if (_absN >= MaxOofBreakBoxes)
        {
            return;
        }

        if (_absN == _absNodes.Length)
        {
            Array.Resize(ref _absNodes, _absN * 2);
        }

        _absNodes[_absN++] = node;
    }

    // Opens the breaks of every positioned box found by the last ComputeOofExtent; true when something moved.
    private bool OpenAbsBreaks(int root, in PlanRecord plan, CancellationToken ct)
    {
        if (_kind is not (FragmentationKind.Column or FragmentationKind.Page) || _absN == 0 || plan.Nested || plan.Wrap)
        {
            return false;
        }

        bool any = false;
        for (int i = 0; i < _absN; i++)
        {
            if ((i & 63) == 63)
            {
                ct.ThrowIfCancellationRequested();
            }

            int node = _absNodes[i];
            double top = -plan.ContentTop;
            bool transformed = false;
            for (int n = node; n >= 0 && n != root; n = _t.ParentOf(n))
            {
                top += _t.BorderBoxOf(n).Y;
                if ((FragmentKind)_t.KindOf(n) == FragmentKind.Box && _boxes.Make(_t.BoxOf(n)).Values.CreatesTransformContext)
                {
                    // A transform applies to the fragments after they are cut, and its box's coordinates are its own.
                    transformed = true;
                }
            }

            if (transformed)
            {
                continue;
            }

            int row = 0;
            for (int r = 1; r < plan.RowCount; r++)
            {
                RowRecord rr = _rows[plan.RowStart + r];
                if (rr.FkCount > 0 && _pYs[rr.FkStart] <= top + Eps)
                {
                    row = r;
                }
            }

            any |= OpenAbsBreaks(node, top, _rows[plan.RowStart + row], ct);
        }

        return any;
    }

    private bool OpenAbsBreaks(int node, double top, in RowRecord rec, CancellationToken ct)
    {
        double h = rec.H;
        if (rec.FkCount == 0 || !(h >= 1) || h >= 1e29)
        {
            return false;
        }

        Box b = _boxes.Make(_t.BoxOf(node));
        if (b.Values.Position != PositionKind.Absolute || IsMono(node, b) || AvoidInside(b.Values.BreakInside) || b.Values.HasSizeContainment)
        {
            return false;
        }

        if (_kind == FragmentationKind.Page && (!b.Values.Top.IsAuto || !b.Values.Bottom.IsAuto))
        {
            // A box with a definite block-start or block-end inset sits at a fixed offset on the page where it starts; its content is not
            // cut into the pages after it by the breaks inside it (the page names of its children included).
            return false;
        }

        bool flow = false;
        for (int g = _t.FirstChildOf(node); g >= 0; g = _t.NextSiblingOf(g))
        {
            if ((FragmentKind)_t.KindOf(g) == FragmentKind.Line || InFlowBox(g))
            {
                flow = true;
                break;
            }
        }

        if (!flow)
        {
            return false;
        }

        int fk = rec.FkStart, last = rec.FkCount - 1;
        double limit = _pYs[fk + last] + h - _pT[fk + last];
        int k = 0;
        while (k < last && !(top + Eps < _pYe[fk + k]))
        {
            k++;
        }

        double edge = k < last ? _pYe[fk + k] : limit;
        double room0 = edge - top;
        List<RepeatRecord>? savedRepeats = _repeats.Count > 0 ? new List<RepeatRecord>(_repeats) : null;
        _subCollect = true;
        try
        {
            CollectCore(_t, node, 0, _kind, false, default, true, ct);
        }
        finally
        {
            _subCollect = false;
            if (savedRepeats != null)
            {
                _repeats.Clear();
                _repeats.AddRange(savedRepeats);
            }
        }

        Finish();
        if (!RowHasChildren(0))
        {
            return false;
        }

        double rs = RowFirst(0), re = Math.Max(rs, RowLast(0));
        Span<double> sz = stackalloc double[2];
        sz[0] = Math.Max(1, room0 - rs);
        sz[1] = h;
        ClearRecord();
        SliceResult sr = Slice(0, CandidateCount, rs, re, sz, 1000, true);
        double cs = 0;
        for (int j = 0; j + 1 < sr.Count; j++)
        {
            double ye = _fkYe[j], ys = _fkYs[j + 1];
            double pe = top + ye + cs, ps = top + ys + cs;
            double bd = AbsBoundary(pe, fk, last, limit, h);
            double d = bd - ps;
            if (Math.Abs(d) > Eps)
            {
                cs += OpenGap(node, default, ye + cs, ys + cs, d);
            }
        }

        ClearRecord();
        if (Math.Abs(cs) <= Eps)
        {
            return false;
        }

        // The box holds its content: an auto height grows by what moved.
        if (b.Values.Height.Kind == LengthKind.Auto)
        {
            Rect r = _t.BorderBoxOf(node);
            _t.SetBorderBox(new Fragment(_t, node), new Rect(r.X, r.Y, r.Width, Math.Max(0, r.Height + cs)));
            Rect ov = _t.OverflowOf(node);
            if (ov.Bottom >= r.Height - Eps)
            {
                _t.SetScrollableOverflow(new Fragment(_t, node), new Rect(ov.X, ov.Y, ov.Width, Math.Max(0, ov.Height + cs)));
            }
        }

        return true;
    }

    // The first fragmentainer boundary at or after y: the ends of the row's fragmentainers, then one every h past the last.
    private double AbsBoundary(double y, int fk, int last, double limit, double h)
    {
        for (int k = 0; k < last; k++)
        {
            double e = _pYe[fk + k];
            if (e >= y - Eps)
            {
                return e;
            }
        }

        if (y <= limit + Eps)
        {
            return limit;
        }

        return limit + (Math.Ceiling((y - limit - Eps) / h) * h);
    }
}
