using OneRender.Style;
using OneRender.Tree;

namespace OneRender.Layout;

// Flex containers that a break crosses (CSS Flexbox 1 §12, CSS Fragmentation 3 §5). The strip is laid out unfragmented, which gets the
// size of a flex line wrong once a fragmentainer boundary falls inside it: each item of a row breaks where its own content allows (and
// the line grows to hold the items that were pushed down), and each line of a column container breaks on its own. After the first plan
// has shown where the fragmentainers start, such a container is "unfolded": the content after each break inside an item or line is
// moved down to the top of the next fragmentainer, so the container's strip is as tall as its fragments together, and the plan is
// made again with forced breaks at those boundaries.
internal sealed partial class Fragmenter
{
    private struct FlexRec
    {
        public int Frag;
        public double Top;
        public double Bottom;
    }

    private struct UnfoldRec
    {
        public int Frag;
        public int BStart;

        /// <summary>The number of forced boundaries recorded for the container; negative when the container was looked at and left to the plain cut.</summary>
        public int BCount;

        /// <summary>How far the unfolded content reaches (strip offset); content past a fixed-height container carries on in the fragmentainers after it.</summary>
        public double Reach;
    }

    private struct UItem
    {
        public int Frag;
        public double Top;
        public double Bottom;
        public double Left;
        public double Right;
        public double MTop;
        public double MBottom;
        public bool AutoHeight;

        /// <summary>Where the item's own content ends, from its border-box top, with its bottom padding and border; 0 when not measured.</summary>
        public double ContentEnd;
        public int CutStart;
        public int CutCount;
        public bool Over;

        /// <summary>How far the item moves down by itself to the next fragmentainer.</summary>
        public double Push;

        /// <summary>The item has no break points of its own (CSS Break 3 section 4.1).</summary>
        public bool Monolithic;
    }

    private const int MaxUnfolds = 64;

    private FlexRec[] _flexes = new FlexRec[8];
    private int _flexN;
    private bool _flexCollect;
    private bool _subCollect;
    private UnfoldRec[] _ufs = new UnfoldRec[4];
    private int _ufN;
    private double[] _ufB = new double[16];
    private int _ufBN;

    private UItem[] _ui = new UItem[16];
    private double[] _ucYe = new double[16];
    private double[] _ucYs = new double[16];
    private double[] _ucM = new double[16];
    private int _ucN;
    private int[] _utrack = new int[16];
    private readonly double[] _sz = new double[2];
    private double _uReach;
    private bool _uOpened;
    private int _uColsLeft;
    private double _uL0;
    private double _uH;
    private CancellationToken _uCt;

    // CSS Flexbox 1 §12.1 and Fragmentation 3 §3.1: the break values of the first flex items of a flex container count for its own
    // start, and those of the last items for its end. Which items are first: a row container's first (or last) flex line, and, in a
    // column container, the first (or last) item of every line (the lines lie side by side, each starting at the container's start).
    private bool FlexEdgeBits(int f, bool first, out BreakBits bits)
    {
        bits = BreakBits.None;
        Box fb = _boxes.Make(_t.BoxOf(f));
        ref readonly ComputedValues fv = ref fb.Values;
        if (fv.WritingMode != WritingModeKind.HorizontalTb)
        {
            return false;
        }

        var items = new List<int>();
        for (int g = _t.FirstChildOf(f); g >= 0; g = _t.NextSiblingOf(g))
        {
            if ((FragmentKind)_t.KindOf(g) == FragmentKind.Box && InFlowBox(g))
            {
                items.Add(g);
            }

            if (items.Count > 100_000)
            {
                return false;
            }
        }

        if (items.Count == 0)
        {
            return false;
        }

        // A grid's first and last rows count as the first and last lines of a wrapping flex row do (CSS Grid 2 section 13).
        bool grid = fb.Context == FormattingContext.Grid;
        bool column = !grid && fv.FlexDirection is FlexDirectionKind.Column or FlexDirectionKind.ColumnReverse;
        bool wrap = grid || fv.FlexWrap != FlexWrapKind.NoWrap;
        var pick = new List<int>();
        if (!column)
        {
            if (!wrap)
            {
                pick.AddRange(items);
            }
            else
            {
                // The first (last) line: grow it from the item nearest the start (end) while items overlap its extent.
                int seed = items[0];
                foreach (int g in items)
                {
                    Rect gr = _t.BorderBoxOf(g), sr = _t.BorderBoxOf(seed);
                    if (first ? gr.Y < sr.Y - Eps : gr.Bottom > sr.Bottom + Eps)
                    {
                        seed = g;
                    }
                }

                Rect lr = _t.BorderBoxOf(seed);
                double lo = lr.Y, hi = lr.Bottom;
                bool grew = true;
                while (grew)
                {
                    grew = false;
                    foreach (int g in items)
                    {
                        Rect gr = _t.BorderBoxOf(g);
                        bool inside = gr.Y < hi - Eps && gr.Bottom > lo + Eps;
                        if (inside && (gr.Y < lo - Eps || gr.Bottom > hi + Eps))
                        {
                            lo = Math.Min(lo, gr.Y);
                            hi = Math.Max(hi, gr.Bottom);
                            grew = true;
                        }
                    }
                }

                foreach (int g in items)
                {
                    Rect gr = _t.BorderBoxOf(g);
                    if (gr.Y < hi - Eps && gr.Bottom > lo + Eps || (gr.Height <= Eps && gr.Y >= lo - Eps && gr.Y <= hi + Eps))
                    {
                        pick.Add(g);
                    }
                }
            }
        }
        else if (!wrap)
        {
            int best = items[0];
            foreach (int g in items)
            {
                Rect gr = _t.BorderBoxOf(g), br = _t.BorderBoxOf(best);
                if (first ? gr.Y < br.Y - Eps : gr.Bottom > br.Bottom + Eps)
                {
                    best = g;
                }
            }

            pick.Add(best);
        }
        else
        {
            // Lines side by side: group by horizontal extent, take each group's first (last) item.
            items.Sort((a, b) => _t.BorderBoxOf(a).X.CompareTo(_t.BorderBoxOf(b).X));
            int i0 = 0;
            while (i0 < items.Count)
            {
                double right = _t.BorderBoxOf(items[i0]).Right;
                int i1 = i0 + 1;
                while (i1 < items.Count && _t.BorderBoxOf(items[i1]).X < right - Eps)
                {
                    right = Math.Max(right, _t.BorderBoxOf(items[i1]).Right);
                    i1++;
                }

                int best = items[i0];
                for (int k = i0; k < i1; k++)
                {
                    Rect gr = _t.BorderBoxOf(items[k]), br = _t.BorderBoxOf(best);
                    if (first ? gr.Y < br.Y - Eps : gr.Bottom > br.Bottom + Eps)
                    {
                        best = items[k];
                    }
                }

                pick.Add(best);
                i0 = i1;
            }
        }

        foreach (int g in pick)
        {
            bits |= ChainBits(g, first, out _, true);
        }

        return true;
    }

    private void NoteFlex(int c, double top, double bottom)
    {
        if (!_flexCollect || _subCollect)
        {
            return;
        }

        if (_flexN == _flexes.Length)
        {
            Array.Resize(ref _flexes, _flexN * 2);
        }

        _flexes[_flexN++] = new FlexRec { Frag = c, Top = top, Bottom = bottom };
    }

    private bool FlexUnfolded(int c, out int index)
    {
        for (int i = 0; i < _ufN; i++)
        {
            if (_ufs[i].Frag == c && _ufs[i].BCount >= 0)
            {
                index = i;
                return true;
            }
        }

        index = -1;
        return false;
    }

    private bool FlexKnown(int c)
    {
        for (int i = 0; i < _ufN; i++)
        {
            if (_ufs[i].Frag == c)
            {
                return true;
            }
        }

        return false;
    }

    // A forced break at every boundary inside an unfolded container: its items already stand where each fragmentainer begins.
    private void AddUnfoldedBreaks(int wi, int ui, double top, double bottom)
    {
        UnfoldRec u = _ufs[ui];
        BreakBits bits = (_kind == FragmentationKind.Column ? BreakBits.ForceColumn : BreakBits.ForcePage) | BreakBits.Unfolded;
        for (int i = 0; i < u.BCount; i++)
        {
            double b = _ufB[u.BStart + i];
            if (b > top + Eps && b < Math.Max(bottom, u.Reach) - Eps)
            {
                Add(b, b, in _walk[wi], 0, true, false, bits);
            }
        }
    }

    private bool UnderUnfolded(int frag)
    {
        for (int p = _t.ParentOf(frag), n = 0; p >= 0 && n < 100_000; p = _t.ParentOf(p), n++)
        {
            for (int i = 0; i < _ufN; i++)
            {
                if (_ufs[i].Frag == p && _ufs[i].BCount >= 0)
                {
                    return true;
                }
            }
        }

        return false;
    }

    private void AddRec(int frag, int bStart, int bCount, double reach = 0)
    {
        if (_ufN == _ufs.Length)
        {
            Array.Resize(ref _ufs, _ufN * 2);
        }

        _ufs[_ufN++] = new UnfoldRec { Frag = frag, BStart = bStart, BCount = bCount, Reach = reach };
    }

    // The end of the fragmentainer that holds strip offset y, for the container being unfolded: boundaries lie at l0, l0 + h, ...
    // An offset exactly on a boundary belongs to the fragmentainer that starts there.
    private double Limit(double y)
    {
        if (y + Eps < _uL0)
        {
            return _uL0;
        }

        return _uL0 + ((Math.Floor((y - _uL0 + Eps) / _uH) + 1) * _uH);
    }

    // The first boundary at or after y (an offset within a tolerance of a boundary counts as on it).
    private double NextBoundary(double y)
    {
        if (y <= _uL0 + Eps)
        {
            return _uL0;
        }

        return _uL0 + (Math.Ceiling((y - _uL0 - Eps) / _uH) * _uH);
    }

    private static double MarginPx(Length l, double basis)
    {
        if (l.Kind is not (LengthKind.Px or LengthKind.Percent or LengthKind.Calc))
        {
            return 0;
        }

        double m = l.Resolve(basis);
        return double.IsNaN(m) ? 0 : m;
    }

    // As BlockLayoutEngine cuts a top or bottom margin, so that both place a box alike.
    private static double BlockMargin(Length l, double basis) => LayoutUnits.Cut(MarginPx(l, basis));

    /// <summary>
    /// Looks for the first flex container the last plan cuts through and unfolds it.
    /// </summary>
    /// <returns>True when the tree changed, so the strip has to be planned again.</returns>
    private bool TryUnfold(FragmentTree tree, ref PlanInput inp, CancellationToken ct)
    {
        if (_flexN == 0 || _ufN >= MaxUnfolds)
        {
            return false;
        }

        PlanRecord plan = _plans[_planN - 1];
        _uCt = ct;
        for (int fi = 0; fi < _flexN; fi++)
        {
            FlexRec f = _flexes[fi];
            if (FlexKnown(f.Frag) || UnderUnfolded(f.Frag))
            {
                continue;
            }

            int r = -1;
            for (int rr = 0; rr < plan.RowCount; rr++)
            {
                // A container in the overflow of a fixed-height box lies below its row's last child and still belongs to the row.
                if (RowHasChildren(rr) && f.Top >= RowFirst(rr) - Eps && (rr == plan.RowCount - 1 || f.Top < SpannerAt(rr).Top - Eps))
                {
                    r = rr;
                    break;
                }
            }

            if (r < 0)
            {
                continue;
            }

            RowRecord row = _rows[plan.RowStart + r];
            double h = row.H;
            if (inp.Balance && !inp.Wrap && !inp.Nested && plan.RowCount == 1 && UnfoldHeight(inp.Box) is double known && !double.IsNaN(known))
            {
                h = known;
            }

            _ufH = h;
            if (!(h >= 1) || h >= 1e29 || row.FkCount == 0)
            {
                continue;
            }

            int j = row.FkStart;
            for (int q = row.FkStart; q < row.FkStart + row.FkCount; q++)
            {
                if (_pYs[q] <= f.Top + Eps)
                {
                    j = q;
                }
                else
                {
                    break;
                }
            }

            double l0 = _pYs[j] + h - _pT[j];
            bool clones = false;
            for (int q = j; q < row.FkStart + row.FkCount; q++)
            {
                clones |= _pT[q] > Eps || _pB[q] > Eps;
            }

            double reachBottom = f.Bottom;
            for (int g = tree.FirstChildOf(f.Frag); g >= 0; g = tree.NextSiblingOf(g))
            {
                if ((FragmentKind)tree.KindOf(g) == FragmentKind.Box && InFlowBox(g))
                {
                    reachBottom = Math.Max(reachBottom, f.Top + tree.BorderBoxOf(g).Bottom);
                }
            }

            if (clones || f.Top >= l0 - Eps || reachBottom <= l0 + Eps)
            {
                continue;
            }

            int bStart = _ufBN;
            // Fragmentainers the container may still use: monolithic content too tall for the last one overflows it instead of being cut.
            _uColsLeft = _maxCols == int.MaxValue ? int.MaxValue : Math.Max(1, _maxCols - (j - row.FkStart));
            _ufTooTall = false;
            int outcome = UnfoldFlex(tree, inp.Frag, in f, l0, h, RowLast(r), out double rootDelta, out int bCount, out double reach);
            if (outcome == 0 && _ufTooTall && inp.Balance && !inp.Wrap && !inp.Nested && plan.RowCount == 1 && !double.IsInfinity(inp.Height) && inp.Height > h + Eps)
            {
                // Balancing chose columns lower than a line in an item, which only the unfolded container makes it see: the columns
                // may be as tall as the container lets them.
                _ufBN = bStart;
                h = _ufH = inp.Height;
                l0 = _pYs[j] + h - _pT[j];
                outcome = UnfoldFlex(tree, inp.Frag, in f, l0, h, RowLast(r), out rootDelta, out bCount, out reach);
            }

            if (outcome == 0)
            {
                _ufBN = bStart;
                AddRec(f.Frag, 0, -1);
                continue;
            }

            inp.StripH += rootDelta;
            if (outcome == 1)
            {
                AddRec(f.Frag, bStart, bCount, reach);
            }
            else
            {
                _ufBN = bStart;
            }

            return true;
        }

        return false;
    }

    // 0: nothing to do; 1: unfolded; 2: the container was pushed to the next fragmentainer, which is a different plan.
    private int UnfoldFlex(FragmentTree tree, int rootFrag, in FlexRec f, double l0, double h, double rowLast, out double rootDelta, out int bCount, out double reach)
    {
        rootDelta = 0;
        reach = 0;
        bCount = 0;
        int fFrag = f.Frag;
        Box fb = _boxes.Make(tree.BoxOf(fFrag));
        ref readonly ComputedValues fv = ref fb.Values;
        if (fv.WritingMode != WritingModeKind.HorizontalTb || AvoidInside(fv.BreakInside))
        {
            return 0;
        }

        // Grid 2 section 13: a grid breaks between its rows like the lines of a wrapping flex row, each item by its own content, and a
        // row grows to hold what a break pushed down.
        bool grid = fb.Context == FormattingContext.Grid;
        // Grid 3, grid lanes: in column lanes each lane stacks its own items down the block axis, so it breaks on its own like a
        // line of a wrapping column flex container; row lanes break between the lanes, like grid rows.
        bool lanes = grid && fv.IsGridLanes && fv.GridLanesAxis != LanesAxis.Row
            && (fv.GridLanesAxis == LanesAxis.Column || !(fv.GridTemplateColumns.IsEmpty && !fv.GridTemplateRows.IsEmpty));
        if (lanes && fv.GridLanesFillReverse)
        {
            return 0;
        }

        if (!grid && fv.FlexWrap != FlexWrapKind.NoWrap && fv.FlexDirection is FlexDirectionKind.Column or FlexDirectionKind.ColumnReverse
            && fv.JustifyContent is AlignKind.Center or AlignKind.SpaceBetween or AlignKind.SpaceAround or AlignKind.SpaceEvenly)
        {
            // Free space shared out among the items depends on the container's size, which the cut changes per fragmentainer; the
            // plain cut matches the browsers here, so it is kept.
            return 0;
        }

        // What a clipping box hides takes no pages (CSS Break 3 section 5.1); moving content down inside one would push it past the clip.
        if (_kind == FragmentationKind.Page && ClippedBetween(tree, fFrag, rootFrag))
        {
            return 0;
        }

        bool painted = !fv.ColumnRules.NeverPaints || !fv.RowRules.NeverPaints;

        for (int p = tree.ParentOf(fFrag), n = 0; p >= 0 && p != rootFrag && n < 100_000; p = tree.ParentOf(p), n++)
        {
            if (tree.KindOf(p) == (byte)FragmentKind.Box && AvoidInside(_boxes.Make(tree.BoxOf(p)).Values.BreakInside))
            {
                return 0;
            }
        }

        Rect fr = tree.BorderBoxOf(fFrag);
        Insets fbd = tree.BorderOf(fFrag), fpd = tree.PaddingOf(fFrag);
        double cw = Math.Max(0, fr.Width - fbd.Horizontal - fpd.Horizontal);
        int n2 = 0;
        for (int g = tree.FirstChildOf(fFrag); g >= 0; g = tree.NextSiblingOf(g))
        {
            if ((FragmentKind)tree.KindOf(g) != FragmentKind.Box || !InFlowBox(g))
            {
                continue;
            }

            if (n2 == _ui.Length)
            {
                Array.Resize(ref _ui, n2 * 2);
            }

            Rect r = tree.BorderBoxOf(g);
            ref readonly ComputedValues iv = ref _boxes.Make(tree.BoxOf(g)).Values;
            _ui[n2++] = new UItem
            {
                Frag = g,
                Top = r.Y,
                Bottom = r.Bottom,
                Left = r.X - MarginPx(iv.MarginLeft, cw),
                Right = r.Right + MarginPx(iv.MarginRight, cw),
                MTop = BlockMargin(iv.MarginTop, cw),
                MBottom = BlockMargin(iv.MarginBottom, cw),
                // The rows of a grid with a set height share it out and do not grow with their content.
                AutoHeight = SizedByContent(_boxes.Make(tree.BoxOf(g))) && (fb.Context != FormattingContext.Grid || fb.Values.Height.Kind == LengthKind.Auto),
            };
        }

        if (n2 == 0)
        {
            return 0;
        }

        bool column = lanes || (!grid && fv.FlexDirection is FlexDirectionKind.Column or FlexDirectionKind.ColumnReverse);
        bool wrap = grid || fv.FlexWrap != FlexWrapKind.NoWrap;
        if (lanes && (painted || !LanesApart(n2) || HasPositionedChild(tree, fFrag) || HasLanesItem(n2)))
        {
            return 0;
        }

        if (grid && !lanes)
        {
            SortItems(n2, false);
            // Rows are told apart by where their items lie, so a grid whose rows cannot be seen that way, or whose breaks are
            // constrained across rows, keeps the plain cut.
            if (painted || RowsOverlap(n2) || AvoidBetween(0, n2, n2) || HasPositionedChild(tree, fFrag))
            {
                return 0;
            }
        }

        if (painted)
        {
            // The gap decorations were resolved against the unsplit container; they follow the items to where the unfolding puts them.
            if (column)
            {
                SnapshotItems(n2);
            }
            else
            {
                SortItems(n2, false);
                if (!ScanRowLines(n2, wrap) || !RowRulesRemappable(tree, fFrag))
                {
                    return 0;
                }
            }
        }

        _uL0 = l0;
        _uH = h;
        _ucN = 0;
        _uReach = 0;
        int savedMax = _maxCols;
        _maxCols = _uColsLeft;
        _monoH = h;
        double fs = f.Top;
        int outcome;
        double grow;
        try
        {
            if (grid && !lanes && !AnyItemGrows(n2, fs))
            {
                return 0;
            }

            outcome = column ? UnfoldColumn(tree, fFrag, n2, wrap, fs, in fr, in fbd, in fpd, fv.Height.Kind == LengthKind.Auto, out grow)
                : UnfoldRow(tree, fFrag, n2, wrap, fs, fv.Height.Kind == LengthKind.Auto, out grow);
        }
        finally
        {
            _maxCols = savedMax;
            _monoH = 0;
        }

        if (outcome == 0)
        {
            return 0;
        }

        if (outcome == 2)
        {
            // The first line does not fit where the container starts: the container moves to the next fragmentainer.
            double d = Limit(fs) - fs;
            Propagate(tree, fFrag, rootFrag, d, 0, out rootDelta);
            return 2;
        }

        if (painted)
        {
            if (column)
            {
                RemapColumnRules(tree, fFrag);
            }
            else
            {
                RemapRowRules(tree, fFrag);
            }
        }

        if (grow > Eps)
        {
            NoteGrowth(fFrag, grow, fbd.Top + fpd.Top, fr.Height - fbd.Bottom - fpd.Bottom);
        }

        Propagate(tree, fFrag, rootFrag, 0, grow, out rootDelta);
        double bottom = fs + fr.Height + grow;
        if (f.Bottom >= rowLast - Eps && !ClippedBetween(tree, fFrag, rootFrag))
        {
            // Nothing follows the container in its row, so what reaches past a fixed height has the fragmentainers to itself.
            bottom = Math.Max(bottom, _uReach);
        }

        reach = bottom;
        for (double b = l0; b < bottom - Eps; b += h)
        {
            if (b > fs + Eps)
            {
                if (_ufBN == _ufB.Length)
                {
                    Array.Resize(ref _ufB, _ufBN * 2);
                }

                _ufB[_ufBN++] = b;
                bCount++;
            }
        }

        return 1;
    }

    // Content a clipping ancestor hides needs no fragmentainers of its own (CSS Break 3 section 5.1: overflow is not part of the flow).
    private bool ClippedBetween(FragmentTree tree, int frag, int rootFrag)
    {
        for (int p = frag, n = 0; p >= 0 && p != rootFrag && n < 100_000; p = tree.ParentOf(p), n++)
        {
            if (tree.KindOf(p) == (byte)FragmentKind.Box && ClipsBlockOverflow(_boxes.Make(tree.BoxOf(p))))
            {
                return true;
            }
        }

        return false;
    }

    // Flexbox section 8.3: an item whose cross size is definite stays at the start of its line unless align-self puts it at the end.
    private bool FollowsLineEnd(int container, int item)
    {
        AlignKind a = _boxes.Make(_t.BoxOf(item)).Values.AlignSelf;
        if (a == AlignKind.Auto)
        {
            a = _boxes.Make(_t.BoxOf(container)).Values.AlignItems;
        }

        return a is AlignKind.FlexEnd or AlignKind.End or AlignKind.SelfEnd or AlignKind.LastBaseline;
    }

    // How far the bottom edge of each fragment moved inside its parent while flex containers were unfolded. Absolutely positioned
    // boxes keep the static position the block layout gave them, so one that follows a moved sibling is moved the same way.
    private double[] _bm = [];
    private bool _bmUsed;

    private void NoteMove(int frag, double d)
    {
        if (Math.Abs(d) <= Eps || frag < 0)
        {
            return;
        }

        if (_bm.Length <= frag)
        {
            Array.Resize(ref _bm, Math.Max(frag + 1, _bm.Length * 2));
        }

        _bm[frag] += d;
        _bmUsed = true;
    }

    private double MovedBottom(int frag) => frag >= 0 && frag < _bm.Length ? _bm[frag] : 0;

    private struct FlexGrowth
    {
        public int Frag;
        public double Grow;
        public double ContentTop;
        public double ContentBottom;
    }

    private FlexGrowth[] _fg = new FlexGrowth[4];
    private int _fgN;

    private void NoteGrowth(int frag, double grow, double contentTop, double contentBottom)
    {
        if (_fgN == _fg.Length)
        {
            Array.Resize(ref _fg, _fgN * 2);
        }

        _fg[_fgN++] = new FlexGrowth { Frag = frag, Grow = grow, ContentTop = contentTop, ContentBottom = contentBottom };
    }

    // The container grew when its items were unfolded, so an absolutely positioned child that was placed against its end follows it:
    // CSS Position 3 section 4 measures insets from the containing block's padding edges, and the static position of a flex child's
    // box follows the container's alignment (Flexbox section 4.1), which puts it at the end or the middle of the new content box.
    // The abs box gets its final rectangle after the plan, so this runs when the fragments are placed.
    private Rect FollowGrowth(int parent, Box ab, Rect r)
    {
        for (int i = 0; i < _fgN; i++)
        {
            if (_fg[i].Frag != parent)
            {
                continue;
            }

            FlexGrowth g = _fg[i];
            // Insets are resolved against the container's rectangle after the plan, which already includes the growth; only a
            // static position was fixed during the flex layout.
            double shift = 0;
            if (ab.Values.Top.Kind == LengthKind.Auto && ab.Values.Bottom.Kind == LengthKind.Auto)
            {
                if (Math.Abs(r.Bottom - g.ContentBottom) <= Eps)
                {
                    shift = g.Grow;
                }
                else if (Math.Abs((r.Y + r.Bottom) - (g.ContentTop + g.ContentBottom)) <= Eps)
                {
                    shift = g.Grow / 2;
                }
            }

            return shift == 0 ? r : new Rect(r.X, r.Y + shift, r.Width, r.Height);
        }

        return r;
    }

    private void SortItems(int n, bool byLeft)
    {
        // Insertion sort keeps tree order for equal keys; the lists are short.
        for (int i = 1; i < n; i++)
        {
            UItem x = _ui[i];
            double key = byLeft ? x.Left : x.Top - x.MTop;
            int j = i - 1;
            while (j >= 0 && (byLeft ? _ui[j].Left : _ui[j].Top - _ui[j].MTop) > key + Eps)
            {
                _ui[j + 1] = _ui[j];
                j--;
            }

            _ui[j + 1] = x;
        }
    }

    private bool ItemBreaksForced(in UItem it, bool before) => (ChainBits(it.Frag, before, out _) & ForcedMask) != 0;

    private struct UOld
    {
        public int Frag;
        public double Left;
        public double Right;
        public double Top;
        public double Bottom;
        public double MTop;
        public double MBottom;
    }

    private UOld[] _uo = new UOld[16];
    private int _uoN;

    private void SnapshotItems(int n)
    {
        if (_uo.Length < n)
        {
            Array.Resize(ref _uo, n * 2);
        }

        _uoN = n;
        for (int i = 0; i < n; i++)
        {
            _uo[i] = new UOld { Frag = _ui[i].Frag, Left = _ui[i].Left, Right = _ui[i].Right, Top = _ui[i].Top - _ui[i].MTop, Bottom = _ui[i].Bottom + _ui[i].MBottom, MTop = _ui[i].MTop, MBottom = _ui[i].MBottom };
        }
    }

    // The decoration of the gap between two items of a column container is recentred on the gap their unfolded positions leave: items
    // that a break moved apart leave a gap the break cuts, which the split drops (Gaps 1 section 3, Break 3 section 5.1). The
    // decorations between the columns run along the break axis and stay.
    private void RemapColumnRules(FragmentTree tree, int fFrag)
    {
        int n = tree.GapRulesOf(fFrag, out int first);
        for (int i = 0; i < n; i++)
        {
            ref GapRuleRecord r = ref tree.GapRuleEdit(first + i);
            if (r.Axis == 0 != r.Turned)
            {
                continue;
            }

            int before = -1, after = -1;
            for (int k = 0; k < _uoN; k++)
            {
                double mid = (_uo[k].Left + _uo[k].Right) / 2;
                if (mid < r.Start - Eps || mid > r.End + Eps)
                {
                    continue;
                }

                if (_uo[k].Bottom <= r.Cross + Eps && (before < 0 || _uo[k].Bottom > _uo[before].Bottom))
                {
                    before = k;
                }

                if (_uo[k].Top >= r.Cross - Eps && (after < 0 || _uo[k].Top < _uo[after].Top))
                {
                    after = k;
                }
            }

            if (before < 0 || after < 0)
            {
                continue;
            }

            Rect rb = tree.BorderBoxOf(_uo[before].Frag), ra = tree.BorderBoxOf(_uo[after].Frag);
            double a = rb.Bottom + _uo[before].MBottom, b = ra.Y - _uo[after].MTop;
            r.Cross = (float)((a + b) / 2);
            r.Size = (float)Math.Max(0, b - a);
        }
    }

    private struct ULine
    {
        public double Old0;
        public double Old1;
        public double New0;
        public double New1;
    }

    private ULine[] _ul = new ULine[16];
    private int _ulN;

    // The flex lines of a row container as the items stand now (margin boxes, box-relative), in line order. False for too many lines.
    private bool ScanRowLines(int n, bool wrap)
    {
        _ulN = 0;
        int i0 = 0;
        while (i0 < n)
        {
            int i1 = GroupLine(i0, n, wrap, out double ly, out double lb);

            if (_ulN == MaxUnfoldLines)
            {
                return false;
            }

            if (_ulN == _ul.Length)
            {
                Array.Resize(ref _ul, _ulN * 2);
            }

            _ul[_ulN++] = new ULine { Old0 = ly, Old1 = lb, New0 = ly, New1 = lb };
            i0 = i1;
        }

        return true;
    }

    private const int MaxUnfoldLines = 4096;

    // The line a segment along the break axis belongs to: the one whose extent, widened by half of the gap on each side, holds it all; -1 when it runs through several.
    private int LineOfSegment(double start, double end)
    {
        for (int k = 0; k < _ulN; k++)
        {
            double before = k == 0 ? double.MaxValue : (_ul[k].Old0 - _ul[k - 1].Old1) / 2;
            double after = k + 1 == _ulN ? double.MaxValue : (_ul[k + 1].Old0 - _ul[k].Old1) / 2;
            if (start >= _ul[k].Old0 - before - Eps && end <= _ul[k].Old1 + after + Eps)
            {
                return k;
            }
        }

        return -1;
    }

    private bool RowRulesRemappable(FragmentTree tree, int fFrag)
    {
        int n = tree.GapRulesOf(fFrag, out int first);
        for (int i = 0; i < n; i++)
        {
            ref readonly GapRuleRecord r = ref tree.GapRuleAt(first + i);
            if (r.Axis == 0 != r.Turned && LineOfSegment(r.Start, r.End) < 0)
            {
                // One decoration through several lines cannot follow lines that move by different amounts.
                return false;
            }
        }

        return true;
    }

    // CSS Gaps 1 section 3 with Break 3 section 5.1: the decorations follow the lines they were laid out against. A segment across the
    // lines moves with its line; the decoration of the gap between two lines is recentred on the gap the unfolded lines now leave, which
    // a break may have cut off (the split then drops it, as for margins).
    private void RemapRowRules(FragmentTree tree, int fFrag)
    {
        int n = tree.GapRulesOf(fFrag, out int first);
        for (int i = 0; i < n; i++)
        {
            ref GapRuleRecord r = ref tree.GapRuleEdit(first + i);
            if (r.Axis == 0 != r.Turned)
            {
                int k = LineOfSegment(r.Start, r.End);
                if (k >= 0)
                {
                    r.Start = (float)(r.Start + _ul[k].New0 - _ul[k].Old0);
                    r.End = (float)(r.End + _ul[k].New1 - _ul[k].Old1);
                }

                continue;
            }

            for (int k = 0; k + 1 < _ulN; k++)
            {
                if (r.Cross >= _ul[k].Old1 - Eps && r.Cross <= _ul[k + 1].Old0 + Eps)
                {
                    double a = _ul[k].New1, b = _ul[k + 1].New0;
                    r.Cross = (float)((a + b) / 2);
                    r.Size = (float)Math.Max(0, b - a);
                    break;
                }
            }
        }
    }

    private int GroupLine(int i0, int n, bool wrap, out double ly, out double lb)
    {
        int i1 = i0 + 1;
        ly = _ui[i0].Top - _ui[i0].MTop;
        lb = _ui[i0].Bottom + _ui[i0].MBottom;
        while (i1 < n)
        {
            double itop = _ui[i1].Top - _ui[i1].MTop;
            if (wrap && itop >= lb - Eps && lb - ly > Eps)
            {
                break;
            }

            ly = Math.Min(ly, itop);
            lb = Math.Max(lb, _ui[i1].Bottom + _ui[i1].MBottom);
            i1++;
        }

        return i1;
    }

    // Whether an item spans grid rows: two items that do not overlap each other then fall in one group of overlapping extents.
    private bool RowsOverlap(int n)
    {
        for (int i0 = 0; i0 < n;)
        {
            int i1 = GroupLine(i0, n, true, out _, out _);
            double lowestTop = double.NegativeInfinity, highestBottom = double.PositiveInfinity;
            for (int k = i0; k < i1; k++)
            {
                lowestTop = Math.Max(lowestTop, _ui[k].Top - _ui[k].MTop);
                highestBottom = Math.Min(highestBottom, _ui[k].Bottom + _ui[k].MBottom);
            }

            if (lowestTop > highestBottom + Eps)
            {
                return true;
            }

            i0 = i1;
        }

        return false;
    }

    private bool HasPositionedChild(FragmentTree tree, int frag)
    {
        for (int g = tree.FirstChildOf(frag); g >= 0; g = tree.NextSiblingOf(g))
        {
            if ((FragmentKind)tree.KindOf(g) == FragmentKind.Box && IsAbsolute(_boxes.Make(tree.BoxOf(g))))
            {
                return true;
            }
        }

        return false;
    }

    // Whether some item has content a break pushes down (and none has content too tall to move), so that its row has to grow.
    private bool AnyItemGrows(int n, double fs)
    {
        bool grows = false;
        for (int k = 0; k < n; k++)
        {
            ItemCuts(ref _ui[k], fs + _ui[k].Top);
            if (_ui[k].Over)
            {
                _ufTooTall = true;
                grows = false;
                break;
            }

            grows |= _ui[k].CutCount > 0;
        }

        _ucN = 0;
        return grows;
    }

    private bool AvoidBetween(int lo, int mid, int hi)
    {
        for (int k = lo; k < mid; k++)
        {
            if ((ChainBits(_ui[k].Frag, false, out _) & AvoidMask) != 0)
            {
                return true;
            }
        }

        for (int k = mid; k < hi; k++)
        {
            if ((ChainBits(_ui[k].Frag, true, out _) & AvoidMask) != 0)
            {
                return true;
            }
        }

        return false;
    }

    private int UnfoldRow(FragmentTree tree, int fFrag, int n, bool wrap, double fs, bool autoHeight, out double grow)
    {
        grow = 0;
        SortItems(n, false);
        double s = 0;
        double prevEnd = double.NaN, prevLb = 0;
        bool changed = false;
        // In a grid, cuts that fall where the fragmentainers end anyway move nothing and leave the container to the plain cut.
        bool grid = _boxes.Make(tree.BoxOf(fFrag)).Context == FormattingContext.Grid;
        _uOpened = false;
        int i0 = 0;
        int lineNo = 0;
        int prevLo = 0, prevHi = 0;
        while (i0 < n)
        {
            int i1 = i0 + 1;
            double ly = _ui[i0].Top - _ui[i0].MTop, lb = _ui[i0].Bottom + _ui[i0].MBottom;
            while (i1 < n)
            {
                double itop = _ui[i1].Top - _ui[i1].MTop;
                if (wrap && itop >= lb - Eps && lb - ly > Eps)
                {
                    break;
                }

                ly = Math.Min(ly, itop);
                lb = Math.Max(lb, _ui[i1].Bottom + _ui[i1].MBottom);
                i1++;
            }

            double lh = lb - ly;
            double lyS = fs + ly + s;
            if (lineNo > 0)
            {
                double bd = NextBoundary(prevEnd);
                bool forced = false;
                for (int k = prevLo; k < prevHi && !forced; k++)
                {
                    forced = ItemBreaksForced(in _ui[k], false);
                }

                for (int k = i0; k < i1 && !forced; k++)
                {
                    forced = ItemBreaksForced(in _ui[k], true);
                }

                if (forced && prevEnd < bd - Eps)
                {
                    // A forced break between lines puts the next line at the top of the next fragmentainer.
                    s += bd - lyS;
                    changed = true;
                }
                else if (!forced && prevEnd <= bd + Eps && lyS > bd + Eps && lyS - bd < ly - prevLb - Eps)
                {
                    // The gap between lines is cut off by a break (the space at a break is truncated).
                    s += bd - lyS;
                    changed = true;
                }

                lyS = fs + ly + s;
            }

            if (i1 < n)
            {
                // Break 3 section 3.1: a break between two lines is avoided when an item after it asks for no break before, or one before it
                // for none after. When the next line would start at a fragmentainer boundary, this line starts the fragmentainer instead,
                // unless it already does (an unavoidable break is taken).
                int i2 = GroupLine(i1, n, wrap, out double nly, out _);
                double limit = Limit(lyS);
                bool atTopNow = lyS - (limit - _uH) <= Eps;
                if (!atTopNow && lyS + lh <= limit + Eps && lyS + lh + (nly - lb) >= limit - Eps && AvoidBetween(i0, i1, i2))
                {
                    s += limit - lyS;
                    lyS = fs + ly + s;
                    changed = true;
                }
            }

            int mark = _ucN;
            for (int attempt = 0; ; attempt++)
            {
                _ucN = mark;
                int over = 0;
                bool alone = true;
                for (int k = i0; k < i1; k++)
                {
                    _ui[k].Push = 0;
                    ItemCuts(ref _ui[k], fs + _ui[k].Top + s);
                    over += _ui[k].Over ? 1 : 0;
                    alone &= !_ui[k].Over || _ui[k].Monolithic;
                }

                double refY = lineNo == 0 ? fs : lyS;
                bool atTop = refY - (Limit(refY) - _uH) <= Eps;
                if (over == 0 || atTop)
                {
                    break;
                }

                if ((over == i1 - i0 || !alone) && attempt == 0)
                {
                    // Nothing in the line can start here, so the line (the container, for the first one) moves whole.
                    if (lineNo == 0)
                    {
                        return 2;
                    }

                    s += Limit(lyS) - lyS;
                    lyS = fs + ly + s;
                    changed = true;
                    continue;
                }

                // Flexbox 1 section 12: the items of a row line are parallel flows, so a monolithic one that cannot start here moves
                // down alone.
                _ucN = mark;
                for (int k = i0; k < i1; k++)
                {
                    double yi = fs + _ui[k].Top + s;
                    _ui[k].Push = _ui[k].Over && yi - (Limit(yi) - _uH) > Eps ? Limit(yi) - yi : 0;
                    ItemCuts(ref _ui[k], yi + _ui[k].Push);
                }

                break;
            }

            double lineEnd = lyS + lh;
            double baseEnd = lineEnd;
            double pushedEnd = lineEnd;
            // First pass: cuts and heights; the line's end follows from the tallest item.
            for (int k = i0; k < i1; k++)
            {
                double yi = fs + _ui[k].Top + s + _ui[k].Push;
                changed |= _ui[k].Push > Eps;
                double cs = ApplyCuts(_ui[k].Frag, default, yi, _ui[k].CutStart, _ui[k].CutCount);
                if (_ui[k].CutCount > 0 && (!grid || _uOpened))
                {
                    changed = true;
                }

                double hn = _ui[k].Bottom - _ui[k].Top;
                if (_ui[k].AutoHeight && cs != 0)
                {
                    // A stretched item is taller than its content; only content that now reaches past it makes it taller.
                    hn = _ui[k].ContentEnd > 0 ? Math.Max(hn, _ui[k].ContentEnd + cs) : hn + cs;
                }

                _ui[k].Bottom = _ui[k].Top + hn;
                lineEnd = Math.Max(lineEnd, yi + hn + _ui[k].MBottom);
                if (_ui[k].Push > Eps)
                {
                    pushedEnd = Math.Max(pushedEnd, yi + hn + _ui[k].MBottom);
                }
            }

            double delta = lineEnd - baseEnd;
            for (int k = i0; k < i1; k++)
            {
                Rect r = tree.BorderBoxOf(_ui[k].Frag);
                double origBottom = r.Bottom + _ui[k].MBottom;
                // An item aligned to the line's end stays where alignment put it when only another item's move made the line taller.
                bool flush = _ui[k].Push <= Eps && Math.Abs(origBottom - lb) <= Eps
                    && (_ui[k].AutoHeight || (FollowsLineEnd(fFrag, _ui[k].Frag) && lineEnd > pushedEnd + Eps));
                double newY = _ui[k].Top + s + _ui[k].Push;
                double newH = _ui[k].Bottom - _ui[k].Top;
                if (flush)
                {
                    if (_ui[k].AutoHeight)
                    {
                        newH = lineEnd - _ui[k].MBottom - (fs + newY);
                    }
                    else
                    {
                        newY = lineEnd - _ui[k].MBottom - newH - fs;
                    }
                }

                if (Math.Abs(newY - r.Y) > Eps || Math.Abs(newH - r.Height) > Eps)
                {
                    tree.SetBorderBox(new Fragment(tree, _ui[k].Frag), new Rect(r.X, newY, r.Width, Math.Max(0, newH)));
                    changed = true;
                }
            }

            if (lineNo < _ul.Length)
            {
                _ul[lineNo].New0 = ly + s;
                _ul[lineNo].New1 = lineEnd - fs;
            }

            s += delta;
            if (Math.Abs(delta) > Eps)
            {
                changed = true;
            }

            _uReach = Math.Max(_uReach, lineEnd);
            prevEnd = lineEnd;
            prevLb = lb;
            prevLo = i0;
            prevHi = i1;
            i0 = i1;
            lineNo++;
        }

        if (!changed)
        {
            return 0;
        }

        grow = autoHeight ? s : 0;
        return 1;
    }

    private int UnfoldColumn(FragmentTree tree, int fFrag, int n, bool wrap, double fs, in Rect fr, in Insets fbd, in Insets fpd, bool autoHeight, out double grow)
    {
        grow = 0;
        if (wrap)
        {
            SortItems(n, true);
        }
        else
        {
            SortItems(n, false);
        }

        bool changed = false;
        double newEnd = double.NegativeInfinity, oldEnd = double.NegativeInfinity;
        int i0 = 0;
        while (i0 < n)
        {
            int i1 = n;
            if (wrap)
            {
                double right = _ui[i0].Right;
                i1 = i0 + 1;
                while (i1 < n && _ui[i1].Left < right - Eps)
                {
                    right = Math.Max(right, _ui[i1].Right);
                    i1++;
                }
            }

            int cnt = i1 - i0;
            if (_utrack.Length < cnt)
            {
                Array.Resize(ref _utrack, cnt * 2);
            }

            // The track's items in block order.
            for (int k = 0; k < cnt; k++)
            {
                _utrack[k] = k + i0;
            }

            for (int a = 1; a < cnt; a++)
            {
                int x = _utrack[a];
                int b = a - 1;
                while (b >= 0 && _ui[_utrack[b]].Top - _ui[_utrack[b]].MTop > _ui[x].Top - _ui[x].MTop + Eps)
                {
                    _utrack[b + 1] = _utrack[b];
                    b--;
                }

                _utrack[b + 1] = x;
            }

            var frags = new int[cnt];
            for (int k = 0; k < cnt; k++)
            {
                frags[k] = _ui[_utrack[k]].Frag;
            }

            _subCollect = true;
            try
            {
                CollectCore(tree, fFrag, 0, _kind, false, frags, true, _uCt);
            }
            finally
            {
                _subCollect = false;
            }

            Finish();
            if (RowHasChildren(0))
            {
                double rs = RowFirst(0), re = Math.Max(rs, RowLast(0));
                double y0 = fs + rs;
                double avail0 = Limit(y0) - y0;
                _sz[0] = Math.Max(1, avail0);
                _sz[1] = Math.Max(1, _uH);
                ClearRecord();
                SliceResult sr = Slice(0, CandidateCount, rs, re, _sz, int.MaxValue, true);
                int cs0 = _ucN;
                for (int j = 0; j + 1 < sr.Count; j++)
                {
                    PushCut(_fkYe[j], _fkYs[j + 1], LeadingMargin(i0, i1, _fkYs[j + 1]));
                }

                ClearRecord();
                double cs = ApplyCuts(fFrag, frags, fs, cs0, _ucN - cs0);
                if (_ucN > cs0)
                {
                    changed = true;
                }

                newEnd = Math.Max(newEnd, fs + re + cs);
                oldEnd = Math.Max(oldEnd, fs + re);
                _uReach = Math.Max(_uReach, fs + re + cs);
            }

            i0 = i1;
        }

        if (!changed)
        {
            return 0;
        }

        if (autoHeight)
        {
            // The container ends where its last track ends, which is higher than before when a gap was cut off at a break.
            grow = newEnd - oldEnd;
        }

        return 1;
    }

    private bool HasLanesItem(int n)
    {
        for (int i = 0; i < n; i++)
        {
            if (_boxes.Make(_t.BoxOf(_ui[i].Frag)).Values.IsGridLanes)
            {
                return true;
            }
        }

        return false;
    }

    // An item spanning lanes lies beside items of several of them, which no lane's own list can express.
    private bool LanesApart(int n)
    {
        SortItems(n, true);
        for (int i = 1; i < n; i++)
        {
            if (_ui[i].Left < _ui[i - 1].Right - Eps && Math.Abs(_ui[i].Left - _ui[i - 1].Left) > Eps)
            {
                return false;
            }
        }

        return true;
    }

    private double LeadingMargin(int i0, int i1, double top)
    {
        for (int k = i0; k < i1; k++)
        {
            if (Math.Abs(_ui[k].Top - top) <= Eps)
            {
                return Math.Max(0, _ui[k].MTop);
            }
        }

        return 0;
    }

    private void PushCut(double ye, double ys, double margin = 0)
    {
        if (_ucN == _ucYe.Length)
        {
            Array.Resize(ref _ucYe, _ucN * 2);
            Array.Resize(ref _ucYs, _ucN * 2);
            Array.Resize(ref _ucM, _ucN * 2);
        }

        _ucM[_ucN] = margin;

        _ucYe[_ucN] = ye;
        _ucYs[_ucN] = ys;
        _ucN++;
    }

    // The cuts of one item (or one column track) as the next fragmentainer's first content: sub-slice of the item's own content.
    private void ItemCuts(ref UItem it, double yi)
    {
        it.CutStart = _ucN;
        it.CutCount = 0;
        it.Over = false;
        it.ContentEnd = 0;
        double lim = Limit(yi);
        double avail0 = lim - yi;
        double hgt = it.Bottom - it.Top;
        Box b = _boxes.Make(_t.BoxOf(it.Frag));
        bool flow = false;
        for (int g = _t.FirstChildOf(it.Frag); g >= 0; g = _t.NextSiblingOf(g))
        {
            if ((FragmentKind)_t.KindOf(g) == FragmentKind.Line || InFlowBox(g))
            {
                flow = true;
                break;
            }
        }

        it.Monolithic = IsMono(it.Frag, b) || b.Values.HasSizeContainment;
        if (it.Monolithic || AvoidInside(b.Values.BreakInside))
        {
            // Unbreakable: it moves whole to the next fragmentainer when it would fit there.
            it.Over = hgt > avail0 + Eps && hgt <= _uH + Eps;
            return;
        }

        if (!flow)
        {
            return; // an empty box is cut anywhere without anything moving
        }

        _subCollect = true;
        try
        {
            CollectCore(_t, it.Frag, 0, _kind, false, default, true, _uCt);
        }
        finally
        {
            _subCollect = false;
        }

        Finish();
        if (!RowHasChildren(0))
        {
            return;
        }

        double rs = RowFirst(0), re = Math.Max(rs, RowLast(0));
        Insets ib = _t.BorderOf(it.Frag), ip = _t.PaddingOf(it.Frag);
        it.ContentEnd = re + ib.Bottom + ip.Bottom;
        _sz[0] = Math.Max(1, avail0 - rs);
        _sz[1] = Math.Max(1, _uH);
        ClearRecord();
        SliceResult sr = Slice(0, CandidateCount, rs, re, _sz, int.MaxValue, true);
        for (int j = 0; j + 1 < sr.Count; j++)
        {
            PushCut(_fkYe[j], _fkYs[j + 1]);
        }

        it.CutCount = _ucN - it.CutStart;
        it.Over = sr.Overflow;
        ClearRecord();
    }

    // Moves the content after each cut down to where the next fragmentainer begins. The cut offsets are local to the item (or to the
    // container, for a track); anchor is the strip offset of that origin. Returns how much the end of the content moved.
    private double ApplyCuts(int parent, ReadOnlySpan<int> only, double anchor, int start, int count)
    {
        double cs = 0;
        for (int j = 0; j < count; j++)
        {
            double ye = _ucYe[start + j], ys = _ucYs[start + j];
            double pe = anchor + ye + cs, ps = anchor + ys + cs;
            double bd = NextBoundary(pe);

            // A flex item whose margin box starts past the boundary keeps its margin: only the space before it is cut off.
            double m = _ucM[start + j];
            if (m > 0 && ps - m >= bd - Eps)
            {
                ys -= m;
                ps -= m;
            }

            double d = bd - ps;
            if (Math.Abs(d) > Eps)
            {
                _uOpened = true;
                cs += OpenGap(parent, only, ye + cs, ys + cs, d);
            }
        }

        return cs;
    }

    private struct GapFrame
    {
        public int Node;
        public int Next;
        public int OnlyAt;
        public double Ye;
        public double Ys;
        public double Level;
    }

    private GapFrame[] _gf = new GapFrame[16];

    // Everything of the parent's content (or of the listed children) that starts at or below ys moves down by d; boxes the gap cuts
    // through are searched in turn. A box with a fixed height does not grow by the gap: its content moves down inside it and may
    // overflow, and what follows the box stays where it was. Returns how far the end of the parent's content moved.
    private double OpenGap(int parent, ReadOnlySpan<int> only, double ye, double ys, double d)
    {
        int sp = 0;
        _gf[sp++] = new GapFrame { Node = parent, Next = only.Length > 0 ? only[0] : _t.FirstChildOf(parent), OnlyAt = 0, Ye = ye, Ys = ys, Level = d };
        while (true)
        {
            ref GapFrame f = ref _gf[sp - 1];
            if (f.Next < 0)
            {
                double bottom = f.Level;
                int node = f.Node;
                if (sp > 1 || only.Length == 0)
                {
                    ShiftGapRules(node, f.Ye, f.Ys, bottom);
                }

                sp--;
                if (sp == 0)
                {
                    return bottom;
                }

                // node was a box the gap cuts through: it grows by what its content moved, unless its height is fixed.
                Rect r = _t.BorderBoxOf(node);
                double grow = _gapForceGrow || SizedByContent(_boxes.Make(_t.BoxOf(node))) ? bottom : 0;
                if (Math.Abs(grow) > Eps)
                {
                    NoteMove(node, grow);
                    _t.SetBorderBox(new Fragment(_t, node), new Rect(r.X, r.Y, r.Width, Math.Max(0, r.Height + grow)));
                    Rect ov = _t.OverflowOf(node);
                    if (ov.Bottom >= r.Height - Eps)
                    {
                        _t.SetScrollableOverflow(new Fragment(_t, node), new Rect(ov.X, ov.Y, ov.Width, Math.Max(0, ov.Height + grow)));
                    }
                }

                _gf[sp - 1].Level = grow;
                continue;
            }

            int c = f.Next;
            if (only.Length > 0 && sp == 1)
            {
                f.OnlyAt++;
                f.Next = f.OnlyAt < only.Length ? only[f.OnlyAt] : -1;
            }
            else
            {
                f.Next = _t.NextSiblingOf(c);
            }

            Rect cr = _t.BorderBoxOf(c);
            if (cr.Y >= f.Ys - Eps || (cr.Height <= Eps && cr.Y >= f.Ye - Eps))
            {
                if (Math.Abs(f.Level) > Eps)
                {
                    NoteMove(c, f.Level);
                    _t.SetBorderBox(new Fragment(_t, c), new Rect(cr.X, cr.Y + f.Level, cr.Width, cr.Height));
                }

                continue;
            }

            if (cr.Bottom <= f.Ye + Eps || (FragmentKind)_t.KindOf(c) != FragmentKind.Box)
            {
                continue;
            }

            if (sp == _gf.Length)
            {
                Array.Resize(ref _gf, sp * 2);
            }

            f = ref _gf[sp - 1];
            _gf[sp++] = new GapFrame { Node = c, Next = _t.FirstChildOf(c), Ye = f.Ye - cr.Y, Ys = f.Ys - cr.Y, Level = d };
        }
    }

    // CSS Gaps 1 section 3: the decorations of a container follow its content when a break moves it, here the container that lies
    // inside what was moved. What starts at ys or below moves by d; a gap the cut at ye..ys runs through is recentred on what is left.
    private void ShiftGapRules(int frag, double ye, double ys, double d)
    {
        int n = _t.GapRulesOf(frag, out int first);
        if (n == 0 || Math.Abs(d) <= Eps)
        {
            return;
        }

        for (int i = 0; i < n; i++)
        {
            ref GapRuleRecord r = ref _t.GapRuleEdit(first + i);
            if (r.Axis == 0 != r.Turned)
            {
                if (r.End >= ys - Eps)
                {
                    r.Start = (float)(r.Start >= ys - Eps ? r.Start + d : r.Start);
                    r.End = (float)(r.End + d);
                }

                continue;
            }

            double g0 = r.Cross - (r.Size / 2), g1 = r.Cross + (r.Size / 2);
            if (g0 >= ys - Eps)
            {
                r.Cross = (float)(r.Cross + d);
            }
            else if (g1 > ye + Eps)
            {
                double end = Math.Max(g0, g1 + d);
                r.Cross = (float)((g0 + end) / 2);
                r.Size = (float)(end - g0);
            }
        }
    }

    // A box moved or grown: what follows it in the flow moves with it, and each auto-height ancestor grows by the same amount, up
    // to the children of the fragmented container, whose later siblings move and whose strip grows (rootDelta).
    private void Propagate(FragmentTree tree, int n, int rootFrag, double shift, double grow, out double rootDelta)
    {
        rootDelta = 0;
        Rect r = tree.BorderBoxOf(n);
        double oldBottom = r.Bottom;
        if (Math.Abs(shift) > Eps || Math.Abs(grow) > Eps)
        {
            NoteMove(n, shift + grow);
            tree.SetBorderBox(new Fragment(tree, n), new Rect(r.X, r.Y + shift, r.Width, Math.Max(0, r.Height + grow)));
        }

        double d = shift + grow;
        int cur = n;
        for (int guard = 0; Math.Abs(d) > Eps && guard < 100_000; guard++)
        {
            // In block flow everything that follows moves, a negative margin may put it above the old bottom; boxes beside each other
            // (flex, grid, table rows) only move when they lie below.
            int par = tree.ParentOf(cur);
            bool blockFlow = par >= 0 && (FragmentKind)tree.KindOf(par) == FragmentKind.Box
                && _boxes.Make(tree.BoxOf(par)).Context is FormattingContext.Block or FormattingContext.FlowRoot;
            for (int s = tree.NextSiblingOf(cur); s >= 0; s = tree.NextSiblingOf(s))
            {
                Rect sr = tree.BorderBoxOf(s);
                if ((blockFlow || sr.Y >= oldBottom - Eps) && !IsOutOfFlowFragment(s))
                {
                    NoteMove(s, d);
                    tree.SetBorderBox(new Fragment(tree, s), new Rect(sr.X, sr.Y + d, sr.Width, sr.Height));
                }
            }

            int p = tree.ParentOf(cur);
            if (p < 0 || p == rootFrag)
            {
                rootDelta = d;
                return;
            }

            if ((FragmentKind)tree.KindOf(p) != FragmentKind.Box || _boxes.Make(tree.BoxOf(p)).Values.Height.Kind != LengthKind.Auto)
            {
                return;
            }

            Rect pr = tree.BorderBoxOf(p);
            oldBottom = pr.Bottom;
            NoteMove(p, d);
            tree.SetBorderBox(new Fragment(tree, p), new Rect(pr.X, pr.Y, pr.Width, Math.Max(0, pr.Height + d)));
            cur = p;
        }
    }

    private bool IsOutOfFlowFragment(int s) =>
        (FragmentKind)_t.KindOf(s) == FragmentKind.Box && (_boxes.Make(_t.BoxOf(s)).Flags & BoxTraits.OutOfFlow) != 0;

    // Whether a box grows with what a break pushes down inside it. flex-basis: content sizes a column item by its content whatever
    // its height says (Flexbox 1 section 7.2.3).
    private static bool SizedByContent(Box b) =>
        b.Values.Height.Kind == LengthKind.Auto
        || (b.Values.FlexBasisContent && !b.Parent.IsNull && b.Parent.Context == FormattingContext.Flex
            && b.Parent.Values.FlexDirection is FlexDirectionKind.Column or FlexDirectionKind.ColumnReverse);
}
