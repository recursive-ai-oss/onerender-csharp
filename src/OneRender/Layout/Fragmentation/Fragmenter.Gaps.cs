using OneRender.Style;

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
        int n = plan.Columns;
        for (int r = 0; r < rows; r++)
        {
            n = Math.Max(n, _mcCols[r]);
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
                    s.Reset();
                    for (int r = r0; r <= r1; r++)
                    {
                        bool left = g < _mcCols[r], right = g + 1 < _mcCols[r];
                        double crossS = r > r0 ? _mcTop[r] - _mcBottom[r - 1] : 0;
                        double crossE = r < r1 ? _mcTop[r + 1] - _mcBottom[r] : 0;
                        double ruleS = r > r0 ? other.ValueWidthOf(_mcOrd[r - 1], totalRowGaps) : 0;
                        double ruleE = r < r1 ? other.ValueWidthOf(_mcOrd[r], totalRowGaps) : 0;
                        s.Add(_mcTop[r], _mcBottom[r], r > r0, r < r1, crossS, crossE, ruleS, ruleE);
                        s.Visible[s.N - 1] = vis switch
                        {
                            RuleVisibilityKind.All => true,
                            RuleVisibilityKind.Around => left || right,
                            _ => left && right,
                        };
                    }

                    double cx = McGapLeft(in plan, g) + (gapW / 2);
                    s.Emit(tree, 0, plan.Rtl ? n - 2 - g : g, n - 1, cx, brk, in ins, false, 0);
                }

                r0 = r1 + 1;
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
            // The column gaps that abut this row gap, left to right.
            for (int k = 0; k < n - 1; k++)
            {
                int g = plan.Rtl ? n - 2 - k : k;
                bool exists = g + 1 < _mcCols[r] || g + 1 < _mcCols[r + 1];
                if (!exists && v.ColumnRuleVisibility != RuleVisibilityKind.All)
                {
                    continue;
                }

                double j0 = McGapLeft(in plan, g);
                double colRule = other.ValueWidthOf(g, n - 1);
                s.Add(at, j0, hadJ, true, prevW, gapW, colRule, colRule);
                at = j0 + gapW;
                prevW = gapW;
                hadJ = true;
            }

            s.Add(at, contentR, hadJ, false, prevW, 0, other.ValueWidthOf(0, n - 1), 0);
            double cross = (_mcBottom[r] + _mcTop[r + 1]) / 2;
            s.Emit(tree, 1, _mcOrd[r], totalRowGaps, cross, brk, in ins, false, 0);
        }
    }

    // The left edge of the gap after column g in flow order.
    private static double McGapLeft(in PlanRecord plan, int g) => plan.Rtl
        ? plan.ContentLeft + plan.ContentW - plan.ColW - ((g + 1) * plan.Stride) + plan.ColW
        : plan.ContentLeft + (g * plan.Stride) + plan.ColW;
}
