using OneRender.Style;

namespace OneRender.Layout;

public sealed partial class BlockLayoutEngine
{
    private static int CompactTracks(GridAxis ax, ref int[] live, ref int[] ord)
    {
        int n = ax.Count;
        if (live.Length < n + 1)
        {
            live = new int[Math.Max(n + 1, live.Length * 2)];
            ord = new int[live.Length];
        }

        int c = 0;
        for (int t = 0; t < n; t++)
        {
            ord[t] = c;
            if (!ax.Collapsed[t])
            {
                live[c++] = t;
            }
        }

        ord[n] = c;
        return c;
    }

    /// <summary>
    /// CSS Gaps 1 §3.1: the gap decoration segments of a grid container. A gap segment lies between two crossing gaps (every crossing
    /// gap is a junction), it is discontiguous where an item spans the gap, and the break and visibility values decide how segments join
    /// and which paint.
    /// </summary>
    private void RecordGridGaps(GridLevel L)
    {
        for (int k = 0; k < L.CtxCount; k++)
        {
            ref GCtx cx = ref L.Ctx[k];
            if (cx.LaneAxis >= 0 || (k > 0 && cx.Frag < 0))
            {
                continue;
            }

            ref readonly ComputedValues v = ref _boxes.Make(cx.Box).Values;
            bool colPaint = !v.ColumnRules.NeverPaints, rowPaint = !v.RowRules.NeverPaints;
            if (!colPaint && !rowPaint)
            {
                continue;
            }

            _out.BeginGapRules(cx.Frag);
            for (int pass = 0; pass < 2; pass++)
            {
                // The overlap order: the decorations painted later are on top (§3.5), and the painter draws records in order.
                int axis = (pass == 0) == v.RuleColumnOverRow ? 1 : 0;
                if (axis == 0 ? colPaint : rowPaint)
                {
                    GridGapsOfAxis(L, k, in v, axis, colPaint, rowPaint);
                }
            }

            _out.EndGapRules();
        }
    }

    private readonly GridAxis _gapViewA = new(), _gapViewB = new();

    // A subgrid's tracks are a slice of the tracks of the grid that owns them (Grid 2 §9); the view re-bases them on the subgrid's content box.
    private static GridAxis GapAxisView(GridLevel L, int k, int axis, GridAxis view, out double org)
    {
        ref GCtx cx = ref L.Ctx[k];
        bool sub = axis == 0 ? cx.Sub0 : cx.Sub1;
        if (!sub)
        {
            org = 0;
            return L.AxisOf(k, axis);
        }

        GridAxis own = L.AxisOf(axis == 0 ? cx.Owner0 : cx.Owner1, axis);
        int off = axis == 0 ? cx.Off0 : cx.Off1, count = axis == 0 ? cx.Span0 : cx.Span1;
        count = Math.Clamp(count, 0, Math.Max(0, own.Count - off));
        view.Ensure(count + 1);
        if (view.Start.Length < count + 1)
        {
            view.Start = new double[count + 1];
            view.End = new double[count + 1];
        }

        view.Count = count;
        for (int i = 0; i < count; i++)
        {
            view.Start[i] = own.Start[off + i];
            view.End[i] = own.End[off + i];
            view.Collapsed[i] = own.Collapsed[off + i];
        }

        org = axis == 0 ? cx.Org0 : cx.Org1;
        return view;
    }

    private void GridGapsOfAxis(GridLevel L, int k, in ComputedValues v, int axis, bool colPaint, bool rowPaint)
    {
        ref GCtx cx = ref L.Ctx[k];
        GapJoiner s = _gaps;
        GridAxis ax = GapAxisView(L, k, axis, _gapViewA, out double orgA), bx = GapAxisView(L, k, 1 - axis, _gapViewB, out double orgB);
        int la = CompactTracks(ax, ref s.Live, ref s.Ord);
        int lb = CompactTracks(bx, ref s.LiveB, ref s.OrdB);
        if (la < 2 || lb < 1)
        {
            return;
        }

        long cells = (long)la * lb;
        if (cells > (1 << 22))
        {
            GridDiagnostic("gap decorations skipped: the grid has too many cells");
            return;
        }

        byte[] occ = EnsureBytes(ref s.Occ, cells);
        byte[] spanGap = EnsureBytes(ref s.SpanGap, cells);
        byte[] block = EnsureBytes(ref s.Block, cells);
        long work = 0;
        for (int ii = 0; ii < L.ItemCount; ii++)
        {
            ref GItem it = ref L.Item[ii];
            if (it.Ctx != k || it.Frag < 0)
            {
                continue;
            }

            // A subgrid's view of the tracks starts at its own first track, so its items sit at their own positions, not the owner's.
            int p0 = cx.Sub0 ? it.Pos0 : it.O0, p1 = cx.Sub1 ? it.Pos1 : it.O1;
            int oa = axis == 0 ? p0 : p1, sa = axis == 0 ? it.Span0 : it.Span1;
            int ob = axis == 0 ? p1 : p0, sb = axis == 0 ? it.Span1 : it.Span0;
            int a0 = s.Ord[Math.Clamp(oa, 0, ax.Count)], a1 = s.Ord[Math.Clamp(oa + Math.Max(sa, 1), 0, ax.Count)];
            int b0 = s.OrdB[Math.Clamp(ob, 0, bx.Count)], b1 = s.OrdB[Math.Clamp(ob + Math.Max(sb, 1), 0, bx.Count)];
            if (a1 <= a0 || b1 <= b0)
            {
                continue;
            }

            work += (long)(a1 - a0) * (b1 - b0);
            if (work > GapWorkBudget)
            {
                GridDiagnostic("gap decorations skipped: the items cover too many cells");
                return;
            }

            for (int a = a0; a < a1; a++)
            {
                for (int b = b0; b < b1; b++)
                {
                    occ[(a * lb) + b] = 1;
                    // The item crosses the gap after track a, and the crossing gap after track b.
                    if (a + 1 < a1)
                    {
                        spanGap[(a * lb) + b] = 1;
                    }

                    if (b + 1 < b1)
                    {
                        block[(a * lb) + b] = 1;
                    }
                }
            }
        }

        GapRuleSet mine = axis == 0 ? v.ColumnRules : v.RowRules;
        GapRuleSet other = axis == 0 ? v.RowRules : v.ColumnRules;
        RuleVisibilityKind crossVis = axis == 0 ? v.RowRuleVisibility : v.ColumnRuleVisibility;
        bool crossJoinsThrough = (axis == 0 ? v.RowRuleBreak : v.ColumnRuleBreak) == RuleBreakKind.None;
        RuleBreakKind brk = axis == 0 ? v.ColumnRuleBreak : v.RowRuleBreak;
        RuleVisibilityKind vis = axis == 0 ? v.ColumnRuleVisibility : v.RowRuleVisibility;
        RuleInsets ins = axis == 0 ? v.ColumnRuleInsets : v.RowRuleInsets;
        double cw = double.IsFinite(cx.CW) ? cx.CW : 0;
        bool rtl = cx.Rtl;
        double offX = cx.PadL, offY = cx.PadT;
        int crossGaps = lb - 1;
        for (int g = 0; g < la - 1; g++)
        {
            s.Reset();
            for (int tb = 0; tb < lb; tb++)
            {
                int tt = s.LiveB[tb];
                double p0 = bx.Start[tt] - orgB, p1 = bx.End[tt] - orgB;
                double crossS = tb > 0 ? p0 - bx.End[s.LiveB[tb - 1]] : 0;
                double crossE = tb < lb - 1 ? bx.Start[s.LiveB[tb + 1]] - p1 : 0;
                double ruleS = tb > 0 ? other.ValueWidthOf(tb - 1, crossGaps) : 0;
                double ruleE = tb < lb - 1 ? other.ValueWidthOf(tb, crossGaps) : 0;
                double along = axis == 0 ? offY : (rtl ? 0 : offX);
                // An endpoint is a junction endpoint when a painted segment of the crossing gap touches it on either side (§3.3).
                bool startJ = tb > 0 && (CrossSegmentPaints(occ, block, lb, g, tb - 1, crossVis, crossJoinsThrough) || CrossSegmentPaints(occ, block, lb, g + 1, tb - 1, crossVis, crossJoinsThrough));
                bool endJ = tb < lb - 1 && (CrossSegmentPaints(occ, block, lb, g, tb, crossVis, crossJoinsThrough) || CrossSegmentPaints(occ, block, lb, g + 1, tb, crossVis, crossJoinsThrough));
                s.Add(p0 + along, p1 + along, startJ, endJ, crossS, crossE, ruleS, ruleE);
                int sk = s.N - 1;
                s.Discontiguous[sk] = spanGap[(g * lb) + tb] != 0;
                bool left = occ[(g * lb) + tb] != 0, right = occ[((g + 1) * lb) + tb] != 0;
                s.Visible[sk] = vis switch
                {
                    RuleVisibilityKind.Around => left || right,
                    RuleVisibilityKind.Between => left && right,
                    _ => true,
                };
                s.FlankedAfter[sk] = tb < lb - 1 && block[(g * lb) + tb] != 0 && block[((g + 1) * lb) + tb] != 0;
            }

            int ta = s.Live[g], tn = s.Live[g + 1];
            double center = ((ax.End[ta] + ax.Start[tn]) / 2) - orgA;
            // A subgrid's items are placed mirrored when the grid that owns its tracks is right-to-left, whatever its own direction.
            bool mirrorX = cx.Sub0 ? L.Ctx[cx.Owner0].Rtl : rtl;
            // The value list follows the subgrid's own direction, which runs against the owner's tracks when the two differ.
            int idx = axis == 0 && mirrorX != rtl ? la - 2 - g : g;
            double cross = axis == 0 ? offX + (mirrorX ? cw - center : center) : offY + center;
            bool flip = axis == 1 && rtl;
            _gaps.Emit(_out, axis, idx, la - 1, cross, brk, in ins, flip, offX + cw, ax.Start[tn] - ax.End[ta]);
        }
    }

    // Whether the segment of the crossing gap h that lies beside track t of this axis paints: it is hidden by an item spanning the
    // crossing gap there (unless the crossing gaps join through) or by its visibility value.
    private static bool CrossSegmentPaints(byte[] occ, byte[] block, int lb, int t, int h, RuleVisibilityKind vis, bool joinsThrough)
    {
        if (!joinsThrough && block[(t * lb) + h] != 0)
        {
            return false;
        }

        bool a = occ[(t * lb) + h] != 0, b = occ[(t * lb) + h + 1] != 0;
        return vis switch
        {
            RuleVisibilityKind.Around => a || b,
            RuleVisibilityKind.Between => a && b,
            _ => true,
        };
    }
}
