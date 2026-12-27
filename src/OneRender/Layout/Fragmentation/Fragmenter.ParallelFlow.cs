using OneRender.Style;
using OneRender.Tree;

namespace OneRender.Layout;

internal sealed partial class Fragmenter
{
    // CSS Fragmentation 3 section 5.1 (parallel flows): a float that does not fit where it would go is pushed to the next fragmentainer,
    // and what follows it in the flow is not displaced by it in the fragmentainer it left: a block formatting context root, or a box that
    // clears, goes on from where the in-flow content stopped. The strip is laid out with the float beside everything after it, so the
    // flow after the float is pulled back up by the float's height here, the float is put at the start of the fragmentainer it was
    // pushed to, and room for it is opened in what follows, which then continues below the float in that fragmentainer.
    private const int MaxParallelFloats = 16;
    private int _parallelDone;
    private bool _gapForceGrow;
    private const int MaxParallelDepth = 4096; // a power of two, so that doubling meets it
    private int[] _pfNode = new int[16];
    private double[] _pfTop = new double[16];
    private int[] _pfLater = new int[16];

    private bool TryParallelFloats(FragmentTree tree, in PlanInput inp)
    {
        if (_parallelDone >= MaxParallelFloats || inp.Wrap || inp.Nested || inp.Columns < 2 || _planN == 0)
        {
            return false;
        }

        PlanRecord plan = _plans[_planN - 1];
        if (plan.Wrap || plan.Nested || plan.RowCount != 1 || plan.SpanCount != 0)
        {
            return false;
        }

        RowRecord row = _rows[plan.RowStart];
        if (row.FkCount < 2 || !(row.H >= 1))
        {
            return false;
        }

        _t = tree;
        UseBoxes(tree.Boxes);
        int root = inp.Frag;
        double stripOrigin = -inp.ContentTop;
        // Walk the strip with an explicit stack for floats as wide as a column that start where a fragmentainer does.
        int sp = 0;
        _pfNode[sp] = root;
        _pfTop[sp++] = stripOrigin;
        int steps = 0;
        while (sp > 0 && steps < 100_000)
        {
            sp--;
            int node = _pfNode[sp];
            double nodeTop = _pfTop[sp];
            for (int c = tree.FirstChildOf(node); c >= 0; c = tree.NextSiblingOf(c))
            {
                steps++;
                if ((FragmentKind)tree.KindOf(c) != FragmentKind.Box || tree.BoxOf(c) < 0)
                {
                    continue;
                }

                Box b = _boxes.Make(tree.BoxOf(c));
                Rect r = tree.BorderBoxOf(c);
                double top = nodeTop + r.Y;
                if (b.Values.Floating != FloatKind.None && !IsAbsolute(b))
                {
                    if (r.Width >= inp.ColW - 0.5 && TryDeferFloat(tree, in inp, in plan, in row, c, node, top, top + r.Height, stripOrigin))
                    {
                        _parallelDone++;
                        return true;
                    }

                    continue;
                }

                if (b.Context is FormattingContext.Block or FormattingContext.FlowRoot && !IsAbsolute(b) && sp < MaxParallelDepth)
                {
                    if (sp == _pfNode.Length)
                    {
                        Array.Resize(ref _pfNode, sp * 2);
                        Array.Resize(ref _pfTop, sp * 2);
                    }

                    _pfNode[sp] = c;
                    _pfTop[sp++] = top;
                }
            }
        }

        return false;
    }

    private bool TryDeferFloat(FragmentTree tree, in PlanInput inp, in PlanRecord plan, in RowRecord row, int f, int parent, double top, double bottom, double stripOrigin)
    {
        double height = bottom - top;
        if (!(height > Eps))
        {
            return false;
        }

        // The float starts a fragmentainer, and the one before it was left with room: that is what a float pushed to the next one looks like.
        int k = -1;
        for (int i = 1; i < row.FkCount; i++)
        {
            if (Math.Abs(_pYs[row.FkStart + i] - top) <= 0.5)
            {
                k = i;
                break;
            }
        }

        if (k < 1)
        {
            return false;
        }

        double prevStart = _pYs[row.FkStart + k - 1], prevEnd = _pYe[row.FkStart + k - 1];
        double room = row.H - (prevEnd - prevStart + _pT[row.FkStart + k - 1]);
        if (room < 1)
        {
            return false;
        }

        // Everything after the float up to the container's children: its later siblings, and those of its ancestors. They must start at
        // the float's bottom edge, which is where the float's exclusion put them.
        int below = -1;
        for (int cur = f, up = parent; ; )
        {
            Rect pr = tree.BorderBoxOf(cur);
            for (int s = tree.NextSiblingOf(cur); s >= 0; s = tree.NextSiblingOf(s))
            {
                if ((FragmentKind)tree.KindOf(s) != FragmentKind.Box || tree.BoxOf(s) < 0)
                {
                    continue;
                }

                Box sb = _boxes.Make(tree.BoxOf(s));
                if (sb.Values.Floating != FloatKind.None || IsAbsolute(sb))
                {
                    continue;
                }

                below = s;
                break;
            }

            if (below >= 0 || up == inp.Frag || up < 0)
            {
                break;
            }

            // An ancestor of the float that holds anything below it would shrink with the flow; only ones that end by the float do not.
            if (tree.BorderBoxOf(up).Height > Eps && tree.BorderBoxOf(up).Y + tree.BorderBoxOf(up).Height > pr.Y + pr.Height + Eps)
            {
                return false;
            }

            cur = up;
            up = tree.ParentOf(up);
            if (up < 0)
            {
                return false;
            }
        }

        // A box that clears the float stays below it, in whatever fragmentainer the float landed.
        if (below < 0 || _boxes.Make(tree.BoxOf(below)).Values.Clear != ClearKind.None)
        {
            return false;
        }

        // The first box of the flow after the float, at its bottom edge.
        double belowTop = StripTopOf(tree, below, inp.Frag, stripOrigin);
        if (Math.Abs(belowTop - bottom) > 0.5)
        {
            return false;
        }

        // The ancestor of the float that is a child of the container, and the container's later children (they all follow the float).
        int anchor = f;
        while (tree.ParentOf(anchor) != inp.Frag)
        {
            anchor = tree.ParentOf(anchor);
            if (anchor < 0)
            {
                return false;
            }
        }

        // The flow after the float goes on from where the in-flow content of the fragmentainer before it stopped.
        double pull = Math.Max(height, belowTop - prevEnd);
        // 1. Pull the flow after the float up; 2. put the float at the start of its fragmentainer; 3. open room for it.
        for (int cur = f; cur != inp.Frag && cur >= 0; cur = tree.ParentOf(cur))
        {
            for (int s = tree.NextSiblingOf(cur); s >= 0; s = tree.NextSiblingOf(s))
            {
                if ((FragmentKind)tree.KindOf(s) != FragmentKind.Box || (tree.BoxOf(s) >= 0 && IsFloatOrAbs(tree.BoxOf(s))))
                {
                    continue;
                }

                Rect sr = tree.BorderBoxOf(s);
                tree.SetBorderBox(new Fragment(tree, s), new Rect(sr.X, sr.Y - pull, sr.Width, sr.Height));
            }
        }

        // Fragmentainer k - 1 is now full: the float starts the next one, a whole fragmentainer's block size on from where that began.
        double boundary = prevStart + row.H - _pT[row.FkStart + k - 1];
        Rect fr = tree.BorderBoxOf(f);
        tree.SetBorderBox(new Fragment(tree, f), new Rect(fr.X, fr.Y + (boundary - top), fr.Width, fr.Height));

        int laterN = 0;
        for (int s = tree.NextSiblingOf(anchor); s >= 0; s = tree.NextSiblingOf(s))
        {
            if ((FragmentKind)tree.KindOf(s) == FragmentKind.Box && !(tree.BoxOf(s) >= 0 && IsFloatOrAbs(tree.BoxOf(s))))
            {
                if (laterN == _pfLater.Length)
                {
                    Array.Resize(ref _pfLater, laterN * 2);
                }

                _pfLater[laterN++] = s;
            }
        }

        if (laterN > 0)
        {
            _gapForceGrow = true;
            try
            {
                OpenGap(inp.Frag, new ReadOnlySpan<int>(_pfLater, 0, laterN), boundary + inp.ContentTop, boundary + inp.ContentTop, height);
            }
            finally
            {
                _gapForceGrow = false;
            }
        }

        return true;
    }

    private bool IsFloatOrAbs(int box)
    {
        Box b = _boxes.Make(box);
        return b.Values.Floating != FloatKind.None || IsAbsolute(b);
    }

    // The strip offset of a fragment's top edge.
    private static double StripTopOf(FragmentTree tree, int frag, int root, double stripOrigin)
    {
        double y = stripOrigin;
        for (int cur = frag; cur >= 0 && cur != root; cur = tree.ParentOf(cur))
        {
            y += tree.BorderBoxOf(cur).Y;
        }

        return y;
    }
}
