using OneRender.Style;

namespace OneRender.Layout;

public sealed partial class BlockLayoutEngine
{
    private double[] _flexJ = new double[32];

    /// <summary>
    /// CSS Gaps 1 §3.1 for a flex container: each gap between two items of a flex line is a gap of its own, as tall as the line; each gap
    /// between lines runs the full main size and is cut where the gaps of the lines on either side abut it. Values go to the gaps in
    /// flow order across all lines (§4.6).
    /// </summary>
    private void RecordFlexGaps(int top, int fi)
    {
        ref FlexFrame fx = ref _fx[fi];
        if (fx.Trial || fx.LineCount == 0)
        {
            return;
        }

        ref readonly ComputedValues v = ref _boxes.Make(fx.BoxIdx).Values;
        bool colPaint = !v.ColumnRules.NeverPaints, rowPaint = !v.RowRules.NeverPaints;
        if (!colPaint && !rowPaint)
        {
            return;
        }

        ref Frame t = ref _frames[top];
        _out.BeginGapRules(t.Frag);
        for (int pass = 0; pass < 2; pass++)
        {
            int axis = (pass == 0) == v.RuleColumnOverRow ? 1 : 0;
            if (axis == 0 ? colPaint : rowPaint)
            {
                FlexGapsOfAxis(ref fx, in t, in v, axis, colPaint, rowPaint);
            }
        }

        _out.EndGapRules();
    }

    private void FlexGapsOfAxis(ref FlexFrame fx, in Frame t, in ComputedValues v, int axis, bool colPaint, bool rowPaint)
    {
        GapJoiner s = _gaps;
        bool row = fx.Row;
        // Rules between the items of a line are the row rules of a column-direction container and the column rules of a row one.
        int withinAxis = row ? 0 : 1;
        bool within = axis == withinAxis;
        GapRuleSet mine = axis == 0 ? v.ColumnRules : v.RowRules;
        GapRuleSet other = axis == 0 ? v.RowRules : v.ColumnRules;
        RuleInsets ins = axis == 0 ? v.ColumnRuleInsets : v.RowRuleInsets;
        RuleBreakKind brk = (axis == 0 ? v.ColumnRuleBreak : v.RowRuleBreak) == RuleBreakKind.Intersection ? RuleBreakKind.Intersection : RuleBreakKind.None;
        int lines = fx.LineCount;
        double offX = t.ContentLeft, offY = t.ContentTop;
        int lineGaps = lines - 1;
        if (within)
        {
            int total = 0;
            for (int l = 0; l < lines; l++)
            {
                total += Math.Max(0, _lines[fx.LineStart + l].Count - 1);
            }

            int seq = 0;
            for (int l = 0; l < lines; l++)
            {
                ref FlexLine line = ref _lines[fx.LineStart + l];
                double c0 = fx.CrossRev ? fx.CrossSize - (line.CrossPos + line.Cross) : line.CrossPos;
                double c1 = c0 + line.Cross;
                double crossS = 0, crossE = 0, ruleS = 0, ruleE = 0;
                if (l > 0)
                {
                    ref FlexLine p = ref _lines[fx.LineStart + l - 1];
                    crossS = line.CrossPos - (p.CrossPos + p.Cross);
                    ruleS = other.ValueWidthOf(l - 1, lineGaps);
                }

                if (l < lines - 1)
                {
                    ref FlexLine nx = ref _lines[fx.LineStart + l + 1];
                    crossE = nx.CrossPos - (line.CrossPos + line.Cross);
                    ruleE = other.ValueWidthOf(l, lineGaps);
                }

                if (fx.CrossRev)
                {
                    (crossS, crossE) = (crossE, crossS);
                    (ruleS, ruleE) = (ruleE, ruleS);
                }

                for (int k = line.First; k < line.First + line.Count - 1; k++)
                {
                    ref FlexItem a = ref _items[k];
                    ref FlexItem b = ref _items[k + 1];
                    double g0 = a.PosMain + a.Target + a.PBMain + a.MS + a.ME;
                    double g1 = b.PosMain;
                    double mid = (g0 + g1) / 2;
                    double physMid = fx.MainRev ? fx.MainSize - mid : mid;
                    s.Reset();
                    double along = axis == 0 ? offY : offX;
                    s.Add(c0 + along, c1 + along, l > 0, l < lines - 1, crossS, crossE, ruleS, ruleE);
                    double cross = axis == 0 ? offX + physMid : offY + physMid;
                    _gaps.Emit(_out, axis, seq++, total, cross, brk, in ins, false, 0, g1 - g0);
                }
            }

            return;
        }

        // Between lines.
        for (int l = 0; l < lineGaps; l++)
        {
            ref FlexLine a = ref _lines[fx.LineStart + l];
            ref FlexLine b = ref _lines[fx.LineStart + l + 1];
            double g0 = a.CrossPos + a.Cross, g1 = b.CrossPos;
            double mid = (g0 + g1) / 2;
            double physMid = fx.CrossRev ? fx.CrossSize - mid : mid;
            // The along-gap intervals where the gaps of the two lines abut this gap, in physical main coordinates, merged.
            int n = 0;
            for (int side = 0; side < 2; side++)
            {
                ref FlexLine ln = ref (side == 0 ? ref a : ref b);
                for (int k = ln.First; k < ln.First + ln.Count - 1; k++)
                {
                    ref FlexItem x = ref _items[k];
                    ref FlexItem y = ref _items[k + 1];
                    double m0 = x.PosMain + x.Target + x.PBMain + x.MS + x.ME, m1 = y.PosMain;
                    if (fx.MainRev)
                    {
                        (m0, m1) = (fx.MainSize - m1, fx.MainSize - m0);
                    }

                    if (n + 2 > _flexJ.Length)
                    {
                        Array.Resize(ref _flexJ, _flexJ.Length * 2);
                    }

                    _flexJ[n++] = m0;
                    _flexJ[n++] = m1;
                }
            }

            // Sort the pairs by start (insertion sort: lines are short) and merge.
            int pairs = n / 2;
            for (int i = 1; i < pairs; i++)
            {
                double k0 = _flexJ[2 * i], k1 = _flexJ[(2 * i) + 1];
                int j = i - 1;
                while (j >= 0 && _flexJ[2 * j] > k0)
                {
                    _flexJ[2 * (j + 1)] = _flexJ[2 * j];
                    _flexJ[(2 * (j + 1)) + 1] = _flexJ[(2 * j) + 1];
                    j--;
                }

                _flexJ[2 * (j + 1)] = k0;
                _flexJ[(2 * (j + 1)) + 1] = k1;
            }

            s.Reset();
            double along = axis == 0 ? offY : offX;
            double at = 0, prevW = 0;
            bool hadJ = false;
            double ruleW = other.ValueWidthOf(0, 1);
            int idx = 0;
            while (idx < pairs)
            {
                double j0 = _flexJ[2 * idx], j1 = _flexJ[(2 * idx) + 1];
                idx++;
                while (idx < pairs && _flexJ[2 * idx] <= j1 + 1e-6)
                {
                    j1 = Math.Max(j1, _flexJ[(2 * idx) + 1]);
                    idx++;
                }

                // The crossing gap's rule is the column rule value of the gap that abuts here; the first value is used for the width.
                s.Add(at + along, j0 + along, hadJ, true, prevW, j1 - j0, ruleW, ruleW);
                at = j1;
                prevW = j1 - j0;
                hadJ = true;
            }

            s.Add(at + along, fx.MainSize + along, hadJ, false, prevW, 0, ruleW, 0);
            double cross = axis == 1 ? offY + physMid : offX + physMid;
            // The segments are in page coordinates, so with a reversed main axis the start side of the insets is the far end.
            RuleInsets lineIns = fx.MainRev ? new RuleInsets(ins.CapEnd, ins.CapStart, ins.JunctionEnd, ins.JunctionStart) : ins;
            _gaps.Emit(_out, axis, l, lineGaps, cross, brk, in lineIns, false, 0, g1 - g0, true);
        }
    }
}
