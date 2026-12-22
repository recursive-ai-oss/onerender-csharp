using OneRender.Style;

namespace OneRender.Layout;

public sealed partial class BlockLayoutEngine
{
    private double[] _lnLo = new double[16];
    private double[] _lnHi = new double[16];
    private byte[] _lnKind = new byte[16];
    private int[] _lnOrder = new int[16];
    private int[] _lnLast = new int[16];
    private int[] _lnTrackStart = new int[16];
    private int[] _lnTrackItems = new int[16];
    private double[] _lnGLo = new double[16];
    private double[] _lnGHi = new double[16];
    private int[] _lnGTrack = new int[16];
    private double[] _lnPts = new double[16];
    private double _lnRangeLo;
    private double _lnShift;
    private bool _lnReverse;
    private double _lnFlipBase;
    private bool _lnMirror;
    private double _lnMirrorBasis;

    private static void GrowD(ref double[] a, int n)
    {
        if (a.Length < n)
        {
            Array.Resize(ref a, Math.Max(n, a.Length * 2));
        }
    }

    /// <summary>
    /// CSS Gaps 1 §3.1 for a grid lanes container. In the stacking axis every gutter between two items of a track is a gap of its own, so
    /// a decoration covers one track's width and the value list restarts in each track; the gutters stay where they were before
    /// self-alignment. A grid-axis gap runs the whole stacking range; the stacking gutters beside it are its junctions, and an item
    /// that spans it interrupts it, with the stacking gap's distance of room on either side.
    /// </summary>
    private void RecordLanesGaps(GridLevel L, int first, int n, int tracks, int ga, double stackGap, double shift, bool reverse, double flipBase, double alongEnd)
    {
        _lnShift = shift;
        _lnFlipBase = flipBase;
        {
            ref GCtx c0 = ref L.Ctx[0];
            _lnMirror = ga == 0 && c0.Rtl;
            _lnMirrorBasis = c0.CW;
            if (_lnMirror && _boxes.Make(c0.Box).Values.GridLanesTrackReverse)
            {
                GridAxis ax0 = L.AxisOf(0, ga);
                _lnMirrorBasis = Math.Max(_lnMirrorBasis, ax0.Count == 0 ? 0 : ax0.End[ax0.Count - 1]);
            }
        }
        _lnReverse = reverse != (ga == 1 && L.Ctx[0].Rtl);
        ref GCtx cx = ref L.Ctx[0];
        ref readonly ComputedValues v = ref _boxes.Make(cx.Box).Values;
        bool colPaint = !v.ColumnRules.NeverPaints, rowPaint = !v.RowRules.NeverPaints;
        if ((!colPaint && !rowPaint) || tracks <= 0)
        {
            return;
        }

        // Pass 1: the stacking gutters, in order of position, per track.
        if (_lnOrder.Length < n)
        {
            _lnOrder = new int[Math.Max(n, _lnOrder.Length * 2)];
        }

        for (int i = 0; i < n; i++)
        {
            _lnOrder[i] = i;
        }

        GItem[] items = L.Item;
        Array.Sort(_lnOrder, 0, n, Comparer<int>.Create((a, b) =>
        {
            int c = items[first + a].SPos.CompareTo(items[first + b].SPos);
            return c != 0 ? c : a.CompareTo(b);
        }));
        if (_lnLast.Length < tracks)
        {
            _lnLast = new int[Math.Max(tracks, _lnLast.Length * 2)];
            _lnTrackStart = new int[_lnLast.Length + 1];
        }

        Array.Fill(_lnLast, -1, 0, tracks);
        int gCount = 0;
        long budget = 4_000_000;
        for (int k = 0; k < n && budget > 0; k++)
        {
            ref GItem it = ref items[first + _lnOrder[k]];
            int s = Math.Max(0, ga == 0 ? it.O0 : it.O1), sp = Math.Max(1, ga == 0 ? it.Span0 : it.Span1);
            int e = Math.Min(tracks, s + sp);
            budget -= Math.Max(1, e - s);
            for (int t = s; t < e; t++)
            {
                if (_lnLast[t] >= 0)
                {
                    GrowD(ref _lnGLo, gCount + 1);
                    GrowD(ref _lnGHi, gCount + 1);
                    if (_lnGTrack.Length < gCount + 1)
                    {
                        Array.Resize(ref _lnGTrack, Math.Max(gCount + 1, _lnGTrack.Length * 2));
                    }

                    double lo = it.SPos - stackGap + shift, hi = it.SPos + shift;
                    // An inline stacking axis starts at the right under rtl, as fill-reverse does in ltr; both together cancel.
                    if (reverse != (ga == 1 && cx.Rtl))
                    {
                        (lo, hi) = (flipBase - hi, flipBase - lo);
                    }

                    _lnGLo[gCount] = lo;
                    _lnGHi[gCount] = hi;
                    _lnGTrack[gCount] = t;
                    gCount++;
                }

                _lnLast[t] = k;
            }
        }

        // Group the gutters by track (stable counting sort keeps position order).
        Array.Clear(_lnTrackStart, 0, tracks + 1);
        for (int g = 0; g < gCount; g++)
        {
            _lnTrackStart[_lnGTrack[g] + 1]++;
        }

        for (int t = 0; t < tracks; t++)
        {
            _lnTrackStart[t + 1] += _lnTrackStart[t];
        }

        double[] sLo = new double[gCount], sHi = new double[gCount];
        int[] fill = new int[tracks];
        for (int g = 0; g < gCount; g++)
        {
            int t = _lnGTrack[g];
            int at = _lnTrackStart[t] + fill[t]++;
            sLo[at] = _lnGLo[g];
            sHi[at] = _lnGHi[g];
        }

        GridAxis axG = L.AxisOf(0, ga);
        int stackAxisId = 1 - ga, gridAxisId = ga;
        double offGrid = ga == 0 ? cx.PadL : cx.PadT, offStack = ga == 0 ? cx.PadT : cx.PadL;
        GapRuleSet stackRules = stackAxisId == 0 ? v.ColumnRules : v.RowRules;
        GapRuleSet gridRules = gridAxisId == 0 ? v.ColumnRules : v.RowRules;
        RuleInsets stackIns = stackAxisId == 0 ? v.ColumnRuleInsets : v.RowRuleInsets;
        RuleInsets gridIns = gridAxisId == 0 ? v.ColumnRuleInsets : v.RowRuleInsets;
        double crossRuleOfGrid = stackRules.ValueWidthOf(0, 1);
        double crossRuleOfStack = gridRules.ValueWidthOf(0, 1);
        GapJoiner s2 = _gaps;

        _out.BeginGapRules(cx.Frag);
        for (int pass = 0; pass < 2; pass++)
        {
            int axis = (pass == 0) == v.RuleColumnOverRow ? 1 : 0;
            if (axis == stackAxisId)
            {
                if (!(stackAxisId == 0 ? colPaint : rowPaint))
                {
                    continue;
                }

                // Stacking axis: one gap per gutter, each as wide as its track; break behaves as none.
                for (int t = 0; t < tracks; t++)
                {
                    int cnt = _lnTrackStart[t + 1] - _lnTrackStart[t];
                    if (cnt == 0 || axG.Collapsed[t])
                    {
                        continue;
                    }

                    for (int g = 0; g < cnt; g++)
                    {
                        s2.Reset();
                        // A neighbouring live track means a grid-axis gap crosses the ends of this gap (CSS Gaps 1 §3.3: junction insets).
                        int pt = t - 1, nt = t + 1;
                        while (pt >= 0 && axG.Collapsed[pt])
                        {
                            pt--;
                        }

                        while (nt < tracks && axG.Collapsed[nt])
                        {
                            nt++;
                        }

                        bool sj = pt >= 0, ej = nt < tracks;
                        s2.Add(axG.Start[t] + offGrid, axG.End[t] + offGrid, sj, ej, sj ? axG.Start[t] - axG.End[pt] : 0, ej ? axG.Start[nt] - axG.End[t] : 0, crossRuleOfStack, crossRuleOfStack);
                        int at = _lnTrackStart[t] + g;
                        double cross = ((sLo[at] + sHi[at]) / 2) + offStack;
                        s2.Emit(_out, stackAxisId, g, cnt, cross, RuleBreakKind.None, in stackIns, false, 0, sHi[at] - sLo[at]);
                    }
                }

                continue;
            }

            if (!(gridAxisId == 0 ? colPaint : rowPaint))
            {
                continue;
            }

            RuleBreakKind brk = gridAxisId == 0 ? v.ColumnRuleBreak : v.RowRuleBreak;
            RuleVisibilityKind vis = gridAxisId == 0 ? v.ColumnRuleVisibility : v.RowRuleVisibility;
            int prevLive = -1;
            int liveCount = 0;
            for (int t = 0; t < tracks; t++)
            {
                if (!axG.Collapsed[t])
                {
                    liveCount++;
                }
            }

            int gapNo = 0;
            bool gridFlipped = v.GridLanesTrackReverse;
            for (int u = 0; u < tracks; u++)
            {
                if (axG.Collapsed[u])
                {
                    continue;
                }

                if (prevLive >= 0)
                {
                    // CSS Gaps 1 §3.1.1: values follow the order of the tracks, which runs against the position when track-reverse or rtl flips the grid axis.
                    int idx = gridFlipped ? liveCount - 2 - gapNo : gapNo;
                    gapNo++;
                    LanesGridGap(L, first, n, ga, prevLive, u, axG, offGrid, offStack, alongEnd, brk, vis, in gridIns, crossRuleOfGrid, stackGap, idx, liveCount - 1, sLo, sHi, cx.Frag);
                }

                prevLive = u;
            }
        }

        _out.EndGapRules();
    }

    // With rule-break none a gap is one rule, so a lane with nothing after a spanner across it still counts as occupied there.
    private bool _lnBreakNone;

    private void LanesGridGap(GridLevel L, int first, int n, int ga, int t, int u, GridAxis axG, double offGrid, double offStack, double alongEnd, RuleBreakKind brk, RuleVisibilityKind vis, in RuleInsets ins, double crossRule, double stackGap, int gapNo, int gapCount, double[] sLo, double[] sHi, int frag)
    {
        GapJoiner s = _gaps;
        _lnBreakNone = brk == RuleBreakKind.None;
        // Intervals along the gap: the gutters of the two neighbouring tracks (junctions) and the items spanning both (holes).
        int cap = 0;
        int cntT = _lnTrackStart[t + 1] - _lnTrackStart[t], cntU = _lnTrackStart[u + 1] - _lnTrackStart[u];
        int itemsEstimate = n;
        int need = cntT + cntU + itemsEstimate + 4;
        GrowD(ref _lnLo, need);
        GrowD(ref _lnHi, need);
        if (_lnKind.Length < need)
        {
            Array.Resize(ref _lnKind, Math.Max(need, _lnKind.Length * 2));
        }

        for (int g = 0; g < cntT; g++)
        {
            _lnLo[cap] = sLo[_lnTrackStart[t] + g];
            _lnHi[cap] = sHi[_lnTrackStart[t] + g];
            _lnKind[cap++] = 1;
        }

        for (int g = 0; g < cntU; g++)
        {
            _lnLo[cap] = sLo[_lnTrackStart[u] + g];
            _lnHi[cap] = sHi[_lnTrackStart[u] + g];
            _lnKind[cap++] = 1;
        }

        for (int i = 0; i < n; i++)
        {
            ref GItem it = ref L.Item[first + i];
            int a = ga == 0 ? it.O0 : it.O1, sp = Math.Max(1, ga == 0 ? it.Span0 : it.Span1);
            if (a <= t && a + sp > u && it.Frag >= 0)
            {
                Rect r = _out.BorderBoxOf(it.Frag);
                double lo = (ga == 0 ? r.Y : r.X) - offStack, hi = (ga == 0 ? r.Bottom : r.Right) - offStack;
                // The item crosses the gap anywhere within its alignment container, which runs to the next item of the lanes it spans.
                if (!_lnReverse && double.IsFinite(it.SEnd))
                {
                    // An item whose margin box has negative size ends where that box does, not where its border box overhangs.
                    hi = it.SRaw < 0 ? it.SEnd + _lnShift : Math.Max(hi, it.SEnd + _lnShift);
                }
                else if (_lnReverse && double.IsFinite(it.SEnd))
                {
                    // Under fill-reverse the container runs from the item towards the start of the container.
                    lo = Math.Min(lo, _lnFlipBase - it.SEnd);
                }

                _lnLo[cap] = lo - stackGap;
                _lnHi[cap] = hi + stackGap;
                _lnKind[cap++] = 2;
            }
        }

        // Sort by start and merge overlapping intervals, remembering what each holds.
        int[] ord = new int[cap];
        for (int i = 0; i < cap; i++)
        {
            ord[i] = i;
        }

        double[] lo0 = _lnLo, hi0 = _lnHi;
        Array.Sort(ord, Comparer<int>.Create((a, b) => lo0[a].CompareTo(lo0[b])));
        int segCount = 0;
        s.Reset();
        double at = _lnRangeLo;
        double prevW = 0;
        bool prevJunction = false;
        int idx = 0;
        while (idx < cap)
        {
            double mlo = lo0[ord[idx]], mhi = hi0[ord[idx]];
            byte kinds = _lnKind[ord[idx]];
            double gLo = (kinds & 1) != 0 ? lo0[ord[idx]] : double.PositiveInfinity, gHi = (kinds & 1) != 0 ? hi0[ord[idx]] : double.NegativeInfinity;
            idx++;
            while (idx < cap && lo0[ord[idx]] <= mhi + 1e-6)
            {
                mhi = Math.Max(mhi, hi0[ord[idx]]);
                kinds |= _lnKind[ord[idx]];
                if ((_lnKind[ord[idx]] & 1) != 0)
                {
                    gLo = Math.Min(gLo, lo0[ord[idx]]);
                    gHi = Math.Max(gHi, hi0[ord[idx]]);
                }

                idx++;
            }

            mlo = Math.Max(mlo, _lnRangeLo);
            mhi = Math.Min(mhi, alongEnd);
            if (mhi <= mlo)
            {
                continue;
            }

            bool junction = (kinds & 1) != 0;
            // The crossing gap is the stacking gutters themselves, not a spanner that may be merged with them.
            double w = junction ? Math.Min(gHi, mhi) - Math.Max(gLo, mlo) : 0;
            // Beside a spanner the gutter is a junction only on the side where it touches the segment (CSS Gaps 1 §3.3).
            bool junctionAtStart = junction && (kinds & 2) == 0 || junction && gLo <= mlo + 1e-6;
            bool junctionAtEnd = junction && (kinds & 2) == 0 || junction && gHi >= mhi - 1e-6;
            if (mlo > at + 1e-6)
            {
                AddLanesSegment(L, first, n, ga, t, u, at, mlo, vis, prevJunction, junctionAtStart, prevW, w, crossRule, offStack, false);
                segCount++;
            }

            if ((kinds & 2) != 0)
            {
                AddLanesSegment(L, first, n, ga, t, u, mlo, mhi, vis, false, false, 0, 0, crossRule, offStack, true);
                segCount++;
                prevJunction = junctionAtEnd;
                prevW = junctionAtEnd ? w : 0;
            }
            else
            {
                prevJunction = junction;
                prevW = w;
            }

            at = mhi;
        }

        if (alongEnd > at + 1e-6)
        {
            AddLanesSegment(L, first, n, ga, t, u, at, alongEnd, vis, prevJunction, false, prevW, 0, crossRule, offStack, false);
        }

        double center = (axG.End[t] + axG.Start[u]) / 2;
        if (_lnMirror)
        {
            // Right-to-left: the tracks were laid out from the left and the items are placed mirrored, so the gaps are too.
            center = _lnMirrorBasis - center;
        }

        center += offGrid;
        s.Emit(_out, ga, gapNo, gapCount, center, brk, in ins, false, 0, axG.Start[u] - axG.End[t]);
        _ = frag;
    }

    // One gap segment [a, b] along a grid-axis gap, cut into pieces where the items beside it start or stop when the visibility value
    // needs the neighbours (CSS Gaps 1 §3.4: positions between the leading and trailing edges of an item on each side).
    private void AddLanesSegment(GridLevel L, int first, int n, int ga, int t, int u, double a, double b, RuleVisibilityKind vis, bool startJ, bool endJ, double startW, double endW, double crossRule, double offStack, bool hole)
    {
        GapJoiner s = _gaps;
        if (hole || vis is RuleVisibilityKind.Normal or RuleVisibilityKind.All)
        {
            s.Add(a + offStack, b + offStack, startJ, endJ, startW, endW, crossRule, crossRule);
            int k = s.N - 1;
            s.Discontiguous[k] = hole;
            return;
        }

        int pc = 0;
        GrowD(ref _lnPts, (2 * n) + 4);
        _lnPts[pc++] = a;
        _lnPts[pc++] = b;
        for (int i = 0; i < n; i++)
        {
            ref GItem it = ref L.Item[first + i];
            int s0 = ga == 0 ? it.O0 : it.O1, sp = Math.Max(1, ga == 0 ? it.Span0 : it.Span1);
            if (it.Frag < 0 || !((s0 <= t && s0 + sp > t) || (s0 <= u && s0 + sp > u)))
            {
                continue;
            }

            Rect r = _out.BorderBoxOf(it.Frag);
            double lo = (ga == 0 ? r.Y : r.X) - offStack, hi = (ga == 0 ? r.Bottom : r.Right) - offStack;
            if (lo > a && lo < b)
            {
                _lnPts[pc++] = lo;
            }

            if (hi > a && hi < b)
            {
                _lnPts[pc++] = hi;
            }
        }

        Array.Sort(_lnPts, 0, pc);
        for (int p = 0; p + 1 < pc; p++)
        {
            double p0 = _lnPts[p], p1 = _lnPts[p + 1];
            if (p1 - p0 < 1e-9)
            {
                continue;
            }

            double mid = (p0 + p1) / 2;
            bool left = false, right = false;
            double endT = double.NegativeInfinity, endU = double.NegativeInfinity, spanT = double.NegativeInfinity, spanU = double.NegativeInfinity;
            for (int i = 0; i < n; i++)
            {
                ref GItem it = ref L.Item[first + i];
                if (it.Frag < 0)
                {
                    continue;
                }

                int s0 = ga == 0 ? it.O0 : it.O1, sp = Math.Max(1, ga == 0 ? it.Span0 : it.Span1);
                bool onT = s0 <= t && s0 + sp > t, onU = s0 <= u && s0 + sp > u;
                if (!onT && !onU)
                {
                    continue;
                }

                Rect r = _out.BorderBoxOf(it.Frag);
                double lo = (ga == 0 ? r.Y : r.X) - offStack, hi = (ga == 0 ? r.Bottom : r.Right) - offStack;
                if (!_lnReverse && double.IsFinite(it.SEnd))
                {
                    // An item takes part in the visibility anywhere within its alignment container, not only where its box is.
                    lo = Math.Min(lo, it.SPos + _lnShift);
                    hi = Math.Max(hi, it.SEnd + _lnShift);
                }
                else if (_lnReverse && double.IsFinite(it.SEnd))
                {
                    lo = Math.Min(lo, _lnFlipBase - it.SEnd);
                    hi = Math.Max(hi, _lnFlipBase - it.SPos);
                }

                if (mid > lo && mid < hi)
                {
                    left |= onT;
                    right |= onU;
                }

                // Only an item of the lane alone sets where its free space starts; a spanner ends that space.
                if (onT && !onU)
                {
                    endT = Math.Max(endT, hi);
                }

                if (onU && !onT)
                {
                    endU = Math.Max(endU, hi);
                }
            }

            if (_lnBreakNone && (double.IsNegativeInfinity(endT) || double.IsNegativeInfinity(endU)))
            {
                // A lane with no item of its own is free from the end of the last spanner across it.
                for (int i = 0; i < n; i++)
                {
                    ref GItem it = ref L.Item[first + i];
                    if (it.Frag < 0)
                    {
                        continue;
                    }

                    int s0 = ga == 0 ? it.O0 : it.O1, sp = Math.Max(1, ga == 0 ? it.Span0 : it.Span1);
                    Rect r = _out.BorderBoxOf(it.Frag);
                    double hi = (ga == 0 ? r.Bottom : r.Right) - offStack;
                    if (double.IsNegativeInfinity(endT) && s0 <= t && s0 + sp > t && hi <= p0 + 1e-6)
                    {
                        spanT = Math.Max(spanT, hi);
                    }

                    if (double.IsNegativeInfinity(endU) && s0 <= u && s0 + sp > u && hi <= p0 + 1e-6)
                    {
                        spanU = Math.Max(spanU, hi);
                    }
                }

                if (double.IsNegativeInfinity(endT))
                {
                    endT = spanT;
                }

                if (double.IsNegativeInfinity(endU))
                {
                    endU = spanU;
                }
            }

            double stopT = double.PositiveInfinity, stopU = double.PositiveInfinity;
            for (int i = 0; i < n; i++)
            {
                ref GItem it = ref L.Item[first + i];
                if (it.Frag < 0)
                {
                    continue;
                }

                int s0 = ga == 0 ? it.O0 : it.O1, sp = Math.Max(1, ga == 0 ? it.Span0 : it.Span1);
                if (s0 <= t && s0 + sp > t && s0 <= u && s0 + sp > u)
                {
                    Rect r = _out.BorderBoxOf(it.Frag);
                    double lo = (ga == 0 ? r.Y : r.X) - offStack;
                    if (lo >= endT - 1e-6)
                    {
                        stopT = Math.Min(stopT, lo);
                    }

                    if (lo >= endU - 1e-6)
                    {
                        stopU = Math.Min(stopU, lo);
                    }
                }
            }

            // CSS Gaps 1 §3.4 (grid lanes): the free space after a lane's last item, up to the next spanner, counts as occupied.
            if (_lnReverse)
            {
                // Stacking runs towards the start, so a lane's free space lies before its last (topmost) item, back to the spanner before it.
                double beginT = double.PositiveInfinity, beginU = double.PositiveInfinity;
                for (int i = 0; i < n; i++)
                {
                    ref GItem it = ref L.Item[first + i];
                    if (it.Frag < 0)
                    {
                        continue;
                    }

                    int s0 = ga == 0 ? it.O0 : it.O1, sp = Math.Max(1, ga == 0 ? it.Span0 : it.Span1);
                    bool onT = s0 <= t && s0 + sp > t, onU = s0 <= u && s0 + sp > u;
                    double lo = (ga == 0 ? _out.BorderBoxOf(it.Frag).Y : _out.BorderBoxOf(it.Frag).X) - offStack;
                    if (onT && !onU)
                    {
                        beginT = Math.Min(beginT, lo);
                    }

                    if (onU && !onT)
                    {
                        beginU = Math.Min(beginU, lo);
                    }
                }

                double backT = double.NegativeInfinity, backU = double.NegativeInfinity;
                for (int i = 0; i < n; i++)
                {
                    ref GItem it = ref L.Item[first + i];
                    if (it.Frag < 0)
                    {
                        continue;
                    }

                    int s0 = ga == 0 ? it.O0 : it.O1, sp = Math.Max(1, ga == 0 ? it.Span0 : it.Span1);
                    if (s0 <= t && s0 + sp > t && s0 <= u && s0 + sp > u)
                    {
                        Rect r = _out.BorderBoxOf(it.Frag);
                        double hi = (ga == 0 ? r.Bottom : r.Right) - offStack;
                        if (hi <= beginT + 1e-6)
                        {
                            backT = Math.Max(backT, hi);
                        }

                        if (hi <= beginU + 1e-6)
                        {
                            backU = Math.Max(backU, hi);
                        }
                    }
                }

                left |= mid < beginT && mid >= backT && !double.IsPositiveInfinity(beginT);
                right |= mid < beginU && mid >= backU && !double.IsPositiveInfinity(beginU);
            }
            else
            {
                left |= mid >= endT && mid < stopT && !double.IsNegativeInfinity(endT);
                right |= mid >= endU && mid < stopU && !double.IsNegativeInfinity(endU);
            }

            s.Add(p0 + offStack, p1 + offStack, p == 0 && startJ, p + 2 == pc && endJ, p == 0 ? startW : 0, p + 2 == pc ? endW : 0, crossRule, crossRule);
            int k = s.N - 1;
            s.Visible[k] = vis == RuleVisibilityKind.Around ? left || right : left && right;
            s.FlankedAfter[k] = p + 2 != pc;
        }
    }
}
