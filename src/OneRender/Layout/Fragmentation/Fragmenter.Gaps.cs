using OneRender.Style;
using OneRender.Tree;

namespace OneRender.Layout;

internal sealed partial class Fragmenter
{
    private readonly GapJoiner _joiner = new();
    private double[] _mcTop = new double[16];
    private double[] _mcBottom = new double[16];
    private int[] _mcCols = new int[16];
    private int[] _mcGroup = new int[16];
    private int[] _mcOrd = new int[16];

    /// <summary>
    /// CSS Gaps 1 §3 for a multi-column container: the column gaps run through every row of columns of a run (a <c>column-span: all</c>
    /// box ends a run) and the row gaps lie between the rows of columns that <c>column-wrap</c> makes. Values are assigned in flow order.
    /// </summary>
    private void RecordMulticolGaps(FragmentTree tree, in PlanRecord plan, int root)
    {
        ref readonly ComputedValues v = ref _boxes.Make(tree.BoxOf(root)).Values;
        bool colPaint = !v.ColumnRules.NeverPaints, rowPaint = !v.RowRules.NeverPaints;
        if ((!colPaint && !rowPaint) || plan.Columns < 1)
        {
            return;
        }

        // Rows of columns: consecutive columns at the same top belong to one row; a spanner starts a new run.
        int rows = 0, group = 0;
        double lastTop = double.NaN;
        bool inRun = false;
        for (int c = tree.FirstChildOf(root); c >= 0; c = tree.NextSiblingOf(c))
        {
            if ((FragmentKind)tree.KindOf(c) != FragmentKind.Column)
            {
                if (inRun)
                {
                    group++;
                }

                inRun = false;
                lastTop = double.NaN;
                continue;
            }

            Rect r = tree.BorderBoxOf(c);
            if (double.IsNaN(lastTop) || Math.Abs(r.Y - lastTop) > 0.01)
            {
                if (rows == _mcTop.Length)
                {
                    int n = rows * 2;
                    Array.Resize(ref _mcTop, n);
                    Array.Resize(ref _mcBottom, n);
                    Array.Resize(ref _mcCols, n);
                    Array.Resize(ref _mcGroup, n);
                    Array.Resize(ref _mcOrd, n);
                }

                _mcTop[rows] = r.Y;
                _mcBottom[rows] = r.Bottom;
                _mcCols[rows] = 0;
                _mcGroup[rows] = group;
                rows++;
                lastTop = r.Y;
            }

            _mcCols[rows - 1]++;
            _mcBottom[rows - 1] = Math.Max(_mcBottom[rows - 1], r.Bottom);
            inRun = true;
        }

        if (rows == 0)
        {
            return;
        }

        // Multi-column 1 §4: a column rule's endpoints lie at the opposing content edges of the container, so the columns of the last
        // run reach the container's content bottom when it is taller than they are (a balanced container with a set height).
        int lastChild = tree.LastChildOf(root);
        if (!(plan.Wrap && !plan.Nested) && !(plan.Nested && plan.ContentRows < plan.SubRows) && lastChild >= 0 && (FragmentKind)tree.KindOf(lastChild) == FragmentKind.Column)
        {
            double contentBottom = tree.BorderBoxOf(root).Height - tree.BorderOf(root).Bottom - tree.PaddingOf(root).Bottom;
            if (contentBottom > _mcBottom[rows - 1])
            {
                _mcBottom[rows - 1] = contentBottom;
            }
        }

        if (plan.Nested && plan.ContentRows < plan.SubRows && lastChild >= 0 && (FragmentKind)tree.KindOf(lastChild) == FragmentKind.Column)
        {
            // Cut by the outer columns into sub-rows, the rules of the last row that holds content reach the end of that sub-row (and not
            // the later empty ones): the container's content box continues through the sub-row.
            double rowSize = plan.ContentRows <= 1 ? plan.FirstH : plan.RestH;
            double contentBottom = tree.BorderBoxOf(root).Height - tree.BorderOf(root).Bottom - tree.PaddingOf(root).Bottom;
            double reach = Math.Min(_mcTop[rows - 1] + rowSize, contentBottom);
            if (rowSize > 0 && reach > _mcBottom[rows - 1])
            {
                _mcBottom[rows - 1] = reach;
            }
        }

        // The number of the row gap after each row, counted over the whole container.
        int ord = 0;
        for (int r = 0; r < rows; r++)
        {
            _mcOrd[r] = ord;
            if (r + 1 < rows && _mcGroup[r] == _mcGroup[r + 1])
            {
                ord++;
            }
        }

        tree.BeginGapRules(root);
        for (int pass = 0; pass < 2; pass++)
        {
            int axis = (pass == 0) == v.RuleColumnOverRow ? 1 : 0;
            if (axis == 0 ? colPaint : rowPaint)
            {
                McGapsOfAxis(tree, in plan, in v, axis, rows, ord, colPaint, rowPaint);
            }
        }

        tree.EndGapRules();
    }

    private void McGapsOfAxis(FragmentTree tree, in PlanRecord plan, in ComputedValues v, int axis, int rows, int totalRowGaps, bool colPaint, bool rowPaint)
    {
        GapJoiner s = _joiner;
        // Overflow columns (an out-of-flow box that makes more fragmentainers than the count) carry rules between them too.
        int n = plan.Wrap && plan.PerRow > 0 ? plan.PerRow : plan.Columns;
        if (plan.SpanCount > 0 && plan.Stride > 0)
        {
            // The plan counts the columns of every run together; a run has the columns the count (or else what it holds) gives it.
            n = v.ColumnCount > 0 ? Math.Max(1, (int)Math.Round((plan.ContentW + (plan.Stride - plan.ColW)) / plan.Stride)) : 1;
        }

        for (int r = 0; r < rows; r++)
        {
            n = Math.Max(n, _mcCols[r]);
        }

        if (axis == 0 && v.ColumnRuleVisibility == RuleVisibilityKind.All && v.ColumnCount > 0 && plan.Stride > 0)
        {
            // Visibility all paints the gaps of columns with no content too.
            n = Math.Max(n, (int)Math.Round((plan.ContentW + (plan.Stride - plan.ColW)) / plan.Stride));
        }

        double colW = plan.ColW;
        double gapW = Math.Max(0, plan.Stride - colW);
        RuleInsets ins = axis == 0 ? v.ColumnRuleInsets : v.RowRuleInsets;
        RuleBreakKind brk = axis == 0 ? v.ColumnRuleBreak : v.RowRuleBreak;
        // Multicol: normal is intersection for column rules and none for row rules (§3.2).
        brk = brk == RuleBreakKind.Normal ? (axis == 0 ? RuleBreakKind.Intersection : RuleBreakKind.None) : brk;
        RuleVisibilityKind vis = axis == 0 ? v.ColumnRuleVisibility : v.RowRuleVisibility;
        vis = vis == RuleVisibilityKind.Normal ? (axis == 0 ? RuleVisibilityKind.Between : RuleVisibilityKind.All) : vis;
        GapRuleSet other = axis == 0 ? v.RowRules : v.ColumnRules;
        double contentR = plan.ContentLeft + plan.ContentW;

        int nUsed = plan.SpanCount > 0 && plan.Stride > 0 && v.ColumnCount > 0 ? Math.Max(1, (int)Math.Round((plan.ContentW + gapW) / plan.Stride)) : n;
        int gStart = brk == RuleBreakKind.None && plan.SpanCount > 0 ? 0 : nUsed < n ? nUsed - 1 : n;
        if (axis == 0)
        {
            int r0 = 0;
            while (r0 < rows)
            {
                int r1 = r0;
                while (r1 + 1 < rows && _mcGroup[r1 + 1] == _mcGroup[r0])
                {
                    r1++;
                }

                for (int g = 0; g < n - 1; g++)
                {
                    if (g >= gStart)
                    {
                        // Beyond the width's own columns no spanner reaches, and with rule-break none none interrupts: those gaps run through
                        // the spanners between the runs.
                        continue;
                    }

                    s.Reset();
                    for (int r = r0; r <= r1; r++)
                    {
                        bool left = g < _mcCols[r], right = g + 1 < _mcCols[r];
                        double crossS = r > r0 ? _mcTop[r] - _mcBottom[r - 1] : 0;
                        double crossE = r < r1 ? _mcTop[r + 1] - _mcBottom[r] : 0;
                        double ruleS = r > r0 ? other.ValueWidthOf(_mcOrd[r - 1], totalRowGaps) : 0;
                        double ruleE = r < r1 ? other.ValueWidthOf(_mcOrd[r], totalRowGaps) : 0;
                        // CSS Gaps 1 §3.3: an end of the gap is a junction only where a painted segment of the row gap touches it.
                        bool joinS = r > r0 && McRowTouches(in v, r - 1, g, n), joinE = r < r1 && McRowTouches(in v, r, g, n);
                        s.Add(_mcTop[r], _mcBottom[r], joinS, joinE, crossS, crossE, ruleS, ruleE);
                        s.Visible[s.N - 1] = vis switch
                        {
                            RuleVisibilityKind.All => true,
                            RuleVisibilityKind.Around => left || right,
                            _ => left && right,
                        };
                    }

                    double cx = McGapLeft(in plan, g) + (gapW / 2);
                    s.Emit(tree, 0, g, n - 1, cx, brk, in ins, false, 0, gapW);
                }

                r0 = r1 + 1;
            }

            for (int g = gStart; g < n - 1; g++)
            {
                s.Reset();
                for (int r = 0; r < rows; r++)
                {
                    bool left = g < _mcCols[r], right = g + 1 < _mcCols[r];
                    s.Add(_mcTop[r], _mcBottom[r], r > 0, r + 1 < rows, 0, 0, 0, 0);
                    s.Visible[s.N - 1] = vis switch
                    {
                        RuleVisibilityKind.All => true,
                        RuleVisibilityKind.Around => left || right,
                        _ => left && right,
                    };
                    if (r + 1 < rows && _mcGroup[r + 1] != _mcGroup[r])
                    {
                        // The span between two runs is crossed by the gap, as nothing there reaches this far.
                        s.Add(_mcBottom[r], _mcTop[r + 1], true, true, 0, 0, 0, 0);
                        bool before = s.Visible[s.N - 2];
                        bool after = r + 1 < rows && g < _mcCols[r + 1] + 1 && (vis == RuleVisibilityKind.All || (vis == RuleVisibilityKind.Around ? g < _mcCols[r + 1] || g + 1 < _mcCols[r + 1] : g + 1 < _mcCols[r + 1]));
                        s.Visible[s.N - 1] = vis == RuleVisibilityKind.All || (vis == RuleVisibilityKind.Around ? before || after : before && after);
                    }
                }

                double cx = McGapLeft(in plan, g) + (gapW / 2);
                s.Emit(tree, 0, g, n - 1, cx, brk, in ins, false, 0, gapW);
            }

            return;
        }

        for (int r = 0; r < rows - 1; r++)
        {
            if (_mcGroup[r] != _mcGroup[r + 1])
            {
                continue;
            }

            s.Reset();
            double at = plan.ContentLeft, prevW = 0;
            bool hadJ = false;
            int segCol = 0;
            // The column gaps that abut this row gap, in flow order; right-to-left rows are laid out from their start, as if left-to-right,
            // and mirrored when emitted, so that start and end insets fall on the right sides.
            for (int k = 0; k < n - 1; k++)
            {
                int g = k;
                bool exists = g + 1 < _mcCols[r] || g + 1 < _mcCols[r + 1];
                if (!exists && v.ColumnRuleVisibility != RuleVisibilityKind.All)
                {
                    continue;
                }

                double j0 = plan.ContentLeft + (g * plan.Stride) + plan.ColW;
                double colRule = other.ValueWidthOf(g, n - 1);
                s.Add(at, j0, hadJ, true, prevW, gapW, colRule, colRule);
                s.Visible[s.N - 1] = McRowSegmentVisible(vis, r, segCol);
                segCol = k + 1;
                at = j0 + gapW;
                prevW = gapW;
                hadJ = true;
            }

            s.Add(at, contentR, hadJ, false, prevW, 0, other.ValueWidthOf(0, n - 1), 0);
            s.Visible[s.N - 1] = McRowSegmentVisible(vis, r, segCol);
            double cross = (_mcBottom[r] + _mcTop[r + 1]) / 2;
            s.Emit(tree, 1, _mcOrd[r], totalRowGaps, cross, brk, in ins, plan.Rtl, (2 * plan.ContentLeft) + plan.ContentW, _mcTop[r + 1] - _mcBottom[r], true);
        }
    }

    // Whether a painted segment of the row gap after row r touches the column gap after flow column g.
    private bool McRowTouches(in ComputedValues v, int r, int g, int n)
    {
        if (v.RowRules.NeverPaints)
        {
            return false;
        }

        RuleVisibilityKind rv = v.RowRuleVisibility == RuleVisibilityKind.Normal ? RuleVisibilityKind.All : v.RowRuleVisibility;
        return McRowSegmentVisible(rv, r, g) || McRowSegmentVisible(rv, r, Math.Min(g + 1, n - 1));
    }

    // CSS Gaps 1 §3.4: a row gap segment beside the column with flow index `flow` is painted by `all` always, by `around` when the column holds content
    // in the row above or below, and by `between` when it does in both.
    private bool McRowSegmentVisible(RuleVisibilityKind vis, int r, int flow)
    {
        if (vis == RuleVisibilityKind.All)
        {
            return true;
        }

        bool above = flow < _mcCols[r], below = flow < _mcCols[r + 1];
        return vis == RuleVisibilityKind.Around ? above || below : above && below;
    }

    // The left edge of the gap after column g in flow order.
    private static double McGapLeft(in PlanRecord plan, int g) => plan.Rtl
        ? plan.ContentLeft + plan.ContentW - plan.ColW - ((g + 1) * plan.Stride) + plan.ColW
        : plan.ContentLeft + (g * plan.Stride) + plan.ColW;

    // Percentage insets resolve against a gap that a break cuts off; they count as none here.
    private static double FixedInset(RuleInset i) => i.OverlapJoin || i.Percent != 0 ? 0 : i.Px;

    private GapRuleRecord[] _gapSplit = new GapRuleRecord[16];
    private const int MaxLostGaps = 64;
    private double[] _gapLost = new double[16];

    private double[] _gapReach = new double[16];

    // Content that cannot be cut (CSS Break 3 §4.1) runs past the end of the piece it starts in, and the rules beside it run with
    // it: the furthest such end for each piece of the container, in the container's own coordinates.
    private void NoteGapReach(int firstChild, int pbase, int count, int kS, double cTop, in AFrame p)
    {
        if (_gapReach.Length < count)
        {
            _gapReach = new double[Math.Max(count, _gapReach.Length * 2)];
        }

        Array.Clear(_gapReach, 0, count);
        for (int ch = firstChild; ch >= 0; ch = _t.NextSiblingOf(ch))
        {
            if ((FragmentKind)_t.KindOf(ch) != FragmentKind.Box)
            {
                continue;
            }

            Box b = _boxes.Make(_t.BoxOf(ch));
            if ((b.Flags & BoxTraits.OutOfFlow) != 0 || !IsMono(ch, b))
            {
                continue;
            }

            Rect r = _t.BorderBoxOf(ch);
            int lo = 0, hi = count - 1;
            while (lo < hi)
            {
                int mid = (lo + hi + 1) / 2;
                if (YsV(kS + mid, in p) - TV(kS + mid, in p) + _pcTop[_pieces[pbase + mid]] - cTop <= r.Y + 1e-3)
                {
                    lo = mid;
                }
                else
                {
                    hi = mid - 1;
                }
            }

            _gapReach[lo] = Math.Max(_gapReach[lo], r.Bottom);
        }
    }

    /// <summary>
    /// CSS Gaps 1 §3 with CSS Break 3: the decorations of a grid or flex container were resolved on the unsplit box; each piece keeps the
    /// part that lies in its fragmentainer. A segment is cut where the break falls (no rule crosses a break), and a gap decoration across
    /// the other axis stays with the piece that holds its center line. Gap numbers are kept, so a gap lost to a break still uses up its value.
    /// </summary>
    private void SplitGapRules(int c, int firstChild, int pbase, int count, int kS, int kE, double cTop, double cBot, in AFrame p)
    {
        int n = _t.GapRulesOf(c, out int first);
        if (n == 0 || count < 2)
        {
            return;
        }

        if (_gapSplit.Length < n)
        {
            _gapSplit = new GapRuleRecord[Math.Max(n, _gapSplit.Length * 2)];
        }

        for (int i = 0; i < n; i++)
        {
            _gapSplit[i] = _t.GapRuleAt(first + i);
        }

        ref readonly ComputedValues gv = ref _boxes.Make(_t.BoxOf(c)).Values;
        double fullEnd = cBot - cTop - _t.BorderOf(_pieces[pbase + count - 1]).Bottom - _t.PaddingOf(_pieces[pbase + count - 1]).Bottom;
        bool flex = gv.Display.Inside == InnerDisplay.Flex && !gv.Height.IsAuto;
        bool column = gv.FlexDirection is FlexDirectionKind.Column or FlexDirectionKind.ColumnReverse;
        double used = 0;
        NoteGapReach(firstChild, pbase, count, kS, cTop, in p);
        double drawn = 0; // how far the earlier pieces' rules already run beside content that overflowed them
        for (int j = 0; j < count; j++)
        {
            int k = kS + j;
            int piece = _pieces[pbase + j];
            // The box-relative position that is the top of the piece: what a break trims off the top of a fragmentainer is not in it.
            double lo = j == 0 ? 0 : YsV(k, in p) - TV(k, in p) + _pcTop[piece] - cTop;
            double hi = k == kE ? double.MaxValue : lo + _t.BorderBoxOf(piece).Height + _gridCut[j];
            double reach = k == kE ? hi : Math.Max(hi, _gapReach[j]);
            // A flex container with a definite height measures its segments along the break axis in the block sizes the fragments consumed, not in where their
            // items sit: a break that trims a gap moves the items up, and a monolithic item that overflows its fragmentainer makes that
            // fragment longer, yet the segments run on from where the previous fragment's size ended (Break 3 §5.1).
            double loF = lo, hiF = hi;
            if (flex)
            {
                double h = Math.Max(_t.BorderBoxOf(piece).Height, k == kE ? 0 : reach - lo);
                loF = used;
                hiF = k == kE ? double.MaxValue : used + h;
                used += h;
            }

            // Where the next piece's content starts: a gap that reaches it is followed by the break, even when the piece is padded
            // to the end of its fragmentainer.
            double nextLo = double.MaxValue;
            if (j + 1 < count)
            {
                nextLo = YsV(k + 1, in p) - TV(k + 1, in p) + _pcTop[_pieces[pbase + j + 1]] - cTop;
            }

            // The gaps across the break axis that this piece loses to a break. A segment that ended at one of them (an intersection
            // with a gap that no longer exists here) runs on to the break instead (Gaps 1 §3.3: no gap, no intersection).
            bool last = j == count - 1;
            int lost = 0;
            for (int i = 0; i < n && gv.Display.Inside == InnerDisplay.Grid; i++)
            {
                GapRuleRecord q = _gapSplit[i];
                if (q.Axis == 0 != q.Turned)
                {
                    continue;
                }

                double g0 = q.Cross - (q.Size / 2), g1 = q.Cross + (q.Size / 2);
                if (((j > 0 && g0 < lo + 1e-3) || (!last && (g1 > hi - 1e-3 || g1 > nextLo - 1e-3))) && g1 > lo - 1e-3 && g0 < hi + 1e-3)
                {
                    if (lost >= MaxLostGaps)
                    {
                        break; // bounded so that matching stays linear for hostile gap counts
                    }

                    if (lost + 2 > _gapLost.Length)
                    {
                        Array.Resize(ref _gapLost, _gapLost.Length * 2);
                    }

                    _gapLost[lost++] = g0;
                    _gapLost[lost++] = g1;
                }
            }

            _t.BeginGapRules(piece);
            for (int i = 0; i < n; i++)
            {
                GapRuleRecord r = _gapSplit[i];
                bool alongY = r.Axis == 0 != r.Turned;
                if (alongY)
                {
                    // Only a segment that runs to the end of the content (a rule between the lines of a column flex container) follows the consumed sizes.
                    bool full = flex && column && r.End >= fullEnd - 1e-3;
                    double loA = full ? loF : lo, hiA = full ? hiF : reach;
                    double sS = r.Start, sE = r.End;
                    bool metS = false, metE = false;
                    RuleInsets jins = r.Axis == 0 ? gv.ColumnRuleInsets : gv.RowRuleInsets;
                    for (int q = 0; q < lost; q += 2)
                    {
                        if (Math.Abs(sE + FixedInset(jins.JunctionEnd) - _gapLost[q]) < 1e-3)
                        {
                            sE = Math.Min(_gapLost[q + 1], hiA);
                            metE = true;
                        }

                        if (Math.Abs(sS - FixedInset(jins.JunctionStart) - _gapLost[q + 1]) < 1e-3)
                        {
                            sS = Math.Max(_gapLost[q], loA);
                            metS = true;
                        }
                    }

                    double a = Math.Max(sS, full ? loA : Math.Max(loA, drawn)), b = Math.Min(sE, hiA);
                    if (!(b > a))
                    {
                        continue;
                    }

                    // A cut is an end of the segment in its fragmentainer, so the cap insets apply there (Gaps 1 §3.3).
                    RuleInsets ins = r.Axis == 0 ? gv.ColumnRuleInsets : gv.RowRuleInsets;
                    double capS = a > sS || metS ? FixedInset(ins.CapStart) : 0, capE = b < sE || metE ? FixedInset(ins.CapEnd) : 0;
                    r.Start = (float)(a - loA + capS);
                    r.End = (float)(b - loA - capE);
                    if (!(r.End > r.Start))
                    {
                        continue;
                    }
                }
                else
                {
                    // A gap cut by a break, or against one, has no decoration (Break 3 §5.1: gaps truncate like margins).
                    double g0 = r.Cross - (r.Size / 2), g1 = r.Cross + (r.Size / 2);
                    if ((j > 0 && g0 < lo + 1e-3) || (!last && (g1 > hi - 1e-3 || g1 > nextLo - 1e-3)) || (j == 0 && g0 < -1e-3))
                    {
                        continue;
                    }

                    r.Cross = (float)(r.Cross - lo);
                }

                _t.AddGapRule(in r);
            }

            _t.EndGapRules();
            drawn = Math.Max(drawn, reach > hi ? reach : 0);
        }
    }
}
