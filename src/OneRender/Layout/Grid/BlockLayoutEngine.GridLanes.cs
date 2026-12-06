using OneRender.Style;
using OneRender.Tree;

namespace OneRender.Layout;

// CSS Grid 3 (grid lanes, "masonry"): a grid container with tracks in one axis (the grid axis) whose items stack, one after another,
// in the other (the stacking axis). The grid axis reuses the grid track sizing; the stacking axis is laid out here, item by item, and
// handed to the grid item placement as one synthetic track per item.
public sealed partial class BlockLayoutEngine
{
    /// <summary>The most (item, start position) pairs the track sizing of one grid lanes container takes; the rest are ignored.</summary>
    private const int MaxLanesSizeEntries = 1 << 21;

    private int[] _collapsedBefore = new int[16];
    private bool _anyCollapsed;
    private double[] _laneRun = new double[16];
    private double[] _laneMp = new double[16];
    private int[] _laneLeaf = new int[16];
    private bool[] _laneUsed = new bool[16];

    /// <summary>When not negative, the number of repetitions an auto repeat expands to, in place of counting what fits.</summary>
    private int _forcedReps = -1;

    /// <summary>Set while the hypothetical track sizes of an intrinsic auto repeat are found: every item is automatically placed and no track collapses.</summary>
    private bool _lanesHypothetical;

    /// <summary>Grid 3 §2.3: the axis whose tracks the template defines: 0 for columns, 1 for rows.</summary>
    /// <summary>
    /// Whether a box lays out in grid lanes. A grid lanes container that asks for subgrid tracks but is an independent formatting context
    /// (layout or paint containment, a size query container) has no parent tracks to share and lays out as an ordinary grid, the way a
    /// grid lanes subgrid of a grid does (Grid 3 section 3.2): its items stretch in both axes.
    /// </summary>
    private static bool LaysOutAsLanes(in ComputedValues v) =>
        v.IsGridLanes && !(IndependentContext(in v) && (v.GridTemplateColumns.IsSubgrid || v.GridTemplateRows.IsSubgrid));

    private static int LanesGridAxis(in ComputedValues v) =>
        v.GridLanesAxis == LanesAxis.Row ? 1
        : v.GridLanesAxis == LanesAxis.Column ? 0
        : v.GridTemplateColumns.IsEmpty && !v.GridTemplateRows.IsEmpty ? 1 : 0;

    // ---- placement in the grid axis ----

    /// <summary>
    /// Grid 3 §4.1: resolves the grid-axis lines of every item (the lines of the stacking axis are ignored) and the number of tracks.
    /// Items without a definite position wait for the stacking pass, which needs their sizes.
    /// </summary>
    private static void PlaceLanesAxis(GridLevel L, int k)
    {
        ref GCtx cx = ref L.Ctx[k];
        int ga = cx.LaneAxis;
        GridAxis ax = L.AxisOf(k, ga);
        int expl = ax.Explicit;
        int n = cx.ItemCount;
        int min = 0, max = expl, maxAuto = 1;
        for (int i = 0; i < n; i++)
        {
            ref GridPlaceItem pl = ref L.Place[cx.FirstItem + i];
            GridLine s = ga == 0 ? pl.ColStart : pl.RowStart, e = ga == 0 ? pl.ColEnd : pl.RowEnd;
            GridPlacer.ResolveAxis(s, e, expl, ax.Names, out bool def, out int pos, out int span);
            span = Math.Min(span, GridTrackList.MaxTracks);
            if (ga == 0)
            {
                pl.Def0 = def;
                pl.Pos0 = pos;
                pl.Span0 = span;
            }
            else
            {
                pl.Def1 = def;
                pl.Pos1 = pos;
                pl.Span1 = span;
            }

            if (def)
            {
                min = Math.Min(min, pos);
                max = Math.Max(max, pos + span);
            }
            else
            {
                maxAuto = Math.Max(maxAuto, span);
            }
        }

        int before = -min;
        int count = Math.Min(Math.Max(max - min, maxAuto), GridTrackList.MaxTracks);
        count = Math.Max(count, 1);
        ax.Before = before;
        for (int i = 0; i < n; i++)
        {
            int ii = cx.FirstItem + i;
            ref GridPlaceItem pl = ref L.Place[ii];
            ref GItem it = ref L.Item[ii];
            bool def = ga == 0 ? pl.Def0 : pl.Def1;
            int pos = ga == 0 ? pl.Pos0 : pl.Pos1;
            int span = ga == 0 ? pl.Span0 : pl.Span1;
            if (def)
            {
                pos = Math.Clamp(pos + before, 0, count - 1);
                span = Math.Clamp(span, 1, count - pos);
            }
            else
            {
                pos = 0;
                span = Math.Clamp(span, 1, count);
            }

            it.LaneAuto = !def;
            if (ga == 0)
            {
                it.Pos0 = pos;
                it.Span0 = span;
                it.Pos1 = i;
                it.Span1 = 1;
            }
            else
            {
                it.Pos1 = pos;
                it.Span1 = span;
                it.Pos0 = i;
                it.Span0 = 1;
            }

            it.O0 = it.Pos0;
            it.O1 = it.Pos1;
        }

        cx.Count0 = ga == 0 ? count : n;
        cx.Count1 = ga == 1 ? count : n;
        L.AxisOf(k, 1 - ga).Before = 0;
    }

    // ---- grid-axis track sizing (Grid 3 §3.4) ----

    /// <summary>
    /// Sizes the tracks of the grid axis. Items with a definite position contribute to the tracks they span; an item with an automatic
    /// position contributes at every start line it could take, so each track is big enough for whatever ends up in it.
    /// </summary>
    private void SizeLanesGridAxis(GridLevel L, int k, int a, double available, int mode, double containerMin, double containerMax)
    {
        ref GCtx cx = ref L.Ctx[k];
        ref readonly ComputedValues v = ref _boxes.Make(cx.Box).Values;
        GridAxis ax = L.AxisOf(k, a);
        int n = a == 0 ? cx.Count0 : cx.Count1;
        ax.Count = n;
        ax.Ensure(n + 1);
        int leaves = GatherLeaves(L, k, a);
        if (_laneLeaf.Length < leaves)
        {
            _laneLeaf = new int[Math.Max(leaves, _laneLeaf.Length * 2)];
        }

        Array.Copy(L.SizeMap, _laneLeaf, leaves);

        // §3.3.1: the tracks of an auto-fit repetition that no item can occupy collapse. Explicitly placed items occupy theirs; the
        // spans of the automatically placed ones occupy that many of the remaining tracks, in order.
        if (_laneUsed.Length < n)
        {
            _laneUsed = new bool[Math.Max(n, _laneUsed.Length * 2)];
        }

        Array.Clear(_laneUsed, 0, n);
        int autoSum = 0;
        for (int i = 0; i < leaves; i++)
        {
            ref GItem it = ref L.Item[_laneLeaf[i]];
            if (it.LaneAuto || _lanesHypothetical)
            {
                autoSum = Math.Min(autoSum + (a == 0 ? it.Span0 : it.Span1), n);
                continue;
            }

            int s = a == 0 ? it.O0 : it.O1, sp = a == 0 ? it.Span0 : it.Span1;
            for (int t = Math.Max(0, s); t < Math.Min(n, s + sp); t++)
            {
                _laneUsed[t] = true;
            }
        }

        // The first N tracks count as occupied whether or not an explicit item already sits in them (css-grid-3 wpt auto-repeat-auto-012,
        // -017: a track after those N stays collapsed although an automatically placed item could reach it).
        for (int t = 0; t < n && t < autoSum; t++)
        {
            _laneUsed[t] = true;
        }

        int m = 0;
        for (int t = 0; t < n; t++)
        {
            if (_laneUsed[t])
            {
                EnsureSize(L, m + 1, false);
                L.Size[m++] = new SizeItem { Start = t, End = t + 1 };
            }
        }

        if (_lanesHypothetical)
        {
            ax.AutoFit = false;
        }

        BuildTracks(L, k, a, available, m);

        if (a == 1)
        {
            for (int i = 0; i < leaves; i++)
            {
                ref GItem it = ref L.Item[_laneLeaf[i]];
                Box ib = _boxes.Make(it.Box);
                AlignKind al = SelfAlign(in ib.Values, in _boxes.Make(L.Ctx[it.Ctx].Box).Values, false, out AlignOverflowKind ao);
                it.A = al;
                it.AO = ao;
                it.Baseline = al == AlignKind.Baseline;
                it.LastB = al == AlignKind.LastBaseline;
                it.BEdge = 0;
                it.Opp = OppositeBlockFlow(ib.Values.Frame, ib.Values.OwnFrame);
                MeasureItem(L, _laneLeaf[i], it.Baseline, it.LastB);
            }
        }

        _anyCollapsed = false;
        if (ax.AutoFit)
        {
            for (int t = 0; t < n; t++)
            {
                if (ax.Collapsed[t])
                {
                    _anyCollapsed = true;
                    if (_collapsedBefore.Length < n + 1)
                    {
                        _collapsedBefore = new int[Math.Max(n + 1, _collapsedBefore.Length * 2)];
                    }

                    _collapsedBefore[0] = 0;
                    for (int u = 0; u < n; u++)
                    {
                        _collapsedBefore[u + 1] = _collapsedBefore[u] + (ax.Collapsed[u] ? 1 : 0);
                    }

                    break;
                }
            }
        }

        int total = 0;
        for (int i = 0; i < leaves; i++)
        {
            int ii = _laneLeaf[i];
            ref GItem it = ref L.Item[ii];
            int s = a == 0 ? it.O0 : it.O1, sp = a == 0 ? it.Span0 : it.Span1;
            int ownerCtx = !_lanesHypothetical && !it.LaneAuto && L.CtxCount > 1 ? CtxOfItem(L, ii) : k;
            if (ownerCtx != k && LanesAutoChain(L, k, ownerCtx))
            {
                // Grid 3 §3.2 (WG resolution on subgrid margins): a subgrid placed automatically must make room for its margin, border and
                // padding at every start it could take, and so must everything nested in it.
                // Grid 3 §3.4.1: every item of such a subgrid is placed into every track the subgrid could span, ignoring its own placement.
                for (int start = 0; start + sp <= n; start++)
                {
                    if (total >= MaxLanesSizeEntries)
                    {
                        GridDiagnostic("grid lanes track sizing reached its work limit; some items were ignored");
                        break;
                    }

                    EnsureSize(L, total + 1, true);
                    L.Size[total] = new SizeItem { Start = start, End = start + sp };
                    L.SizeMap[total++] = ii;
                }

                continue;
            }

            if (!it.LaneAuto && !_lanesHypothetical)
            {
                EnsureSize(L, total + 1, true);
                L.Size[total] = new SizeItem { Start = s, End = s + sp };
                L.SizeMap[total++] = ii;
                continue;
            }

            for (int start = 0; start + sp <= n; start++)
            {
                if (total >= MaxLanesSizeEntries)
                {
                    GridDiagnostic("grid lanes track sizing reached its work limit; some items were ignored");
                    start = n;
                    break;
                }

                // Grid 3 section 3.3.1: a collapsed track cannot accept the placement of an automatically placed item, so a span over one
                // contributes to nothing.
                if (_anyCollapsed && _collapsedBefore[start + sp] != _collapsedBefore[start])
                {
                    continue;
                }

                EnsureSize(L, total + 1, true);
                L.Size[total] = new SizeItem { Start = start, End = start + sp };
                L.SizeMap[total++] = ii;
            }
        }

        if (a == 0)
        {
            // Which lane an automatically placed item takes isn't known yet, so inline baseline groups are formed after stacking.
            for (int i = 0; i < total; i++)
            {
                ref GItem bi = ref L.Item[L.SizeMap[i]];
                bi.JB = bi.JL = false;
                bi.ShimX = 0;
            }

            L.ColLeaves = total;
        }

        if (a == 1)
        {
            LanesHypotheticalGroups(L, total, n);
        }

        for (int i = 0; i < total; i++)
        {
            if ((i & 255) == 255)
            {
                _token.ThrowIfCancellationRequested();
            }

            ref SizeItem si = ref L.Size[i];
            if (a == 1)
            {
                SetEntryShim(L, i, n);
            }

            if (a == 0)
            {
                ColumnContribution(L, L.SizeMap[i], ref si, ax);
            }
            else
            {
                RowContribution(L, L.SizeMap[i], ref si, ax);
            }
        }

        // Grid 2 §9: a subgridded item's edges that no item of the subgrid touches still reserve their margin, border and padding.
        int placeholders = L.PlaceholderCount;
        for (int i = 0; i < placeholders; i++)
        {
            SizeItem ph = L.Placeholder[i];
            int pc = L.PlaceholderCtx[i];
            int from = ph.Start, to = ph.Start;
            if (!_lanesHypothetical && LanesAutoChain(L, k, pc))
            {
                // An empty edge of an automatically placed subgrid is sized into every track (WG resolution on subgrid margins).
                from = 0;
                to = n - 1;
                double both = L.PlaceholderBoth[i];
                ph.MinContent = ph.MaxContent = ph.MinContribution = both;
            }

            for (int start = from; start <= to && start < n && total < MaxLanesSizeEntries; start++)
            {
                EnsureSize(L, total + 1, true);
                L.Size[total++] = new SizeItem { Start = start, End = start + 1, MinContent = ph.MinContent, MaxContent = ph.MaxContent, MinContribution = ph.MinContribution };
            }
        }

        AlignKind jc = a == 0 ? v.JustifyContent : v.AlignContent;
        bool stretchAuto = jc is AlignKind.Normal or AlignKind.Stretch;
        _sizer.Size(ax, L.Size.AsSpan(0, total), available, mode == 0 && double.IsNaN(available) ? 2 : mode, containerMin, containerMax, stretchAuto);
        AlignTracks(ax, in v, a, available, false);
    }

    private static void EnsureSize(GridLevel L, int count, bool keep)
    {
        if (L.Size.Length >= count && L.SizeMap.Length >= count)
        {
            return;
        }

        int size = Math.Max(count, Math.Max(L.Size.Length, L.SizeMap.Length) * 2);
        if (keep)
        {
            Array.Resize(ref L.Size, size);
            Array.Resize(ref L.SizeMap, size);
        }
        else
        {
            Array.Resize(ref L.Size, size);
            if (L.SizeMap.Length < size)
            {
                Array.Resize(ref L.SizeMap, size);
            }
        }
    }

    // ---- the stacking pass (Grid 3 §4.4) ----

    private bool _lanesMeasure;
    private bool _lanesFit;
    private double _lanesExtent;
    private double _lanesWidest;

    // Every lane of the template is the same fixed px length (lanes in `grid-template-rows` for a row-lanes container).
    private static bool UniformFixedLanes(in ComputedValues v, out double length)
    {
        length = 0;
        GridTrackList rows = v.GridTemplateRows;
        if (rows.IsSubgrid || (rows.Head.Length + rows.Auto.Length + rows.Tail.Length) == 0)
        {
            return false;
        }

        bool first = true;
        foreach (GridTrackSize[] list in (ReadOnlySpan<GridTrackSize[]>)[rows.Head, rows.Auto, rows.Tail])
        {
            foreach (GridTrackSize t in list)
            {
                if (t.Min.Kind != GridBreadthKind.Length || t.Max.Kind != GridBreadthKind.Length || !t.Max.Length.IsPx || !t.Min.Length.IsPx || t.Min.Length.Value != t.Max.Length.Value)
                {
                    return false;
                }

                if (first)
                {
                    length = t.Max.Length.Value;
                    first = false;
                }
                else if (length != t.Max.Length.Value)
                {
                    return false;
                }
            }
        }

        return !first;
    }

    private void LanesLayout(GridLevel L, int ni, Box c)
    {
        ref GCtx cx = ref L.Ctx[0];
        ref readonly ComputedValues v = ref c.Values;
        int ga = cx.LaneAxis, st = 1 - ga;
        int n = cx.ItemCount, first = cx.FirstItem;
        int tracks = ga == 0 ? cx.Count0 : cx.Count1;
        GridAxis axG = L.AxisOf(0, ga), axS = L.AxisOf(0, st);
        axS.Ensure(n + 2);
        double cw = cx.CW;
        double stackGap = st == 1 ? cx.Eff1 : cx.Eff0;
        ResetSubgridPercentGaps(L, 0);
        ResetSubgridPercentGaps(L, 1);

        if (ga == 0)
        {
            LanesIntrinsicRepeat(L, 0);
            tracks = cx.Count0;
            SizeAxisFor(L, 0, 0, cw, 0, double.NaN, double.NaN);
            // Grid children and lanes children that share the columns are sized here; other lanes children keep the plain path.
            if (L.CtxCount > 1)
            {
                for (int i = 0; i < n; i++)
                {
                    int child = L.Item[first + i].Child;
                    if (child >= 0 && (!_boxes.Make(L.Ctx[child].Box).Values.IsGridLanes || IsLanesSubgrid(L, child)))
                    {
                        ResolveInline(L, first + i);
                    }
                }
            }

            for (int k = 1; k < L.CtxCount; k++)
            {
                ref GCtx sc = ref L.Ctx[k];
                if (_boxes.Make(sc.Box).Values.IsGridLanes)
                {
                    if (IsLanesSubgrid(L, k))
                    {
                        LanesPrepSub(L, k);
                    }

                    continue;
                }

                if (!sc.Sub0)
                {
                    SizeAxisFor(L, k, 0, sc.CW, 0, double.NaN, double.NaN);
                }

                for (int i = 0; i < sc.ItemCount; i++)
                {
                    ResolveInline(L, sc.FirstItem + i);
                }
            }

            // Heights come from the inside out: the grids nested in a lanes subgrid are sized before it stacks them.
            for (int k = L.CtxCount - 1; k > 0; k--)
            {
                if (!_boxes.Make(L.Ctx[k].Box).Values.IsGridLanes)
                {
                    if (!L.Ctx[k].Sub1)
                    {
                        SizeRowsOf(L, k, definiteHeight: false);
                    }
                }
                else if (IsLanesSubgrid(L, k))
                {
                    LanesStackSub(L, k);
                }
            }
        }
        else
        {
            // The stacking axis is the inline one: every item gets its width first (the rows are sized from the heights it implies).
            axS.Count = 1;
            axS.Start[0] = 0;
            axS.End[0] = cw;
            bool uniformLanes = UniformFixedLanes(in v, out double laneLength);
            _lanesFit = true;
            try
            {
                for (int i = 0; i < n; i++)
                {
                    ref GItem it = ref L.Item[first + i];
                    it.UseForceW = false;
                    it.O0 = 0;
                    it.Span0 = 1;
                    if (uniformLanes && it.Span1 == 1 && it.Box < _gridRowLength.Length && it.Ctx == 0 && it.Child < 0)
                    {
                        // Grid 3 §6: a percentage height on a lane item resolves against its lane, and the lanes are all one fixed length, so the
                        // length is known before the item picks its lane (an image with a ratio takes its width from it).
                        _gridRowLength[it.Box] = laneLength;
                    }

                    ResolveInline(L, first + i);
                }
            }
            finally
            {
                _lanesFit = false;
            }

            // Subgrids of the items: their own columns are sized against the width their item resolved to.
            for (int k = 1; k < L.CtxCount; k++)
            {
                ref GCtx sc = ref L.Ctx[k];
                if (!sc.Sub0)
                {
                    SizeAxisFor(L, k, 0, sc.CW, 0, double.NaN, double.NaN);
                }

                for (int i = 0; i < sc.ItemCount; i++)
                {
                    ResolveInline(L, sc.FirstItem + i);
                }
            }

            LanesIntrinsicRepeat(L, 0);
            tracks = cx.Count1;
            SizeRowsOf(L, 0, definiteHeight: false);
        }

        if (_laneRun.Length < tracks + 1)
        {
            _laneRun = new double[Math.Max(tracks + 1, _laneRun.Length * 2)];
            _laneMp = new double[_laneRun.Length];
        }

        // Column lanes: items with a baseline align-content are measured for their baselines, and those that open their lane share
        // a group (Box Alignment 3 section 7.1, section 9.3); the shims are known only once the lanes are chosen, so the stacking is
        // run a second time with them.
        bool cbPass = ga == 0 && LanesPrepContentBaseline(L, first, n);
        bool cbxPass = ga == 1 && !_lanesHypothetical && LanesPrepColumnContentBaseline(L, first, n);
        int cbAttempt = 0;
    restackLanes:
        Array.Clear(_laneRun, 0, tracks + 1);
        double basisAxis = ga == 0 ? cw : cx.CH;
        double tol = LanesTolerance(in v, double.IsNaN(basisAxis) ? 0 : basisAxis);
        bool infinite = v.FlowToleranceInfinite;
        bool trackReverse = v.GridLanesTrackReverse;
        int cursor = 0;
        double extent = 0, widest = 0;
        bool dense = v.GridLanesDense;
        List<(double Lo, double Hi)>[]? occ = dense ? new List<(double, double)>[tracks] : null;
        long budgetDense = 4_000_000;
        for (int i = 0; i < n; i++)
        {
            if ((i & 255) == 255)
            {
                _token.ThrowIfCancellationRequested();
            }

            int ii = first + i;
            ref GItem it = ref L.Item[ii];
            int cursorBefore = cursor;
            if (it.LaneAuto)
            {
                int start = LanesChooseLine(L, axG, ga == 0 ? it.Span0 : it.Span1, tracks, tol, infinite, trackReverse, ref cursor);
                if (ga == 0)
                {
                    it.Pos0 = it.O0 = start;
                }
                else
                {
                    it.Pos1 = it.O1 = start;
                }

                LanesMoveSubgrid(L, in it, ga, start);
                LanesSubgridAreas(L, ii, ga);
                if (ga == 0 && it.Child >= 0 && L.Ctx[it.Child].Sub0 && !_lanesHypothetical)
                {
                    // The subgrid's origin and the inline positions of everything nested in it follow the lane it took.
                    ResolveInline(L, ii);
                    LanesResolveNested(L, it.Child);
                }
            }

            if (ga == 1 && !_lanesMeasure && RegisterItemArea(L, ii, true))
            {
                // Grid 2 section 12.1 step 3: a percentage block size, or a stretched one, resolves against the lane once the lanes are sized,
                // and an inline size that follows from it (an image's ratio) with it.
                _lanesFit = true;
                try
                {
                    ResolveInline(L, ii);
                }
                finally
                {
                    _lanesFit = false;
                }

                Box ob = _boxes.Make(it.Box);
                if (!it.Replaced && it.Child < 0 && ob.Values.IsFlowRoot && (ob.Values.Frame == FlowFrame.HorizontalTb) != (ob.Values.OwnFrame == FlowFrame.HorizontalTb))
                {
                    // An orthogonal item's height is its line length, which a percentage maximum bounds against the lane: measure it again
                    // now that the lane is known (it was measured while the lanes were still being sized).
                    MeasureItem(L, ii, it.ContentBaseline == 1, it.ContentBaseline == 2);
                }
            }

            int s = ga == 0 ? it.O0 : it.O1, sp = ga == 0 ? it.Span0 : it.Span1;
            double outer;
            if (ga == 0)
            {
                ResolveInline(L, ii);
                MeasureItem(L, ii, it.ContentBaseline == 1, it.ContentBaseline == 2);
                if (cbAttempt > 0)
                {
                    it.Shim = it.CbShim;
                }

                outer = it.MT + it.MeasH + it.Shim + it.MB;
            }
            else
            {
                if (cbxPass && cbAttempt > 0 && it.CbShim > 0)
                {
                    it.ShimX = it.CbShim;
                    ResolveInline(L, ii);
                }

                outer = it.ML + it.W + it.MR;
            }

            // The running position never decreases, but a negative margin box still pulls the next item up by its size
            // (the outer size is floored only for the extent and the alignment container).
            double outerRaw = outer;
            outer = Math.Max(0, outer);
            double pos = 0;
            for (int t = s; t < s + sp; t++)
            {
                pos = Math.Max(pos, _laneRun[t]);
            }

            bool filled = false;
            if (dense)
            {
                filled = LanesBackfill(axG, occ!, tracks, s, sp, !it.LaneAuto, outer, pos, stackGap, tol, trackReverse, ref budgetDense, out int fillLine, out double fillPos);
                if (filled)
                {
                    // Grid 3 section 4.3: the item goes into the highest empty slot of tracks of the same total size; the cursor and
                    // the running positions stay as they were.
                    if (ga == 0)
                    {
                        it.Pos0 = it.O0 = fillLine;
                        // The inline position was resolved for the lane normal placement chose; the backfilled lane has its own.
                        ResolveInline(L, ii);
                    }
                    else
                    {
                        it.Pos1 = it.O1 = fillLine;
                    }

                    LanesMoveSubgrid(L, in it, ga, fillLine);
                    LanesSubgridAreas(L, ii, ga);

                    s = fillLine;
                    pos = fillPos;
                    cursor = cursorBefore;
                }
            }

            it.CbFirst = pos == 0 && !filled;
            it.SPos = pos;
            it.SOuter = outer;
            it.SRaw = outerRaw;
            if (dense)
            {
                for (int t = s; t < s + sp; t++)
                {
                    (occ![t] ??= new List<(double, double)>()).Add((pos, pos + Math.Max(outerRaw, -stackGap)));
                }
            }

            for (int t = s; t < s + sp; t++)
            {
                // A backfilled item that reaches past a lane's running position (the lane was empty there) still pushes it on, so the
                // next item does not land on top of it.
                _laneRun[t] = filled ? Math.Max(_laneRun[t], Math.Max(pos, pos + outerRaw + stackGap)) : Math.Max(pos, pos + outerRaw + stackGap);
            }

            extent = Math.Max(extent, pos + outer);
            widest = Math.Max(widest, outer);
        }

        if ((cbPass && cbAttempt == 0 && LanesContentShims(L, first, n)) || (cbxPass && cbAttempt == 0 && LanesColumnContentShims(L, first, n)))
        {
            cbAttempt = 1;
            goto restackLanes;
        }

        if (_lanesMeasure)
        {
            _lanesExtent = extent;
            _lanesWidest = widest;
            return;
        }

        // The size of the container in the stacking axis, and the room the stacking range may be aligned in.
        double room;
        if (ga == 0)
        {
            if (double.IsNaN(cx.CH))
            {
                double h = Math.Max(double.IsNaN(cx.MinCH) ? 0 : cx.MinCH, Math.Min(double.IsNaN(cx.MaxCH) ? double.PositiveInfinity : cx.MaxCH, extent));
                cx.CH = h;
                cx.SizedH = h;
            }
            else
            {
                cx.SizedH = cx.CH;
            }

            room = cx.CH;
        }
        else
        {
            room = cw;
        }

        // Alignment containers (§6.4): an item may be aligned in the space up to the next item of each track it spans, or, for the last
        // item of a track, to the end of the container (when its size is definite) or to the end of the stacking range.
        double endOfRange = Math.Max(extent, room);
        LanesAlignmentContainers(L, first, n, tracks, ga, stackGap, endOfRange);

        // §6.3: the stacking range moves as a block by the content alignment of the stacking axis.
        AlignKind content = ga == 0 ? v.AlignContent : v.JustifyContent;
        double free = room - extent;
        double shift = 0;
        switch (content)
        {
            case AlignKind.End:
            case AlignKind.FlexEnd:
            case AlignKind.SelfEnd:
                shift = free;
                break;
            case AlignKind.Center:
            case AlignKind.SpaceAround:
            case AlignKind.SpaceEvenly:
                shift = free / 2;
                break;
        }

        if (free < 0 && (ga == 0 ? v.AlignContentOverflow : v.JustifyContentOverflow) == AlignOverflowKind.Safe)
        {
            shift = 0;
        }

        if (!double.IsFinite(shift))
        {
            shift = 0;
        }

        bool reverse = v.GridLanesFillReverse;
        double shiftFwd = shift;
        // fill-reverse stacks from the far end of the range; the range itself is placed by the physical content alignment, and with
        // no alignment it hangs from the flow start, which is the far end of the container.
        double flipBase = extent;
        if (reverse)
        {
            // flex-start and flex-end follow the flow, so they swap under fill-reverse; start and end stay physical.
            // A safe alignment that would overflow falls back to the flow start.
            bool safeOverflow = free < 0 && (ga == 0 ? v.AlignContentOverflow : v.JustifyContentOverflow) == AlignOverflowKind.Safe;
            bool unaligned = safeOverflow || content is AlignKind.Normal or AlignKind.Stretch or AlignKind.Auto or AlignKind.FlexStart;
            flipBase = extent + (unaligned ? free : content == AlignKind.FlexEnd ? 0 : shift);
            shift = 0;
        }

        axS.Count = n;
        for (int i = 0; i < n; i++)
        {
            ref GItem it = ref L.Item[first + i];
            double a0 = it.SPos + shift, a1 = it.SEnd + shift;
            if (reverse)
            {
                double edge = flipBase - it.SPos;
                (a0, a1) = (flipBase - a1, edge);
                AlignKind sa = SelfAlign(in _boxes.Make(it.Box).Values, in v, ga == 1, out _);
                if (sa is AlignKind.Normal or AlignKind.Auto && it.SRaw >= 0)
                {
                    // Without an alignment the item sits at the flow start, which fill-reverse puts at the far end of its container.
                    a0 = Math.Max(a0, a1 - it.SOuter);
                }

                if (it.SRaw < 0)
                {
                    // A margin box of negative size hangs from the edge it was stacked against: the border box ends where the
                    // bottom margin edge says, not where the floored box would.
                    a0 = a1 = edge - it.SRaw;
                }
            }

            axS.Start[i] = a0;
            axS.End[i] = a1;
            if (st == 0)
            {
                it.O0 = i;
                it.Span0 = 1;
                it.UseForceW = true;
                it.ForceW = it.W;
            }
            else
            {
                it.O1 = i;
                it.Span1 = 1;
            }
        }

        axS.Start[n] = axS.End[n] = n == 0 ? 0 : axS.End[n - 1];
        if (st == 0)
        {
            // Row lanes: the final inline position and size of each item, now that its alignment container is known.
            for (int i = 0; i < n; i++)
            {
                ref GItem it = ref L.Item[first + i];
                Box ib = _boxes.Make(it.Box);
                bool widthAuto = ib.Values.Width.Kind is LengthKind.Auto or LengthKind.Stretch || ib.Values.WidthIsIntrinsic;
                AlignKind j = SelfAlign(in ib.Values, in v, true, out _);
                it.UseForceW = !(j == AlignKind.Stretch && widthAuto);
                ResolveInline(L, first + i);
            }
        }

        if (ga == 0)
        {
            // Box Alignment 3 section 9.3: items of a lane that align on an inline-axis baseline share a group; place them again with the shims.
            MeasureColumnBaselines(L, 0, n, tracks, first);
            bool placed = false;
            for (int i = 0; i < n; i++)
            {
                ref GItem it = ref L.Item[first + i];
                if (it.JB | it.JL)
                {
                    ResolveInline(L, first + i);
                    placed = true;
                }
            }

            if (placed)
            {
                PlaceBaselineGroupsAtEnd(L, 0);
            }
        }

        if (ga == 1)
        {
            LanesRowBaselines(L, first, n, tracks);
        }

        LayoutGridItems(L, ni);
        // Gaps cover the stacking range itself (CSS Gaps 1 §3.1 with Grid 3 §6.3): the space the content alignment leaves outside it is not decorated.
        double alongEnd = extent + shiftFwd;
        _lnRangeLo = shiftFwd;
        if (reverse != (ga == 1 && cx.Rtl) || content is AlignKind.Normal or AlignKind.Stretch or AlignKind.Auto)
        {
            // Without a content alignment, or with the range reversed, the gaps keep running over the whole container (css-gaps grid-lanes 021, auto-fit-visibility-items).
            _lnRangeLo = 0;
            alongEnd = ga == 0 ? (double.IsNaN(cx.CH) ? extent + shiftFwd : Math.Max(extent + shiftFwd, cx.CH)) : cw;
        }

        RecordLanesGaps(L, first, n, tracks, ga, stackGap, shift, reverse, flipBase, alongEnd);
        ref Frame f = ref _frames[ni];
        if (ga == 0)
        {
            f.InflowEnd = f.ContentTop + extent + shiftFwd;
            f.FirstBaseline = LanesFirstBaseline(L, first, n, tracks);
        }
    }

    /// <summary>
    /// Grid 3 §3.1.1: an auto repeat whose tracks have no definite size gets its repetition count from hypothetical track sizes: the
    /// tracks are sized with every item automatically placed, no track collapsed and the listing repeated enough times for the widest
    /// span; each entry of the listing is as large as its largest copy, and that many fit the container.
    /// </summary>
    private void LanesIntrinsicRepeat(GridLevel L, int k)
    {
        ref GCtx cx = ref L.Ctx[k];
        ref readonly ComputedValues v = ref _boxes.Make(cx.Box).Values;
        int ga = cx.LaneAxis;
        GridTrackList list = ga == 0 ? v.GridTemplateColumns : v.GridTemplateRows;
        int kk = list.Auto.Length;
        if (!list.HasAutoRepeat || kk == 0 || list.IsSubgrid)
        {
            return;
        }

        bool intrinsic = false;
        for (int m = 0; m < kk; m++)
        {
            intrinsic |= list.Auto[m].Min.Kind != GridBreadthKind.Length && list.Auto[m].Max.Kind != GridBreadthKind.Length;
        }

        double size = ga == 0 ? cx.CW : cx.CH;
        if (ga == 1 && double.IsNaN(size) && !double.IsInfinity(cx.MaxCH) && !double.IsNaN(cx.MaxCH))
        {
            size = cx.MaxCH;
        }

        double avail = double.IsNaN(size) && ga == 1 && cx.MinCH > 0 ? cx.MinCH : size;
        bool coverMin = false;
        if (double.IsNaN(avail) && ga == 0)
        {
            // Grid 2 section 7.2.3.2: with an indefinite inline size, a definite max-width gives the room to fill, else a definite
            // min-width (also one carried over from min-height by a preferred aspect ratio) the least room to cover.
            ColumnRepeatBounds(in _boxes.Make(cx.Box).Values, cx.Box, out double minW, out double maxW);
            if (!double.IsNaN(maxW))
            {
                avail = maxW;
            }
            else if (!double.IsNaN(minW))
            {
                avail = minW;
                coverMin = true;
            }
        }

        if (!intrinsic || double.IsNaN(avail))
        {
            return;
        }

        int span = 1;
        for (int i = 0; i < cx.ItemCount; i++)
        {
            ref GItem it = ref L.Item[cx.FirstItem + i];
            span = Math.Max(span, ga == 0 ? it.Span0 : it.Span1);
        }

        int h = list.Head.Length, t = list.Tail.Length;
        int copies = Math.Max(2, 2 + (span - 2) / kk);
        copies = Math.Min(copies, Math.Max(1, (GridTrackList.MaxTracks - h - t) / kk));
        double gap = ga == 0 ? cx.Eff0 : cx.Eff1;
        _forcedReps = copies;
        _lanesHypothetical = true;
        double[] entry = new double[kk];
        double fixedSum = 0;
        try
        {
            ExpandTemplates(L, k);
            PlaceItems(L, k);
            SizeAxisFor(L, k, ga, double.NaN, 2, double.NaN, double.NaN);
            GridAxis ax = L.AxisOf(k, ga);
            int before = ax.Before;
            for (int i = 0; i < h; i++)
            {
                fixedSum += ax.End[before + i] - ax.Start[before + i];
            }

            for (int c = 0; c < copies; c++)
            {
                for (int m = 0; m < kk; m++)
                {
                    int idx = before + ax.AutoFrom + c * kk + m;
                    if (idx < ax.Count)
                    {
                        entry[m] = Math.Max(entry[m], ax.End[idx] - ax.Start[idx]);
                    }
                }
            }

            for (int i = 0; i < t; i++)
            {
                int idx = before + ax.AutoTo + i;
                if (idx < ax.Count)
                {
                    fixedSum += ax.End[idx] - ax.Start[idx];
                }
            }
        }
        finally
        {
            _lanesHypothetical = false;
            _forcedReps = -1;
        }

        double per = kk * gap;
        for (int m = 0; m < kk; m++)
        {
            per += entry[m];
        }

        per = Math.Max(1, per);

        double rest = avail - fixedSum - (h + t - 1) * gap;
        double r = coverMin ? Math.Ceiling(rest / per - 1e-9) : Math.Floor(rest / per);
        int reps = double.IsNaN(r) || r < 1 ? 1 : (int)Math.Min(r, GridTrackList.MaxTracks);
        reps = Math.Min(reps, Math.Max(1, (GridTrackList.MaxTracks - h - t) / kk));
        _forcedReps = reps;
        try
        {
            ExpandTemplates(L, k);
            PlaceItems(L, k);
        }
        finally
        {
            _forcedReps = -1;
        }
    }

    /// <summary>The context that owns grid item <paramref name="item"/>.</summary>
    private static int CtxOfItem(GridLevel L, int item)
    {
        for (int c = 0; c < L.CtxCount; c++)
        {
            if (item >= L.Ctx[c].FirstItem && item < L.Ctx[c].FirstItem + L.Ctx[c].ItemCount)
            {
                return c;
            }
        }

        return 0;
    }

    /// <summary>Whether subgrid context <paramref name="c"/> hangs below an automatically placed item of lanes container <paramref name="k"/>.</summary>
    private static bool LanesAutoChain(GridLevel L, int k, int c)
    {
        int top = c;
        for (int guard = 0; top != k && L.Ctx[top].Parent != k && guard < 4096; guard++)
        {
            top = L.Ctx[top].Parent;
            if (top < 0)
            {
                return false;
            }
        }

        if (top == k)
        {
            return false;
        }

        ref GCtx kc = ref L.Ctx[k];
        for (int i = 0; i < kc.ItemCount; i++)
        {
            ref GItem it = ref L.Item[kc.FirstItem + i];
            if (it.Child == top)
            {
                return it.LaneAuto;
            }
        }

        return false;
    }

    /// <summary>Whether the context is a grid lanes container whose lanes are the columns of its parent (Grid 3 §3.5, column lanes only).</summary>
    private bool IsLanesSubgrid(GridLevel L, int k)
    {
        // Every ancestor up to the lanes container is a lanes subgrid of the same lanes, so the chain shares the lanes of the root.
        for (int guard = 0; guard < 4096; guard++)
        {
            ref GCtx c = ref L.Ctx[k];
            if (!c.Sub0 || c.Sub1 || LanesGridAxis(in _boxes.Make(c.Box).Values) != 0 || !_boxes.Make(c.Box).Values.IsGridLanes)
            {
                return false;
            }

            if (c.Parent == 0)
            {
                return L.Ctx[0].LaneAxis == 0;
            }

            k = c.Parent;
        }

        return false;
    }

    /// <summary>
    /// The inline sizes of a lanes subgrid's explicitly placed items that hold nested grids, found before anything is stacked: widths come
    /// from the outside in, heights from the inside out.
    /// </summary>
    private void LanesPrepSub(GridLevel L, int k)
    {
        ref GCtx cx = ref L.Ctx[k];
        int tracks = Math.Max(1, cx.Span0);
        GridAxis names = L.AxisOf(k, 0);
        for (int i = 0; i < cx.ItemCount; i++)
        {
            int ii = cx.FirstItem + i;
            ref GItem it = ref L.Item[ii];
            if (it.Child < 0)
            {
                continue;
            }

            ref GridPlaceItem pl = ref L.Place[ii];
            GridPlacer.ResolveAxis(pl.ColStart, pl.ColEnd, tracks, names.Names, out bool def, out int pos, out int span);
            if (!def)
            {
                continue;
            }

            span = Math.Clamp(span, 1, tracks);
            it.Pos0 = Math.Clamp(pos, 0, tracks - span);
            it.O0 = cx.Off0 + it.Pos0;
            it.Span0 = span;
            ResolveInline(L, ii);
        }
    }

    /// <summary>
    /// Grid 3 §3.5: a lanes container with subgridded columns stacks its items in the lanes of its parent, as the parent stacks its own
    /// items; its height is where the stacking ends. Normal placement only: the item is put in the lane the tolerance picks.
    /// </summary>
    private void LanesStackSub(GridLevel L, int k)
    {
        ref GCtx cx = ref L.Ctx[k];
        ref readonly ComputedValues v = ref _boxes.Make(cx.Box).Values;
        int n = cx.ItemCount, first = cx.FirstItem, tracks = Math.Max(1, cx.Span0);
        GridAxis owner = L.AxisOf(cx.Owner0, 0);
        GridAxis names = L.AxisOf(k, 0);
        double gap = cx.Eff1 < 0 || double.IsNaN(cx.Eff1) ? 0 : cx.Eff1;
        if (_laneRun.Length < tracks + 1)
        {
            _laneRun = new double[Math.Max(tracks + 1, _laneRun.Length * 2)];
            _laneMp = new double[_laneRun.Length];
        }

        Array.Clear(_laneRun, 0, tracks + 1);
        double tol = LanesTolerance(in v, cx.CW);
        bool infinite = v.FlowToleranceInfinite, reverse = v.GridLanesTrackReverse;
        int cursor = 0;
        double extent = 0;
        for (int i = 0; i < n; i++)
        {
            int ii = first + i;
            ref GItem it = ref L.Item[ii];
            ref GridPlaceItem pl = ref L.Place[ii];
            GridPlacer.ResolveAxis(pl.ColStart, pl.ColEnd, tracks, names.Names, out bool def, out int pos, out int span);
            span = Math.Clamp(span, 1, tracks);
            int rel = def ? Math.Clamp(pos, 0, tracks - span) : LanesChooseLine(L, owner, span, tracks, tol, infinite, reverse, ref cursor, cx.Off0);
            it.LaneAuto = !def;
            it.Pos0 = rel;
            it.O0 = cx.Off0 + rel;
            it.Span0 = span;
            it.Pos1 = it.O1 = i;
            it.Span1 = 1;
            ResolveInline(L, ii);
            MeasureItem(L, ii, false);
            double outer = Math.Max(0, it.MT + it.MeasH + it.MB);
            double at = 0;
            for (int t = rel; t < rel + span; t++)
            {
                at = Math.Max(at, _laneRun[t]);
            }

            it.SPos = at;
            it.SOuter = outer;
            for (int t = rel; t < rel + span; t++)
            {
                _laneRun[t] = at + outer + gap;
            }

            extent = Math.Max(extent, at + outer);
        }

        ResolveHeights(in v, double.NaN, cx.BpT + cx.BpB - cx.GutB, 0, 0, cx.CW + cx.BpL + cx.BpR, cx.CW, out double specH, out double minH, out double maxH, out _);
        specH -= cx.GutB;
        minH = Math.Max(0, minH - cx.GutB);
        maxH -= cx.GutB;
        cx.CH = double.IsNaN(specH) ? Math.Max(minH, Math.Min(maxH, extent)) : specH;
        cx.SizedH = cx.CH;
        GridAxis rows = L.AxisOf(k, 1);
        rows.Ensure(n + 2);
        rows.Count = n;
        rows.Before = 0;
        for (int i = 0; i < n; i++)
        {
            ref GItem it = ref L.Item[first + i];
            rows.Start[i] = it.SPos;
            rows.End[i] = it.SPos + it.SOuter;
        }

        rows.Start[n] = rows.End[n] = n == 0 ? 0 : rows.End[n - 1];
        cx.Count1 = n;
    }

    /// <summary>
    /// Percentages of items inside a subgrid of row lanes resolve against the lane the subgrid took, so once it is chosen the subgrid
    /// is sized again against that lane (Grid 3 section 3.2).
    /// </summary>
    private void LanesSubgridAreas(GridLevel L, int ii, int ga)
    {
        int child = L.Item[ii].Child;
        if (ga != 1 || child < 0 || !L.Ctx[child].Sub1)
        {
            return;
        }

        if (L.Stack.Length < 4)
        {
            L.Stack = new int[16];
        }

        // The areas of everything nested in the subgrid that shares the rows.
        bool changed = false;
        int sp = 0;
        L.Stack[sp++] = child;
        while (sp > 0)
        {
            int c = L.Stack[--sp];
            ref GCtx sc = ref L.Ctx[c];
            for (int i = 0; i < sc.ItemCount; i++)
            {
                changed |= RegisterItemArea(L, sc.FirstItem + i, true);
            }

            for (int ch = sc.FirstChild; ch >= 0; ch = L.Ctx[ch].NextSibling)
            {
                if (L.Ctx[ch].Sub1)
                {
                    if (sp == L.Stack.Length)
                    {
                        Array.Resize(ref L.Stack, sp * 2);
                    }

                    L.Stack[sp++] = ch;
                }
            }
        }

        if (!changed)
        {
            return;
        }

        InvalidateIntrinsicSubtree(_boxes.Make(L.Item[ii].Box));
        // The subgrid's own columns were sized against the rows of the lane it was first measured in: size them again, outer
        // contexts first, so that the item's own width follows from them.
        L.Stack[sp++] = child;
        while (sp > 0)
        {
            int c = L.Stack[--sp];
            ref GCtx sc = ref L.Ctx[c];
            if (!sc.Sub0)
            {
                SizeAxisFor(L, c, 0, sc.CW, 0, double.NaN, double.NaN);
            }

            for (int i = 0; i < sc.ItemCount; i++)
            {
                ResolveInline(L, sc.FirstItem + i);
            }

            for (int ch = sc.FirstChild; ch >= 0; ch = L.Ctx[ch].NextSibling)
            {
                if (sp == L.Stack.Length)
                {
                    Array.Resize(ref L.Stack, sp * 2);
                }

                L.Stack[sp++] = ch;
            }
        }

        ResolveInline(L, ii);
    }

    /// <summary>Resolves the inline sizes and positions again of every item nested in subgrid context <paramref name="top"/>, outside in.</summary>
    private void LanesResolveNested(GridLevel L, int top)
    {
        if (L.Stack.Length < 4)
        {
            L.Stack = new int[16];
        }

        int sp = 0;
        L.Stack[sp++] = top;
        while (sp > 0)
        {
            ref GCtx cx = ref L.Ctx[L.Stack[--sp]];
            for (int j = 0; j < cx.ItemCount; j++)
            {
                int ij = cx.FirstItem + j;
                ResolveInline(L, ij);
                ref GItem x = ref L.Item[ij];
                if (x.Child >= 0 && L.Ctx[x.Child].Sub0)
                {
                    if (sp == L.Stack.Length)
                    {
                        Array.Resize(ref L.Stack, sp * 2);
                    }

                    L.Stack[sp++] = x.Child;
                }
            }
        }
    }

    /// <summary>
    /// An automatically placed subgrid learns its lane only when the stacking chooses one: the lines of everything nested in it move to
    /// that lane (Grid 3 section 3.2).
    /// </summary>
    private static void LanesMoveSubgrid(GridLevel L, in GItem moved, int ga, int start)
    {
        if (moved.Child < 0 || !(ga == 0 ? L.Ctx[moved.Child].Sub0 : L.Ctx[moved.Child].Sub1))
        {
            return;
        }

        int delta = start - (ga == 0 ? L.Ctx[moved.Child].Off0 : L.Ctx[moved.Child].Off1);
        if (delta == 0)
        {
            return;
        }

        if (L.Stack.Length < 4)
        {
            L.Stack = new int[16];
        }

        int sp = 0;
        L.Stack[sp++] = moved.Child;
        while (sp > 0)
        {
            int c = L.Stack[--sp];
            ref GCtx cx = ref L.Ctx[c];
            if (ga == 0)
            {
                cx.Off0 += delta;
            }
            else
            {
                cx.Off1 += delta;
            }

            for (int i = 0; i < cx.ItemCount; i++)
            {
                ref GItem x = ref L.Item[cx.FirstItem + i];
                if (ga == 0)
                {
                    x.O0 += delta;
                }
                else
                {
                    x.O1 += delta;
                }

                if (x.Child >= 0 && (ga == 0 ? L.Ctx[x.Child].Sub0 : L.Ctx[x.Child].Sub1))
                {
                    if (sp == L.Stack.Length)
                    {
                        Array.Resize(ref L.Stack, sp * 2);
                    }

                    L.Stack[sp++] = x.Child;
                }
            }
        }
    }

    /// <summary>
    /// The distance from the margin edge a row-lane item's baseline group is measured from to its baseline (Box Alignment 3 section 9.1:
    /// boxes stacking their blocks against the lane's share no group with the others and use the opposite edge), and the group slot.
    /// </summary>
    private double LanesBaselineMetric(ref GItem it, int track, int stride, out int slot)
    {
        bool first = it.Baseline, opp = it.Opp;
        bool atStart = first != opp;
        it.BEdge = (byte)(atStart ? 1 : 2);
        slot = (((first ? 0 : 1) + (opp ? 2 : 0)) * stride) + track;
        double synth = SynthesizedBaseline(_boxes.Make(it.Box).Values.Frame, it.MeasH);
        double bl = first ? (double.IsNaN(it.MeasBase) ? synth : it.MeasBase) : (double.IsNaN(it.MeasLastBase) ? synth : it.MeasLastBase);
        return atStart ? it.ES1 + it.MT + bl : it.MeasH - bl + it.MB + it.EE1;
    }

    /// <summary>Column lanes: marks the items whose <c>align-content</c> is a baseline value; true when there are any.</summary>
    private bool LanesPrepContentBaseline(GridLevel L, int first, int n)
    {
        bool any = false;
        for (int i = 0; i < n; i++)
        {
            ref GItem it = ref L.Item[first + i];
            Box b = _boxes.Make(it.Box);
            it.CbShim = 0;
            it.CbFirst = false;
            it.ContentBaseline = ContentBaselineOf(b, in b.Values, it.Replaced, it.Child >= 0, -1);
            // Grid 3 section 6.5: no baseline alignment in the stacking axis beyond the lane's first item; a last-baseline content
            // alignment keeps its fallback (start) there.
            if (it.ContentBaseline == 2)
            {
                it.ContentBaseline = 0;
            }

            it.Opp = OppositeBlockFlow(b.Values.Frame, b.Values.OwnFrame);
            any |= it.ContentBaseline != 0;
        }

        return any;
    }

    /// <summary>
    /// Items of a column lane that open their lane share a baseline group when they align on one (all at the stacking start, as the
    /// items of one row of a grid do). Sets each member's shim; false when nobody needs one.
    /// </summary>
    private bool LanesContentShims(GridLevel L, int first, int n)
    {
        Span<double> group = stackalloc double[4];
        group.Fill(double.NegativeInfinity);
        bool any = false;
        for (int pass = 0; pass < 2; pass++)
        {
            for (int i = 0; i < n; i++)
            {
                ref GItem it = ref L.Item[first + i];
                if (it.ContentBaseline == 0 || !it.CbFirst)
                {
                    it.CbShim = 0;
                    if (pass == 1 && it.ContentBaseline != 0)
                    {
                        it.ContentBaseline = 0;
                    }

                    continue;
                }

                bool firstB = it.ContentBaseline == 1;
                bool atStart = firstB != it.Opp;
                int slot = (firstB ? 0 : 1) + (it.Opp ? 2 : 0);
                double synth = SynthesizedBaseline(_boxes.Make(it.Box).Values.Frame, it.MeasH);
                double bl = firstB ? (double.IsNaN(it.MeasBase) ? synth : it.MeasBase) : (double.IsNaN(it.MeasLastBase) ? synth : it.MeasLastBase);
                double m = atStart ? it.MT + bl : it.MeasH - bl + it.MB;
                if (pass == 0)
                {
                    group[slot] = Math.Max(group[slot], m);
                }
                else
                {
                    double d = group[slot] - m;
                    it.CbShim = double.IsFinite(d) && d > 0 ? d : 0;
                    any |= it.CbShim > 0;
                }
            }
        }

        return any;
    }

    /// <summary>
    /// Row lanes stack their items in the inline axis, so an orthogonal item with a baseline <c>align-content</c> has its block axis along
    /// the stacking one (Box Alignment 3 §7.1). Marks those items; false when there are none.
    /// </summary>
    private bool LanesPrepColumnContentBaseline(GridLevel L, int first, int n)
    {
        bool any = false;
        for (int i = 0; i < n; i++)
        {
            ref GItem it = ref L.Item[first + i];
            Box b = _boxes.Make(it.Box);
            it.CbShim = 0;
            it.CbFirst = false;
            it.ShimX = 0;
            it.CBX = it.Child >= 0 ? (byte)0 : ContentBaselineColumnOf(b, in b.Values, it.Replaced, 1);
            if (it.CBX == 2)
            {
                // Grid 3 §6.5, as in column lanes: a last-baseline content alignment keeps its fallback along the stacking axis.
                it.CBX = 0;
            }

            any |= it.CBX != 0;
        }

        return any;
    }

    /// <summary>
    /// Items of a row lane that open their lane (at the stacking start, like the items of one column of a grid) share a baseline group
    /// when they align on one (Grid 3 §6.5, Box Alignment 3 §9.3). Sets each member's shim; false when nobody needs one.
    /// </summary>
    private bool LanesColumnContentShims(GridLevel L, int first, int n)
    {
        Span<double> group = stackalloc double[4];
        group.Fill(double.NegativeInfinity);
        bool any = false;
        for (int pass = 0; pass < 2; pass++)
        {
            for (int i = 0; i < n; i++)
            {
                ref GItem it = ref L.Item[first + i];
                if (it.CBX == 0)
                {
                    continue;
                }

                if (!it.CbFirst)
                {
                    it.CbShim = 0;
                    if (pass == 1)
                    {
                        it.CBX = 0;
                    }

                    continue;
                }

                if (pass == 0)
                {
                    double d = InlineBaselineOffset(L, first + i, ref it, out bool flowsRl, true);
                    int slot = (it.CBX == 1 ? 0 : 1) + (flowsRl ? 2 : 0);
                    it.CbShim = d;
                    it.GKey = slot;
                    group[slot] = Math.Max(group[slot], d);
                }
                else
                {
                    double d = group[it.GKey] - it.CbShim;
                    it.CbShim = double.IsFinite(d) && d > 0 ? d : 0;
                    any |= it.CbShim > 0;
                }
            }
        }

        return any;
    }

    private static void LanesGroupRows(GridLevel L, int tracks)
    {
        int stride = tracks + 1;
        if (L.GroupRow.Length < 4 * stride)
        {
            L.GroupRow = new double[Math.Max(4 * stride, L.GroupRow.Length * 2)];
        }

        Array.Fill(L.GroupRow, double.NegativeInfinity, 0, 4 * stride);
    }

    /// <summary>
    /// Lists the lane items and the items of every subgrid hanging below them in <c>BaseLeaf</c>: the items of a subgrid share baseline
    /// groups with the lane items of the lanes they fall in (Grid 3 section 3.2).
    /// </summary>
    private static int GatherLaneItems(GridLevel L, int first, int top)
    {
        int m = 0;
        for (int i = 0; i < top; i++)
        {
            AddLaneItem(L, ref m, first + i);
        }

        for (int i = 0; i < top; i++)
        {
            ref GItem it = ref L.Item[first + i];
            if (it.Child < 0 || !L.Ctx[it.Child].Sub1)
            {
                continue;
            }

            int sp = 0;
            if (L.Stack.Length < 4)
            {
                L.Stack = new int[16];
            }

            L.Stack[sp++] = it.Child;
            while (sp > 0)
            {
                ref GCtx cx = ref L.Ctx[L.Stack[--sp]];
                for (int j = 0; j < cx.ItemCount; j++)
                {
                    int ii = cx.FirstItem + j;
                    AddLaneItem(L, ref m, ii);
                    ref GItem x = ref L.Item[ii];
                    if (x.Child >= 0 && L.Ctx[x.Child].Sub1)
                    {
                        if (sp == L.Stack.Length)
                        {
                            Array.Resize(ref L.Stack, sp * 2);
                        }

                        L.Stack[sp++] = x.Child;
                    }
                }
            }
        }

        return m;
    }

    private static void AddLaneItem(GridLevel L, ref int m, int ii)
    {
        if (m == L.BaseLeaf.Length)
        {
            Array.Resize(ref L.BaseLeaf, m * 2);
        }

        L.BaseLeaf[m++] = ii;
    }

    /// <summary>
    /// Box Alignment 3 section 9.3 in row lanes: items that start in the same lane and align on their first baseline share a group, and so do
    /// those that end in the same lane on their last baseline. The lane an automatically placed item takes is known only now.
    /// </summary>
    private void LanesRowBaselines(GridLevel L, int first, int top, int tracks)
    {
        int n = GatherLaneItems(L, first, top);
        bool any = false;
        for (int i = 0; i < n; i++)
        {
            ref GItem it = ref L.Item[L.BaseLeaf[i]];
            it.Shim = 0;
            any |= (it.Baseline | it.LastB) && it.Child < 0;
        }

        if (!any)
        {
            return;
        }

        LanesGroupRows(L, tracks);
        int stride = tracks + 1;
        for (int pass = 0; pass < 2; pass++)
        {
            for (int i = 0; i < n; i++)
            {
                ref GItem it = ref L.Item[L.BaseLeaf[i]];
                int track = it.Baseline ? it.O1 : it.LastB ? LastTrack(in it, tracks) : -1;
                if (it.Child >= 0 || track < 0 || track >= tracks)
                {
                    continue;
                }

                double m = LanesBaselineMetric(ref it, track, stride, out int slot);
                if (pass == 0)
                {
                    L.GroupRow[slot] = Math.Max(L.GroupRow[slot], m);
                }
                else
                {
                    double d = L.GroupRow[slot] - m;
                    it.Shim = double.IsFinite(d) ? d : 0;
                }
            }
        }
    }

    /// <summary>Row lanes: groups the baseline-aligned entries of the sizing list by the lane they start (or end) in, assuming each lane an item could take.</summary>
    private void LanesHypotheticalGroups(GridLevel L, int total, int tracks)
    {
        LanesGroupRows(L, tracks);
        int stride = tracks + 1;
        for (int i = 0; i < total; i++)
        {
            ref GItem it = ref L.Item[L.SizeMap[i]];
            SizeItem si = L.Size[i];
            if (it.Child >= 0 || !(it.Baseline | it.LastB) || si.Start < 0 || si.End > tracks || si.End <= si.Start)
            {
                continue;
            }

            double m = LanesBaselineMetric(ref it, it.Baseline ? si.Start : si.End - 1, stride, out int slot);
            L.GroupRow[slot] = Math.Max(L.GroupRow[slot], m);
        }
    }

    private void SetEntryShim(GridLevel L, int i, int tracks)
    {
        ref GItem it = ref L.Item[L.SizeMap[i]];
        SizeItem si = L.Size[i];
        it.Shim = 0;
        if (it.Child >= 0 || !(it.Baseline | it.LastB) || si.Start < 0 || si.End > tracks || si.End <= si.Start)
        {
            return;
        }

        double m = LanesBaselineMetric(ref it, it.Baseline ? si.Start : si.End - 1, tracks + 1, out int slot);
        double d = L.GroupRow[slot] - m;
        it.Shim = double.IsFinite(d) ? d : 0;
    }

    // The highest position, over every line where the spanned tracks have the same total size as the item's, at which the item fits
    // between the items already placed (with the gap on both sides) and above where normal placement would put it.
    private static bool LanesBackfill(GridAxis ax, List<(double Lo, double Hi)>[] occ, int tracks, int s, int sp, bool fixedLine, double outer, double normalPos, double gap, double tol, bool reverse, ref long budget, out int line, out double y)
    {
        line = -1;
        y = normalPos;
        double size = ax.End[s + sp - 1] - ax.Start[s];
        double minY = double.PositiveInfinity;
        double[] bestY = new double[tracks - sp + 1];
        for (int l = 0; l + sp <= tracks; l++)
        {
            bestY[l] = double.PositiveInfinity;
            // An item with a definite line keeps it; it can only move up within its own lanes (Grid 3 §4.3).
            if ((fixedLine && l != s) || Math.Abs((ax.End[l + sp - 1] - ax.Start[l]) - size) > 1e-6)
            {
                continue;
            }

            // Candidate positions: the top, and just under each placed item of these tracks.
            for (int c = -1; ; c++)
            {
                double cand = 0;
                if (c >= 0)
                {
                    int idx = c;
                    bool found = false;
                    for (int t = l; t < l + sp && !found; t++)
                    {
                        int cnt = occ[t]?.Count ?? 0;
                        if (idx < cnt)
                        {
                            cand = occ[t]![idx].Hi + gap;
                            found = true;
                        }
                        else
                        {
                            idx -= cnt;
                        }
                    }

                    if (!found)
                    {
                        break;
                    }
                }

                if (--budget < 0)
                {
                    return false;
                }

                // A space as high as the normal position still wins when its lane comes first: "the start-most of them" (Grid 3 section 4.4).
                if (cand + 1e-6 >= bestY[l] || cand > normalPos + 1e-6 || (cand + 1e-6 >= normalPos && (reverse ? l <= s : l >= s)))
                {
                    continue;
                }

                bool ok = true;
                for (int t = l; t < l + sp && ok; t++)
                {
                    List<(double Lo, double Hi)>? list = occ[t];
                    if (list is null)
                    {
                        continue;
                    }

                    foreach ((double lo, double hi) in list)
                    {
                        if (cand < hi + gap - 1e-6 && cand + outer + gap > lo + 1e-6)
                        {
                            ok = false;
                            break;
                        }
                    }
                }

                if (ok)
                {
                    bestY[l] = cand;
                }
            }

            minY = Math.Min(minY, bestY[l]);
        }

        if (double.IsInfinity(minY))
        {
            return false;
        }

        // Normal placement's own spot is an opening too: with a flow tolerance it wins over a higher one in a later lane (Grid 3 §4.4).
        bool sOpening = bestY[s] + 1e-6 < normalPos;
        bestY[s] = Math.Min(bestY[s], normalPos);
        for (int i = 0; i + sp <= tracks; i++)
        {
            // Under track-reverse the lanes run from the last line, so the start-most space is the one with the highest line.
            int l = reverse ? tracks - sp - i : i;
            if (bestY[l] <= minY + tol + 1e-6)
            {
                if (l == s && !sOpening)
                {
                    return false;
                }

                line = l;
                y = bestY[l];
                return true;
            }
        }

        return false;
    }

    /// <summary>The first baseline of a lane item from its border box top: its own, or for a subgrid the baseline of its first row (Grid 2 §11.6).</summary>
    private double LaneItemBaseline(GridLevel L, in GItem it) => it.Child >= 0 ? GridFirstBaseline(L, it.Child, 1) : _out.BaselineOf(it.Frag);

    /// <summary>Grid 3 §6.5: the first baseline set is the highest alignment baseline among the items placed first in each track.</summary>
    private double LanesFirstBaseline(GridLevel L, int first, int n, int tracks)
    {
        if (_laneLeaf.Length < tracks)
        {
            _laneLeaf = new int[Math.Max(tracks, _laneLeaf.Length * 2)];
        }

        Array.Fill(_laneLeaf, -1, 0, tracks);
        for (int i = 0; i < n; i++)
        {
            ref GItem it = ref L.Item[first + i];
            // An item with no baseline of its own (an empty flex container, say) gives its track none; the next item in the track does.
            if (it.Frag < 0 || double.IsNaN(LaneItemBaseline(L, in it)))
            {
                continue;
            }

            for (int t = it.O0; t < Math.Min(tracks, it.O0 + it.Span0); t++)
            {
                if (_laneLeaf[t] < 0 || it.SPos < L.Item[first + _laneLeaf[t]].SPos)
                {
                    _laneLeaf[t] = i;
                }
            }
        }

        double best = double.NaN;
        for (int t = 0; t < tracks; t++)
        {
            int i = _laneLeaf[t];
            if (i < 0)
            {
                continue;
            }

            ref GItem it = ref L.Item[first + i];
            if (it.Frag < 0)
            {
                continue;
            }

            double baseline = LaneItemBaseline(L, in it);
            Rect bb = _out.BorderBoxOf(it.Frag);
            if (double.IsNaN(baseline))
            {
                continue;
            }

            double v = bb.Y + baseline;
            if (double.IsNaN(best) || v < best)
            {
                best = v;
            }
        }

        return best;
    }

    private static double LanesTolerance(in ComputedValues v, double basis)
    {
        if (v.FlowToleranceInfinite)
        {
            return double.PositiveInfinity;
        }

        Length t = v.FlowTolerance;
        double px = t.Kind switch
        {
            LengthKind.Px => t.Value,
            LengthKind.Percent or LengthKind.Calc => t.Resolve(basis),
            _ => v.FontSize,
        };
        return double.IsNaN(px) || px < 0 ? 0 : px;
    }

    /// <summary>
    /// Grid 3 §4.4 step 2: the start line, among those where the item fits and no collapsed track lies under it, whose highest running
    /// position is lowest; lines within the tolerance of it tie, and of the tied ones the first at or after the cursor wins.
    /// </summary>
    private int LanesChooseLine(GridLevel L, GridAxis ax, int span, int tracks, double tol, bool infinite, bool reverse, ref int cursor, int trackBase = 0)
    {
        span = Math.Clamp(span, 1, Math.Max(1, tracks));
        int last = tracks - span;
        double best = double.PositiveInfinity;
        bool any = false;
        for (int v = 0; v <= last; v++)
        {
            int a = reverse ? tracks - span - v : v;
            double mp = double.NegativeInfinity;
            bool blocked = false;
            for (int t = a; t < a + span; t++)
            {
                if (ax.Collapsed[trackBase + t])
                {
                    blocked = true;
                    break;
                }

                mp = Math.Max(mp, _laneRun[t]);
            }

            _laneMp[v] = blocked ? double.NaN : mp;
            if (!blocked)
            {
                any = true;
                best = Math.Min(best, mp);
            }
        }

        if (!any)
        {
            cursor = 0;
            return 0;
        }

        int pick = -1;
        for (int pass = 0; pass < 2 && pick < 0; pass++)
        {
            for (int v = pass == 0 ? cursor : 0; v <= last; v++)
            {
                double mp = _laneMp[v];
                if (!double.IsNaN(mp) && (infinite || mp <= best + tol + 1e-9))
                {
                    pick = v;
                    break;
                }
            }
        }

        if (pick < 0)
        {
            pick = 0;
        }

        cursor = pick + span;
        return reverse ? tracks - span - pick : pick;
    }

    /// <summary>
    /// Sets <see cref="GItem.SEnd"/>: where the alignment container of each item ends in the stacking axis. Items are visited once in
    /// order of position; each track remembers the last item seen in it, and a new item in that track closes the previous one's container
    /// just before itself. The work is the sum of the spans after one sort, bounded so a hostile tree cannot make it quadratic.
    /// </summary>
    private static void LanesAlignmentContainers(GridLevel L, int first, int n, int tracks, int ga, double gap, double endOfRange)
    {
        for (int i = 0; i < n; i++)
        {
            L.Item[first + i].SEnd = double.PositiveInfinity;
        }

        if (n == 0 || tracks <= 0)
        {
            return;
        }

        int[] order = new int[n];
        for (int i = 0; i < n; i++)
        {
            order[i] = i;
        }

        GItem[] items = L.Item;
        Array.Sort(order, (a, b) =>
        {
            int c = items[first + a].SPos.CompareTo(items[first + b].SPos);
            return c != 0 ? c : a.CompareTo(b);
        });

        int[] last = new int[tracks];
        Array.Fill(last, -1);
        long budget = 4_000_000;
        for (int k = 0; k < n && budget > 0; k++)
        {
            int i = order[k];
            ref GItem it = ref items[first + i];
            int s = Math.Max(0, ga == 0 ? it.O0 : it.O1), sp = ga == 0 ? it.Span0 : it.Span1;
            int e = Math.Min(tracks, s + Math.Max(sp, 1));
            budget -= Math.Max(1, e - s);
            for (int t = s; t < e; t++)
            {
                int prev = last[t];
                if (prev >= 0)
                {
                    ref GItem pi = ref items[first + prev];
                    pi.SEnd = Math.Min(pi.SEnd, Math.Max(pi.SPos + pi.SOuter, it.SPos - gap));
                }

                last[t] = i;
            }
        }

        for (int t = 0; t < tracks; t++)
        {
            if (last[t] >= 0)
            {
                ref GItem li = ref items[first + last[t]];
                li.SEnd = Math.Min(li.SEnd, Math.Max(li.SPos + li.SOuter, endOfRange));
            }
        }

        for (int i = 0; i < n; i++)
        {
            ref GItem it = ref items[first + i];
            if (double.IsInfinity(it.SEnd))
            {
                it.SEnd = it.SPos + it.SOuter;
            }
        }
    }
}
