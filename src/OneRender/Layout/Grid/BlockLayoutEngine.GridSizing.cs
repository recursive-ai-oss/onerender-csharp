using OneRender.Text;
using OneRender.Style;
using OneRender.Tree;

namespace OneRender.Layout;

public sealed partial class BlockLayoutEngine
{
    // ---- columns ----

    private void SizeAllColumns(GridLevel L)
    {
        bool intrinsicOnly = _gridIntrinsicMode != 0;
        ResetSubgridPercentGaps(L, 0);
        SizeOrthogonalOwnAxes(L);
        for (int k = 0; k < L.CtxCount; k++)
        {
            if ((++_counter & 63) == 0)
            {
                _token.ThrowIfCancellationRequested();
            }

            if (intrinsicOnly && k > 0)
            {
                break;
            }

            for (int i = 0; i < L.Ctx[k].ItemCount; i++)
            {
                ref GItem bi = ref L.Item[L.Ctx[k].FirstItem + i];
                bi.JB = bi.JL = false;
                bi.ShimX = 0;
            }

            L.ColLeaves = 0;

            if (!L.Ctx[k].Sub0)
            {
                double avail = _gridIntrinsicMode != 0 ? double.NaN : L.Ctx[k].CW;
                if (k > 0 && !double.IsNaN(avail))
                {
                    // Box Alignment 3 §8.1: a nested grid's percentage column gap, zero while its width was unknown, resolves against it now.
                    ref GCtx gc = ref L.Ctx[k];
                    Length cg = gc.Swap ? _boxes.Make(gc.Box).Values.RowGap : _boxes.Make(gc.Box).Values.ColumnGap;
                    if (cg.Kind is LengthKind.Percent or LengthKind.Calc && cg.IsPercentage)
                    {
                        gc.Gap0 = gc.Eff0 = ResolveGap(cg, avail);
                    }
                }

                SizeAxisFor(L, k, 0, avail, _gridIntrinsicMode, double.NaN, double.NaN);
            }

            if (intrinsicOnly)
            {
                break;
            }

            ref GCtx cx = ref L.Ctx[k];
            for (int i = 0; i < cx.ItemCount; i++)
            {
                ResolveInline(L, cx.FirstItem + i);
            }

            // Items of subgrids were placed before this grid knew its baseline shims: place those that take part again.
            for (int i = 0; i < L.ColLeaves; i++)
            {
                int ii = L.SizeMap[i];
                if (L.Item[ii].Ctx != k && (L.Item[ii].JB | L.Item[ii].JL))
                {
                    ResolveInline(L, ii);
                }
            }

            PlaceBaselineGroupsAtEnd(L, k);
        }
    }

    /// <summary>
    /// Grid 2 section 9.1: a subgrid whose writing mode is orthogonal to the grid and that does not share this axis sizes its own tracks here
    /// (its rows, along the grid's columns) from its items' block sizes. The grid needs that total as the subgrid's contribution, before it
    /// has sized its own columns, so the subgrid is measured first at its max-content size.
    /// </summary>
    private void SizeOrthogonalOwnAxes(GridLevel L)
    {
        for (int k = 1; k < L.CtxCount; k++)
        {
            ref GCtx cx = ref L.Ctx[k];
            cx.HasOwnExtent0 = false;
            if (!cx.Swap || cx.Sub0 || cx.LaneAxis >= 0 || L.Ctx[cx.Parent].LaneAxis >= 0)
            {
                continue;
            }

            SizeAxisFor(L, k, 0, double.NaN, 2, double.NaN, double.NaN);
            GridAxis own = L.AxisOf(k, 0);
            L.Ctx[k].OwnExtent0 = own.Count == 0 ? 0 : own.End[own.Count - 1];
            L.Ctx[k].HasOwnExtent0 = true;
        }
    }

    // ---- rows ----

    private void SizeAllRows(GridLevel L)
    {
        if (_gridIntrinsicMode != 0)
        {
            return;
        }

        ResetSubgridPercentGaps(L, 1);
        for (int k = L.CtxCount - 1; k >= 0; k--)
        {
            if ((++_counter & 63) == 0)
            {
                _token.ThrowIfCancellationRequested();
            }

            if (L.Ctx[k].Sub1)
            {
                continue;
            }

            SizeRowsOf(L, k, definiteHeight: false);
        }
    }

    private void SizeRowsOf(GridLevel L, int k, bool definiteHeight)
    {
        ref GCtx cx = ref L.Ctx[k];
        Box b = _boxes.Make(cx.Box);
        ref readonly ComputedValues v = ref b.Values;
        if (k > 0 && !definiteHeight)
        {
            // A nested subgrid's own height: its box width is known, its height is `height` or its rows' total.
            double pv = cx.BpT + cx.BpB - cx.GutB;
            ResolveHeights(in v, double.NaN, pv, 0, 0, cx.CW + cx.BpL + cx.BpR, cx.CW, out double specH, out double minH, out double maxH, out _);
            // CSS Overflow 3 §3: a bar takes its room out of the specified size.
            cx.CH = specH - cx.GutB;
            cx.MinCH = Math.Max(0, minH - cx.GutB);
            cx.MaxCH = maxH - cx.GutB;
        }

        double min = cx.MinCH > 0 ? cx.MinCH : double.NaN;
        double max = double.IsPositiveInfinity(cx.MaxCH) ? double.NaN : cx.MaxCH;
        double avail = cx.CH;
        bool hasPercent = false;
        GridTrackList list = LogicalAxis(in cx, 1) == 0 ? v.GridTemplateColumns : v.GridTemplateRows;
        if (double.IsNaN(avail))
        {
            hasPercent = HasPercentTrack(list, LogicalAxis(in cx, 1) == 0 ? v.GridAutoColumns : v.GridAutoRows);
        }

        int mode = double.IsNaN(avail) ? 2 : 0;
        SizeAxisFor(L, k, 1, avail, mode, min, max);
        GridAxis ax = L.AxisOf(k, 1);
        double total = ax.Count == 0 ? 0 : ax.End[ax.Count - 1];
        if (double.IsNaN(cx.CH))
        {
            // Flexible rows cut to the minimum or maximum height give the container that height, though they may not fill it (Grid 2 §12.7).
            double foundHeight = cx.LaneAxis >= 0 ? double.NaN : _sizer.ClampedSize;
            double h = double.IsNaN(foundHeight) ? total : foundHeight;
            bool percentGap = k == 0 && cx.Eff1 >= 0 && v.RowGap.Kind is LengthKind.Percent or LengthKind.Calc && v.RowGap.IsPercentage;
            if (percentGap)
            {
                hasPercent = true;
            }

            if (!hasPercent)
            {
                // Flexible rows whose factors add up to less than one fill only that fraction of a definite height: with the height just
                // found, the rows are sized again as against a definite container (Grid 2 §12.7, the same result as for columns).
                double flexSum = 0;
                for (int t = 0; t < ax.Count; t++)
                {
                    if (ax.MaxKind[t] == TrackKind.Flex && !ax.Collapsed[t])
                    {
                        flexSum += ax.Flex[t];
                    }
                }

                hasPercent = flexSum > 0 && flexSum < 1;
            }

            if (hasPercent)
            {
                // Percentages in row sizes were treated as auto to find the height; now they resolve against it (Grid 2 §7.2.1).
                h = Math.Max(min is var m && !double.IsNaN(m) ? m : 0, Math.Min(double.IsNaN(max) ? double.PositiveInfinity : max, h));
                if (percentGap)
                {
                    // Box Alignment 3 §8.1: the percentage gap resolves against the content box once its height is known.
                    cx.Eff1 = ResolveGap(v.RowGap, h);
                }

                // Grid 2 §7.2.1: the container's height was found with the percentages treated as auto; resolving them against it
                // may shrink the rows (they then sit in a container that keeps the height found).
                foundHeight = h;

                SizeAxisFor(L, k, 1, h, 0, min, max);
                total = ax.Count == 0 ? 0 : ax.End[ax.Count - 1];
            }

            // The container keeps the height found with the gap counted as zero; the rows then overflow by the gap that resolved against it.
            cx.SizedH = Math.Max(double.IsNaN(min) ? 0 : min, Math.Min(double.IsNaN(max) ? double.PositiveInfinity : max, double.IsNaN(foundHeight) ? total : foundHeight));
            cx.CH = cx.SizedH;
            if (!hasPercent && Math.Abs(cx.SizedH - total) > 1e-6)
            {
                // The container was clamped by min-/max-height: align the rows inside the clamped size.
                AlignTracks(ax, in v, LogicalAxis(in cx, 1), cx.SizedH, false);
            }
        }
        else
        {
            cx.SizedH = cx.CH;
        }
    }

    private static bool HasPercentTrack(GridTrackList list, GridTrackSize[] auto)
    {
        static bool P(in GridTrackSize t) =>
            t.Min.Kind == GridBreadthKind.Length && t.Min.Length.IsPercentage || t.Max.Kind == GridBreadthKind.Length && t.Max.Length.IsPercentage
            || t.Max.Kind == GridBreadthKind.FitContent && t.Max.Length.IsPercentage;

        foreach (GridTrackSize t in list.Head)
        {
            if (P(in t))
            {
                return true;
            }
        }

        foreach (GridTrackSize t in list.Auto)
        {
            if (P(in t))
            {
                return true;
            }
        }

        foreach (GridTrackSize t in list.Tail)
        {
            if (P(in t))
            {
                return true;
            }
        }

        foreach (GridTrackSize t in auto)
        {
            if (P(in t))
            {
                return true;
            }
        }

        return false;
    }

    // ---- one axis ----

    private void SizeAxisFor(GridLevel L, int k, int a, double available, int mode, double containerMin, double containerMax)
    {
        ref GCtx cx = ref L.Ctx[k];
        if (cx.LaneAxis == a)
        {
            SizeLanesGridAxis(L, k, a, available, mode, containerMin, containerMax);
            return;
        }

        Box b = _boxes.Make(cx.Box);
        ref readonly ComputedValues v = ref b.Values;
        GridAxis ax = L.AxisOf(k, a);
        int n = a == 0 ? cx.Count0 : cx.Count1;
        ax.Count = n;
        ax.Ensure(n + 1);
        int leaves = GatherLeaves(L, k, a);
        BuildTracks(L, k, a, available, leaves);
        if (a == 1)
        {
            MeasureRowItems(L, k, leaves, n);
        }
        else
        {
            MeasureColumnBaselines(L, k, leaves, n);
            L.ColLeaves = leaves;
        }

        int total = leaves + L.PlaceholderCount;
        if (L.Size.Length < total)
        {
            Array.Resize(ref L.Size, Math.Max(total, L.Size.Length * 2));
        }

        Span<SizeItem> items = L.Size.AsSpan(0, total);
        for (int i = 0; i < leaves; i++)
        {
            if ((i & 255) == 255)
            {
                _token.ThrowIfCancellationRequested();
            }

            ref SizeItem si = ref L.Size[i];
            int ii = L.SizeMap[i];
            if (a == 0)
            {
                ColumnContribution(L, ii, ref si, ax);
            }
            else
            {
                RowContribution(L, ii, ref si, ax);
            }
        }

        for (int i = 0; i < L.PlaceholderCount; i++)
        {
            L.Size[leaves + i] = L.Placeholder[i];
        }

        AlignKind jc = LogicalAxis(in cx, a) == 0 ? v.JustifyContent : v.AlignContent;
        bool stretchAuto = jc is AlignKind.Normal or AlignKind.Stretch;
        _sizer.Size(ax, items, available, mode == 0 && double.IsNaN(available) ? 2 : mode, containerMin, containerMax, stretchAuto);
        if (_sizer.HitLimit)
        {
            GridDiagnostic("grid track sizing reached its work limit; some spanning items were ignored");
        }

        double inner = available;
        if (double.IsNaN(inner))
        {
            inner = double.NaN;
        }

        AlignTracks(ax, in v, LogicalAxis(in cx, a), inner, false);
        _ = containerMin;
    }

    /// <summary>
    /// Measures the block size of every item the rows must accommodate and finds the shims that line up baseline-aligned items
    /// in the same first row (Grid 2 §11.5, Box Alignment 3 §9).
    /// </summary>
    private void MeasureRowItems(GridLevel L, int k, int leaves, int tracks)
    {
        if (L.GroupBase.Length < tracks + 1)
        {
            L.GroupBase = new double[Math.Max(tracks + 1, L.GroupBase.Length * 2)];
        }

        bool anyBaseline = false;
        for (int i = 0; i < leaves; i++)
        {
            ref GItem it = ref L.Item[L.SizeMap[i]];
            Box b = _boxes.Make(it.Box);
            AlignKind al = SelfAlignIn(L, it.Ctx, in b.Values, false, out AlignOverflowKind ao);
            it.A = al;
            it.AO = ao;
            // Box Alignment 3 §9.3 and Grid 2 §6.3: an item whose block size is a percentage of an intrinsically sized track depends on that
            // track, and the track on its baseline: the cycle is cut by the item taking its fallback alignment instead.
            bool cyclic = b.Values.Height.IsPercentage && SpansIntrinsicRow(L, k, in it);
            // Grid 2 section 10.2: auto margins take the free space before alignment does, so such an item shares no baseline.
            bool autoMargin = b.Values.MarginTop.IsAuto || b.Values.MarginBottom.IsAuto;
            it.Baseline = al == AlignKind.Baseline && !cyclic && !autoMargin;
            it.LastB = al == AlignKind.LastBaseline && L.Ctx[k].LaneAxis < 0 && !cyclic && !autoMargin;
            it.Opp = OppositeBlockFlow(b.Values.Frame, b.Values.OwnFrame);
            it.BEdge = 0;
            it.ContentBaseline = cyclic ? (byte)0 : ContentBaselineOf(b, in b.Values, it.Replaced, it.Child >= 0, L.Ctx[k].LaneAxis);
            bool cbFirst = it.ContentBaseline == 1, cbLast = it.ContentBaseline == 2;
            anyBaseline |= it.Baseline | it.LastB | cbFirst | cbLast;
            MeasureItem(L, L.SizeMap[i], it.Baseline | cbFirst, it.LastB | cbLast);
        }

        if (!anyBaseline)
        {
            return;
        }

        // Box Alignment 3 §9.3: items that start in the same row and align on their first baseline share a group, and so do those that
        // end in the same row and align on their last baseline. Boxes that stack their blocks against the grid's share no group with the
        // others, and their first baseline falls back to the end of the track (§9.1), their last to the start. Each item is moved so the
        // baselines of its group line up; the room that takes counts toward the row's size (Grid 2 §11.5).
        int stride = tracks + 1;
        if (L.GroupRow.Length < 4 * stride)
        {
            L.GroupRow = new double[Math.Max(4 * stride, L.GroupRow.Length * 2)];
        }

        Array.Fill(L.GroupRow, double.NegativeInfinity, 0, 4 * stride);
        for (int pass = 0; pass < 2; pass++)
        {
            for (int i = 0; i < leaves; i++)
            {
                ref GItem it = ref L.Item[L.SizeMap[i]];
                it.BEdge = 0;
                bool first = it.Baseline || it.ContentBaseline == 1;
                bool lastB = it.LastB || it.ContentBaseline == 2;
                int track = first ? it.O1 : lastB ? LastTrack(in it, tracks) : -1;
                if (track < 0 || track >= tracks)
                {
                    continue;
                }

                bool opp = it.Opp;
                // Items stacking against the grid use the baseline from the other side of the box.
                bool atStart = first != opp;
                it.BEdge = (byte)(atStart ? 1 : 2);
                // Box Alignment 3 §9.2: the same preference in the same block flow direction, or the opposite preference in the opposite
                // direction, share a group: the boxes that line up from the same side of the track.
                int slot = (atStart ? 0 : 1) * stride + track;
                double m;
                double synth = SynthesizedBaseline(_boxes.Make(it.Box).Values.Frame, it.MeasH);
                if (first)
                {
                    double bl = double.IsNaN(it.MeasBase) ? synth : it.MeasBase;
                    m = atStart ? it.ES1 + it.MT + bl : it.MeasH - bl + it.MB + it.EE1;
                }
                else
                {
                    double bl = double.IsNaN(it.MeasLastBase) ? synth : it.MeasLastBase;
                    m = atStart ? it.ES1 + it.MT + bl : it.MeasH - bl + it.MB + it.EE1;
                }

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

    /// <summary>
    /// Box Alignment 3 §7.1: <c>align-content</c> of a block container that is a baseline value (1 first, 2 last), for the items that are
    /// ordinary block containers; replaced items, subgrids and boxes with their own tracks have no content to align that way.
    /// </summary>
    private static bool SpansIntrinsicColumn(GridLevel L, in GItem it)
    {
        GridAxis ax = L.AxisOf(L.Ctx[it.Ctx].Owner0, 0);
        int end = Math.Min(it.O0 + Math.Max(it.Span0, 1), ax.Count);
        for (int t = Math.Max(it.O0, 0); t < end; t++)
        {
            if (ax.MaxKind[t] != TrackKind.Fixed)
            {
                return true;
            }
        }

        return false;
    }

    private static bool SpansIntrinsicRow(GridLevel L, int k, in GItem it)
    {
        GridAxis ax = L.AxisOf(L.Ctx[k].Owner1, 1);
        int end = Math.Min(it.O1 + Math.Max(it.Span1, 1), ax.Count);
        for (int t = Math.Max(it.O1, 0); t < end; t++)
        {
            if (ax.MaxKind[t] != TrackKind.Fixed)
            {
                return true;
            }
        }

        return false;
    }

    private static byte ContentBaselineOf(Box b, in ComputedValues v, bool replaced, bool subgrid, int laneAxis)
    {
        if (replaced || subgrid || laneAxis >= 0 || b.Kind != BoxKind.Container || b.Context is not (FormattingContext.Block or FormattingContext.FlowRoot))
        {
            return 0;
        }

        if ((v.Frame == FlowFrame.HorizontalTb) != (v.OwnFrame == FlowFrame.HorizontalTb))
        {
            // An orthogonal box takes the baseline position itself (see SelfAlignIn); its content is not shifted.
            return 0;
        }

        return v.AlignContent == AlignKind.Baseline ? (byte)1 : v.AlignContent == AlignKind.LastBaseline ? (byte)2 : (byte)0;
    }

    /// <summary>
    /// Box Alignment 3 §7.1 and §9.3 in the column axis: the baseline kind (1 first, 2 last, 0 none) of the <c>align-content</c> of an
    /// ordinary block container whose block axis runs along the grid's inline axis, so that its content is what lines up across a column.
    /// </summary>
    private static byte ContentBaselineColumnOf(Box b, in ComputedValues v, bool replaced, int laneAxis)
    {
        if (replaced || laneAxis == 0 || b.Kind != BoxKind.Container || b.Context is not (FormattingContext.Block or FormattingContext.FlowRoot)
            || (v.Frame == FlowFrame.HorizontalTb) == (v.OwnFrame == FlowFrame.HorizontalTb))
        {
            return 0;
        }

        return v.AlignContent == AlignKind.Baseline ? (byte)1 : v.AlignContent == AlignKind.LastBaseline ? (byte)2 : (byte)0;
    }

    /// <summary>
    /// A box with no baseline of its own in the block axis takes its border box's line-under edge (Box Alignment 3 §9.1). Sideways text
    /// has its under side on the left, so in a frame whose blocks stack from the left that edge is the block start, and in the others the end.
    /// </summary>
    private static double SynthesizedBaseline(FlowFrame frame, double height) => frame == FlowFrame.VerticalLr ? 0 : height;

    private static int LastTrack(in GItem it, int tracks)
    {
        int e = it.O1 + Math.Max(it.Span1, 1) - 1;
        return it.O1 >= 0 && e < tracks ? e : -1;
    }

    // Set while the columns of a grid line up both vertical-lr and vertical-rl boxes on baselines: both then keep their central one.
    private bool _centralColumnGroups;

    /// <summary>
    /// Finds the shims that line up items aligned on a baseline in the inline axis (Box Alignment 3 §9.2, §9.3). Items in the same
    /// column share a group. A box in a block flow orthogonal to the grid's has a baseline running across the axis, and a parallel box has
    /// none, so it takes its start (or end) margin edge as the baseline.
    /// </summary>
    private void MeasureColumnBaselines(GridLevel L, int k, int leaves, int tracks, int direct = -1)
    {
        bool any = false;
        _centralColumnGroups = false;
        for (int i = 0; i < leaves; i++)
        {
            ref GItem it = ref L.Item[direct >= 0 ? direct + i : L.SizeMap[i]];
            it.ShimX = 0;
            it.JB = false;
            it.JL = false;
            it.CBX = 0;
            if (L.Ctx[it.Ctx].LaneAxis == 1 || it.Child >= 0)
            {
                continue;
            }

            Box ib = _boxes.Make(it.Box);
            AlignKind j = SelfAlignIn(L, it.Ctx, in ib.Values, true, out _);
            // As in the row axis: a percentage width against an intrinsically sized column depends on the column, so the item takes
            // its fallback alignment rather than feed the column through its baseline group (Box Alignment 3 §9.3).
            bool cyclic = ib.Values.Width.IsPercentage && SpansIntrinsicColumn(L, it);
            it.JB = j == AlignKind.Baseline && !cyclic;
            it.JL = j == AlignKind.LastBaseline && !cyclic;
            it.CBX = ContentBaselineColumnOf(ib, in ib.Values, it.Replaced, L.Ctx[it.Ctx].LaneAxis);
            any |= it.JB | it.JL | (it.CBX != 0);
            _centralColumnGroups |= L.Ctx[0].LaneAxis < 0 && (it.JB | it.JL) && ib.Values.OwnFrame == FlowFrame.VerticalLr && InlineWorker.CentralBaseline(in ib.Values);
        }

        if (!any)
        {
            return;
        }

        // Two groups per track: boxes whose blocks flow left to right and those whose blocks flow right to left share no baseline of
        // the same preference (Box Alignment 3 §9.2). A parallel box counts as flowing with the grid's direction (§9.1).
        // The groups of content baselines (align-content) are separate from those of self baselines, in the upper half of the slots.
        int half = 2 * (tracks + 1);
        int slots = 2 * half;
        if (L.GroupBase.Length < slots)
        {
            L.GroupBase = new double[Math.Max(slots, L.GroupBase.Length * 2)];
        }

        if (L.GroupBaseLast.Length < slots)
        {
            L.GroupBaseLast = new double[L.GroupBase.Length];
        }

        Array.Fill(L.GroupBase, double.NegativeInfinity, 0, slots);
        Array.Fill(L.GroupBaseLast, double.NegativeInfinity, 0, slots);
        for (int pass = 0; pass < 2; pass++)
        {
            for (int i = 0; i < leaves; i++)
            {
                ref GItem it = ref L.Item[direct >= 0 ? direct + i : L.SizeMap[i]];
                bool content = it.CBX != 0;
                if (!(it.JB | it.JL | content))
                {
                    continue;
                }

                bool firstPref = content ? it.CBX == 1 : it.JB;
                int key = firstPref ? it.O0 : it.O0 + Math.Max(it.Span0, 1) - 1;
                if (key < 0 || key >= tracks)
                {
                    it.JB = it.JL = false;
                    it.CBX = 0;
                    continue;
                }

                double d = InlineBaselineOffset(L, direct >= 0 ? direct + i : L.SizeMap[i], ref it, out bool flowsRl, content);
                if (content)
                {
                    key = key * 2 + (flowsRl ? 1 : 0);
                    // Box Alignment 3 §9.3: the padding that lines the baselines up sits on the box's block-start side (first baseline) or
                    // block-end side (last).
                    key += half;
                    it.GKey = -1;
                    double[] cg = firstPref ? L.GroupBase : L.GroupBaseLast;
                    if (pass == 0)
                    {
                        cg[key] = Math.Max(cg[key], d);
                    }
                    else
                    {
                        it.ShimX = double.IsFinite(cg[key] - d) ? cg[key] - d : 0;
                    }

                    continue;
                }

                // Box Alignment 3 §9.2: the group is the boxes that line up from the same side. It is placed by the fallback alignment of
                // its boxes, in physical terms (§9.3): a box that flows against the grid's inline direction starts on the opposite side, so
                // its first-baseline group goes to the end, with the last-baseline group of the boxes that flow with the grid.
                it.GEnd = EndsGroup(it.JB, flowsRl, RtlOf(L, ref it));
                // The group is keyed by the physical side, which subgrids of another direction agree on.
                bool lanes = L.Ctx[0].LaneAxis >= 0;
                key = key * 2 + ((lanes ? flowsRl : it.GEnd != RtlOf(L, ref it)) ? 1 : 0);
                it.GKey = key;
                if (it.JB && IsParallelVerticalLtr(L, ref it))
                {
                    // The baseline is the border box's bottom edge: its distance from the start margin edge is the margin box's
                    // max-content extent less the end margin.
                    Contribution(_boxes.Make(it.Box), out double minC, out double maxC);
                    // In columns of a fixed size the box fits its content into its area, and its edge is where that leaves it.
                    if (FixedColumnsOf(L, it, out double room))
                    {
                        ref readonly ComputedValues iv = ref _boxes.Make(it.Box).Values;
                        maxC = iv.Width.Kind == LengthKind.Percent
                            ? iv.Width.Resolve(room) + MarginPx(iv.MarginLeft, room) + MarginPx(iv.MarginRight, room)
                            : Math.Min(maxC, Math.Max(minC, room));
                    }

                    d = Math.Max(0, maxC + it.ES0 - MarginPx(_boxes.Make(it.Box).Values.MarginRight, 0));
                }

                double[] g = lanes && !it.JB ? L.GroupBaseLast : L.GroupBase;
                if (pass == 0)
                {
                    g[key] = Math.Max(g[key], d);
                }
                else
                {
                    it.ShimX = double.IsFinite(g[key] - d) ? g[key] - d : 0;
                }
            }
        }
    }

    // Writing Modes 4 and Box Alignment 3 section 9.1: a box parallel to a vertical grid has no baseline along the grid's inline axis, which
    // runs down the page; the axis-compatible writing mode is horizontal-tb, so the alphabetic baseline is the bottom edge.
    private bool IsParallelVerticalLtr(GridLevel L, ref GItem it)
    {
        ref GCtx cx = ref L.Ctx[it.Ctx];
        if (cx.Swap || cx.Rtl)
        {
            return false;
        }

        ref readonly ComputedValues v = ref _boxes.Make(it.Box).Values;
        return !v.IsFlowRoot && v.OwnFrame != FlowFrame.HorizontalTb;
    }

    /// <summary>The distance from an item's start (first baseline) or end (last baseline) margin edge to its baseline in the inline axis.</summary>
    private double InlineBaselineOffset(GridLevel L, int ii, ref GItem it, out bool flowsRl, bool content = false)
    {
        bool last = content ? it.CBX == 2 : it.JL;
        ref GCtx cx = ref L.Ctx[it.Ctx];
        Box b = _boxes.Make(it.Box);
        ref readonly ComputedValues v = ref b.Values;
        double basis = double.IsNaN(cx.CW) ? 0 : cx.CW;
        bool rtl = cx.Sub0 ? L.Ctx[cx.Owner0].Rtl : cx.Rtl;
        double mL = MarginPx(v.MarginLeft, basis), mR = MarginPx(v.MarginRight, basis);
        double mStart = (rtl ? mR : mL) + it.ES0, mEnd = (rtl ? mL : mR) + it.EE0;
        flowsRl = rtl;
        bool lanes = L.Ctx[0].LaneAxis >= 0;
        if (!v.IsFlowRoot || (v.Frame == FlowFrame.HorizontalTb) == (v.OwnFrame == FlowFrame.HorizontalTb))
        {
            return (content || lanes ? last : EndsGroup(it.JB, rtl, rtl)) ? mEnd : mStart;
        }

        // A horizontal box in a vertical grid has its block axis along the grid's inline axis, so its ordinary first baseline counts, from its top.
        bool inVertical = v.OwnFrame == FlowFrame.HorizontalTb;
        flowsRl = inVertical ? rtl != (v.Frame == FlowFrame.SidewaysLr) : v.OwnFrame != FlowFrame.VerticalLr;

        // Orthogonal box: lay it out at the line length its rows give, and read where its first baseline falls across its width.
        if (!FixedRowsOf(L, ii, out double lineLength))
        {
            lineLength = double.NaN;
        }

        double ph = FixedPadding(b.Index, in v);
        bool trueLast = last;
        _measureRootLast = trueLast;
        MeasureFlowRoot(b, _out.Count == 0 ? default : _out.Root, in v, double.NaN, lineLength, ph, 0, double.NaN, double.NaN, out double fw, out _);
        _measureRootLast = false;
        double bl = trueLast ? _measuredRootLastBaseline : _measuredRootBaseline;
        // A vertical box with no line of its own has its first baseline synthesized on its line-under edge, the left one in both vertical-rl
        // and vertical-lr (Box Alignment 3 §9.1): where its group sits at the end of the track, that is a whole box width from the end.
        bool synthesized = double.IsNaN(bl) && it.JB && !content && !lanes && !inVertical && EndsGroup(true, flowsRl, rtl);
        if ((double.IsNaN(bl) && !synthesized) || !double.IsFinite(fw))
        {
            return last ? mEnd : mStart;
        }

        double borderW = Math.Max(0, fw) + ph;
        if (!content && !inVertical && !it.JL && v.OwnFrame == FlowFrame.VerticalRl && InlineWorker.CentralBaseline(in v) && L.Ctx[it.Ctx].LaneAxis >= 0
            && fw > 1.5 * PlaceholderInlineLayout.LineHeight(in v))
        {
            // In lanes, a vertical-rl box of several lines of mixed text shares no first baseline with the horizontal axis it is aligned
            // in: the lanes tests expect it where a flex container puts such a box with a synthesized baseline, flush with the start
            // edge. A single line keeps its alphabetic baseline, as in a plain grid.
            return mStart;
        }

        if (InlineWorker.CentralBaseline(in v) && !_measuredRootEmpty && v.OwnFrame != FlowFrame.VerticalLr && !_centralColumnGroups)
        {
            // A vertical-rl box with mixed or upright text sits on its central baseline, but the grid's context is horizontal, so the
            // boxes align on the alphabetic one: it lies half the difference of ascent and descent beyond the middle of the line, away
            // from the block start (CSS Inline 3 §3.2, Box Alignment 3 §9.2). A vertical-lr box keeps its central baseline: the
            // grid-self-baseline-changes-grid-area-size tests only line up that way.
            FontMetricsInfo fm = _fonts.GetMetrics(in v);
            bl += (Math.Round(fm.Ascent, MidpointRounding.AwayFromZero) - Math.Round(fm.Descent, MidpointRounding.AwayFromZero)) / 2;
        }

        if (content)
        {
            // The distance from the box's block-start (first baseline) or block-end (last) margin edge to the baseline. The box's block
            // start is its inline start when its flow runs with the grid's inline direction.
            bool with = flowsRl == rtl;
            return last ? (with ? mEnd : mStart) + borderW - bl : (with ? mStart : mEnd) + bl;
        }

        double fromLeft = synthesized ? 0 : inVertical ? (v.Frame == FlowFrame.SidewaysLr ? borderW - bl : bl) : v.OwnFrame == FlowFrame.VerticalLr ? bl : borderW - bl;
        double fromStart = rtl ? borderW - fromLeft : fromLeft;
        // The distance is measured from the side the box's group lines up on.
        return (lanes ? it.JL && flowsRl == rtl : EndsGroup(it.JB, flowsRl, rtl)) ? mEnd + borderW - fromStart : mStart + fromStart;
    }

    // Whether a box's baseline group sits at the end of its track: first baselines of boxes that flow against the grid, last of those with it.
    private static bool EndsGroup(bool first, bool flowsRl, bool rtl) => first ? flowsRl != rtl : flowsRl == rtl;

    private static bool RtlOf(GridLevel L, ref GItem it)
    {
        ref GCtx cx = ref L.Ctx[it.Ctx];
        return cx.Sub0 ? L.Ctx[cx.Owner0].Rtl : cx.Rtl;
    }

    /// <summary>Moves each inline-axis baseline group whose fallback alignment is the end of its track to the end (Box Alignment 3 §9.3).</summary>
    private static void PlaceBaselineGroupsAtEnd(GridLevel L, int k)
    {
        ref GCtx cx = ref L.Ctx[k];
        bool any = false;
        for (int i = 0; i < cx.ItemCount && !any; i++)
        {
            ref GItem it = ref L.Item[cx.FirstItem + i];
            any = (it.JB | it.JL) && it.GEnd;
        }

        if (!any)
        {
            return;
        }

        GridAxis ax = L.AxisOf(cx.Owner0, 0);
        int slots = 2 * (ax.Count + 1);
        if (L.GroupBase.Length < slots)
        {
            L.GroupBase = new double[Math.Max(slots, L.GroupBase.Length * 2)];
        }

        Array.Fill(L.GroupBase, double.NegativeInfinity, 0, slots);
        for (int pass = 0; pass < 2; pass++)
        {
            for (int i = 0; i < cx.ItemCount; i++)
            {
                ref GItem it = ref L.Item[cx.FirstItem + i];
                if (!((it.JB | it.JL) && it.GEnd) || it.GKey < 0 || it.GKey >= slots)
                {
                    continue;
                }

                bool rtl = RtlOf(L, ref it);
                double right = it.X + it.W + (rtl ? it.ML : it.MR) + it.EE0;
                if (pass == 0)
                {
                    L.GroupBase[it.GKey] = Math.Max(L.GroupBase[it.GKey], right);
                    continue;
                }

                int last = Math.Min(Math.Max(it.O0 + it.Span0, 1), ax.Count) - 1;
                double areaEnd = ax.End[last];
                double room = areaEnd - L.GroupBase[it.GKey];
                if (room != 0 && !(it.JO == AlignOverflowKind.Safe && room < 0))
                {
                    it.X += room;
                }
            }
        }
    }

    /// <summary>Collects the items whose sizes the axis of grid <paramref name="k"/> must accommodate, subgridded items' children included (Grid 2 §12.1).</summary>
    private static int GatherLeaves(GridLevel L, int k, int a)
    {
        int n = 0;
        int sp = 0;
        L.PlaceholderCount = 0;
        if (L.Stack.Length < 4)
        {
            L.Stack = new int[16];
        }

        L.Stack[sp++] = k;
        while (sp > 0)
        {
            int c = L.Stack[--sp];
            ref GCtx cx = ref L.Ctx[c];
            for (int i = 0; i < cx.ItemCount; i++)
            {
                int ii = cx.FirstItem + i;
                ref GItem it = ref L.Item[ii];
                if (c != k)
                {
                    ComputeExtras(L, c, k, ii, a);
                }
                else if (a == 0)
                {
                    it.ES0 = it.EE0 = 0;
                }
                else
                {
                    it.ES1 = it.EE1 = 0;
                }

                if (it.Child >= 0 && (a == 0 ? L.Ctx[it.Child].Sub0 : L.Ctx[it.Child].Sub1))
                {
                    continue;
                }

                if (n >= L.Size.Length || n >= L.SizeMap.Length)
                {
                    // The two arrays are resized independently elsewhere (order sorting borrows the size array), so grow both.
                    int size = Math.Max(16, n * 2);
                    Array.Resize(ref L.Size, size);
                    Array.Resize(ref L.SizeMap, size);
                }

                int s = a == 0 ? it.O0 : it.O1;
                int span = a == 0 ? it.Span0 : it.Span1;
                L.Size[n] = new SizeItem { Start = s, End = s + span };
                L.SizeMap[n] = ii;
                n++;
            }

            if (c != k)
            {
                AddEdgePlaceholders(L, c, k, a);
            }

            for (int m = cx.FirstChild; m >= 0; m = L.Ctx[m].NextSibling)
            {
                if (a == 0 ? L.Ctx[m].Sub0 : L.Ctx[m].Sub1)
                {
                    if (sp == L.Stack.Length)
                    {
                        Array.Resize(ref L.Stack, sp * 2);
                    }

                    L.Stack[sp++] = m;
                }
            }
        }

        return n;
    }

    /// <summary>
    /// Grid 2 §9 (subgrid edge placeholders): a subgrid with no item on one of its edges still makes room, in the track at that edge, for
    /// its own and its ancestors' margin, border and padding there, as an empty item would.
    /// </summary>
    private static void AddEdgePlaceholders(GridLevel L, int c, int owner, int a)
    {
        ref GCtx x = ref L.Ctx[c];
        int span = a == 0 ? x.Span0 : x.Span1;
        if (span <= 0)
        {
            return;
        }

        bool atStart = false, atEnd = false;
        for (int i = 0; i < x.ItemCount; i++)
        {
            ref GItem it = ref L.Item[x.FirstItem + i];
            int pos = a == 0 ? it.Pos0 : it.Pos1;
            int len = a == 0 ? it.Span0 : it.Span1;
            atStart |= pos <= 0;
            atEnd |= pos + len >= span;
        }

        int lo = a == 0 ? x.Off0 : x.Off1;
        for (int side = 0; side < 2; side++)
        {
            if (side == 0 ? atStart : atEnd)
            {
                // An item at the edge already carries these extras; one whose own contribution comes out below them (a negative margin from a
                // smaller subgrid gap) must not leave the track smaller than the edge itself needs.
                if (a != 1 || !(x.Eff1 < L.Ctx[x.Parent].Eff1))
                {
                    continue;
                }
            }

            int s = side == 0 ? lo : lo + span - 1;
            double es = 0, ee = 0, both = 0;
            for (int guard = 0, cc = c; cc != owner && cc >= 0 && guard < 4096; guard++, cc = L.Ctx[cc].Parent)
            {
                ref GCtx y = ref L.Ctx[cc];
                int ylo = a == 0 ? y.Off0 : y.Off1;
                int yhi = ylo + (a == 0 ? y.Span0 : y.Span1);
                double eff = a == 0 ? y.Eff0 : y.Eff1;
                double peff = a == 0 ? L.Ctx[y.Parent].Eff0 : L.Ctx[y.Parent].Eff1;
                double half = (eff - peff) / 2;
                // Only the side a placeholder stands for takes the gutter difference; the far side counts border and padding only.
                // A subgrid of one track with no items stands for a single empty item that has both of its sides in that track.
                es += s == ylo ? (a == 0 ? y.S0 : y.S1) : (side == 0 || span == 1 ? half : 0);
                ee += s + 1 == yhi ? (a == 0 ? y.E0 : y.E1) : (side == 1 || span == 1 ? half : 0);
            }

            // Grid 3 §3.4.1: in lanes an empty item could sit in any track of the subgrid, and receives the margin, border, padding and
            // gutter difference on both sides of the track it falls in; the largest of those goes to every track.
            for (int t = lo; t < lo + span; t++)
            {
                double sum = 0;
                for (int guard = 0, cc = c; cc != owner && cc >= 0 && guard < 4096; guard++, cc = L.Ctx[cc].Parent)
                {
                    ref GCtx y = ref L.Ctx[cc];
                    int ylo = a == 0 ? y.Off0 : y.Off1;
                    int yhi = ylo + (a == 0 ? y.Span0 : y.Span1);
                    double half = ((a == 0 ? y.Eff0 : y.Eff1) - (a == 0 ? L.Ctx[y.Parent].Eff0 : L.Ctx[y.Parent].Eff1)) / 2;
                    sum += (t == ylo ? (a == 0 ? y.S0 : y.S1) : half) + (t + 1 == yhi ? (a == 0 ? y.E0 : y.E1) : half);
                }

                both = Math.Max(both, sum);
            }

            if (L.PlaceholderCount == L.Placeholder.Length)
            {
                Array.Resize(ref L.Placeholder, L.Placeholder.Length * 2);
            }

            if (L.PlaceholderCtx.Length < L.Placeholder.Length)
            {
                Array.Resize(ref L.PlaceholderCtx, L.Placeholder.Length);
            }

            L.PlaceholderCtx[L.PlaceholderCount] = c;
            if (L.PlaceholderBoth.Length < L.Placeholder.Length)
            {
                Array.Resize(ref L.PlaceholderBoth, L.Placeholder.Length);
            }

            L.PlaceholderBoth[L.PlaceholderCount] = both;

            double size = es + ee;
            L.Placeholder[L.PlaceholderCount++] = new SizeItem { Start = s, End = s + 1, MinContent = size, MaxContent = size, MinContribution = size };
        }
    }

    /// <summary>
    /// Grid 2 §9: the sum of the margin, border and padding of each enclosing subgrid at the edge an item touches, and half the
    /// difference between the subgrid's gutters and its parent's on the sides that are not at an edge, as extra margin.
    /// </summary>
    private static void ComputeExtras(GridLevel L, int c, int owner, int ii, int a)
    {
        ref GItem it = ref L.Item[ii];
        int s = a == 0 ? it.O0 : it.O1;
        int e = s + (a == 0 ? it.Span0 : it.Span1);
        double es = 0, ee = 0;
        for (int guard = 0, cc = c; cc != owner && cc >= 0 && guard < 4096; guard++, cc = L.Ctx[cc].Parent)
        {
            ref GCtx x = ref L.Ctx[cc];
            int lo = a == 0 ? x.Off0 : x.Off1;
            int hi = lo + (a == 0 ? x.Span0 : x.Span1);
            double eff = a == 0 ? x.Eff0 : x.Eff1;
            double peff = a == 0 ? L.Ctx[x.Parent].Eff0 : L.Ctx[x.Parent].Eff1;
            double half = (eff - peff) / 2;
            es += s == lo ? (a == 0 ? x.S0 : x.S1) : half;
            ee += e == hi ? (a == 0 ? x.E0 : x.E1) : half;
        }

        if (a == 0)
        {
            it.ES0 = es;
            it.EE0 = ee;
        }
        else
        {
            it.ES1 = es;
            it.EE1 = ee;
        }
    }

    /// <summary>
    /// Box Alignment 3 §8.1: a subgrid's percentage gap counts as zero while the tracks are sized (the subgrid's content box is not known
    /// yet); <see cref="ResolveSubgridPercentGap"/> resolves it afterwards, and sizing again starts from zero again.
    /// </summary>
    private void ResetSubgridPercentGaps(GridLevel L, int a)
    {
        for (int k = 1; k < L.CtxCount; k++)
        {
            ref GCtx cx = ref L.Ctx[k];
            if (!(a == 0 ? cx.Sub0 : cx.Sub1))
            {
                continue;
            }

            ref readonly ComputedValues v = ref _boxes.Make(cx.Box).Values;
            Length gap = a == 0 ? (cx.Swap ? v.RowGap : v.ColumnGap) : (cx.Swap ? v.ColumnGap : v.RowGap);
            double parentEff = a == 0 ? L.Ctx[cx.Parent].Eff0 : L.Ctx[cx.Parent].Eff1;
            double eff = double.NaN;
            if (gap.Kind is LengthKind.Percent or LengthKind.Calc && gap.IsPercentage)
            {
                eff = ResolveGap(gap, double.NaN);
            }
            else if (gap.Kind == LengthKind.Normal || double.IsNaN(a == 0 ? cx.Gap0 : cx.Gap1))
            {
                eff = parentEff;
            }

            if (double.IsNaN(eff))
            {
                continue;
            }

            if (a == 0)
            {
                if (gap.Kind is LengthKind.Percent or LengthKind.Calc && gap.IsPercentage)
                {
                    cx.Gap0 = eff;
                }

                cx.Eff0 = eff;
            }
            else
            {
                if (gap.Kind is LengthKind.Percent or LengthKind.Calc && gap.IsPercentage)
                {
                    cx.Gap1 = eff;
                }

                cx.Eff1 = eff;
            }
        }
    }

    /// <summary>
    /// Box Alignment 3 §8.1 and Grid 2 §9: a subgrid's percentage gap counted as zero while the tracks were sized; once the subgrid's
    /// content box is known along <paramref name="a"/> (<paramref name="size"/>) it resolves against it, and the half-gutter extras of
    /// everything laid out in the subgrid follow. The parent's tracks keep their sizes (the gaps take room out of them).
    /// </summary>
    private void ResolveSubgridPercentGap(GridLevel L, int m, int a, double size)
    {
        ref GCtx cx = ref L.Ctx[m];
        if (!(a == 0 ? cx.Sub0 : cx.Sub1) || double.IsNaN(size))
        {
            return;
        }

        ref readonly ComputedValues v = ref _boxes.Make(cx.Box).Values;
        bool swap = cx.Swap;
        Length gap = a == 0 ? (swap ? v.RowGap : v.ColumnGap) : (swap ? v.ColumnGap : v.RowGap);
        if (gap.Kind is not (LengthKind.Percent or LengthKind.Calc) || !gap.IsPercentage)
        {
            return;
        }

        double eff = ResolveGap(gap, size);
        if ((a == 0 ? cx.Eff0 : cx.Eff1).Equals(eff))
        {
            return;
        }

        if (a == 0)
        {
            cx.Gap0 = cx.Eff0 = eff;
        }
        else
        {
            cx.Gap1 = cx.Eff1 = eff;
        }

        // The context and the subgrids nested in it (those whose gap is `normal` take this one), then the extras of every item in them.
        int sp = 0;
        L.Stack[sp++] = m;
        while (sp > 0)
        {
            int c = L.Stack[--sp];
            ref GCtx y = ref L.Ctx[c];
            if (c != m && (a == 0 ? y.Sub0 && double.IsNaN(y.Gap0) : y.Sub1 && double.IsNaN(y.Gap1)))
            {
                if (a == 0)
                {
                    y.Eff0 = L.Ctx[y.Parent].Eff0;
                }
                else
                {
                    y.Eff1 = L.Ctx[y.Parent].Eff1;
                }
            }

            for (int i = 0; i < y.ItemCount; i++)
            {
                ComputeExtras(L, c, a == 0 ? y.Owner0 : y.Owner1, y.FirstItem + i, a);
            }

            for (int ch = y.FirstChild; ch >= 0; ch = L.Ctx[ch].NextSibling)
            {
                if (sp == L.Stack.Length)
                {
                    Array.Resize(ref L.Stack, sp * 2);
                }

                L.Stack[sp++] = ch;
            }
        }
    }

    private void BuildTracks(GridLevel L, int k, int a, double basis, int leaves)
    {
        ref GCtx cx = ref L.Ctx[k];
        Box b = _boxes.Make(cx.Box);
        ref readonly ComputedValues v = ref b.Values;
        GridAxis ax = L.AxisOf(k, a);
        int n = ax.Count;
        GridTrackSize[] pattern = LogicalAxis(in cx, a) == 0 ? v.GridAutoColumns : v.GridAutoRows;
        int before = ax.Before;
        double gap = a == 0 ? cx.Eff0 : cx.Eff1;
        for (int i = 0; i < n; i++)
        {
            int idx = i - before;
            GridTrackSize ts;
            if (idx < 0)
            {
                int j = before - i;
                ts = pattern[pattern.Length - 1 - ((j - 1) % pattern.Length)];
            }
            else if (idx < ax.ExpCount)
            {
                ts = ax.Exp[idx];
            }
            else
            {
                ts = pattern[(idx - ax.ExpCount) % pattern.Length];
            }

            SetKind(ax, i, in ts, basis);
            ax.GapAfter[i] = i < n - 1 ? gap : 0;
            ax.Collapsed[i] = false;
        }

        if (ax.AutoFit && ax.AutoTo > ax.AutoFrom)
        {
            if (L.Used.Length < n)
            {
                L.Used = new bool[Math.Max(n, L.Used.Length * 2)];
            }

            Array.Clear(L.Used, 0, n);
            for (int i = 0; i < leaves; i++)
            {
                for (int t = Math.Max(0, L.Size[i].Start); t < Math.Min(n, L.Size[i].End); t++)
                {
                    L.Used[t] = true;
                }
            }

            for (int t = before + ax.AutoFrom; t < before + ax.AutoTo && t < n; t++)
            {
                ax.Collapsed[t] = !L.Used[t];
            }

            // Grid 2 §7.2.3.2: the gutters on both sides of a collapsed track coincide.
            for (int t = 0; t < n; t++)
            {
                if (ax.Collapsed[t])
                {
                    ax.GapAfter[t] = 0;
                }
            }

            // A run of collapsed tracks at the end leaves no gutter after the last track that is left.
            for (int t = n - 1; t > 0 && ax.Collapsed[t]; t--)
            {
                ax.GapAfter[t - 1] = 0;
            }
        }
    }

    private static void SetKind(GridAxis ax, int i, in GridTrackSize ts, double basis)
    {
        GridBreadth mn = ts.Min, mx = ts.Max;
        switch (mn.Kind)
        {
            case GridBreadthKind.Length:
            {
                double px = mn.Length.Kind == LengthKind.Px ? mn.Length.Value : double.IsNaN(basis) ? double.NaN : mn.Length.Resolve(basis);
                if (double.IsNaN(px))
                {
                    ax.MinKind[i] = TrackKind.Auto;
                }
                else
                {
                    ax.MinKind[i] = TrackKind.Fixed;
                    ax.MinPx[i] = Math.Max(0, px);
                }

                break;
            }

            case GridBreadthKind.MinContent: ax.MinKind[i] = TrackKind.MinContent; break;
            case GridBreadthKind.MaxContent: ax.MinKind[i] = TrackKind.MaxContent; break;
            default: ax.MinKind[i] = TrackKind.Auto; break;
        }

        ax.Flex[i] = 0;
        switch (mx.Kind)
        {
            case GridBreadthKind.Length:
            {
                double px = mx.Length.Kind == LengthKind.Px ? mx.Length.Value : double.IsNaN(basis) ? double.NaN : mx.Length.Resolve(basis);
                if (double.IsNaN(px))
                {
                    ax.MaxKind[i] = TrackKind.Auto;
                }
                else
                {
                    ax.MaxKind[i] = TrackKind.Fixed;
                    ax.MaxPx[i] = Math.Max(0, px);
                }

                break;
            }

            case GridBreadthKind.MinContent: ax.MaxKind[i] = TrackKind.MinContent; break;
            case GridBreadthKind.MaxContent: ax.MaxKind[i] = TrackKind.MaxContent; break;
            case GridBreadthKind.Flex:
                ax.MaxKind[i] = TrackKind.Flex;
                ax.Flex[i] = mx.Flex;
                break;
            case GridBreadthKind.FitContent:
            {
                double px = mx.Length.Kind == LengthKind.Px ? mx.Length.Value : double.IsNaN(basis) ? double.NaN : mx.Length.Resolve(basis);
                if (double.IsNaN(px))
                {
                    ax.MaxKind[i] = TrackKind.Auto;
                }
                else
                {
                    ax.MaxKind[i] = TrackKind.FitContent;
                    ax.FitPx[i] = Math.Max(0, px);
                }

                break;
            }

            default: ax.MaxKind[i] = TrackKind.Auto; break;
        }

        // A fixed maximum below the minimum is floored by it (Grid 2 §7.2.1); the sizer's initialization does that.
    }

    // ---- contributions ----

    private static bool AutomaticMinimumApplies(GridAxis ax, in ComputedValues v, int axis, int start, int end, bool calcSize = false)
    {
        OverflowKind o = axis == 0 ? v.OverflowX : v.OverflowY;
        if (o is not (OverflowKind.Visible or OverflowKind.Clip))
        {
            return false;
        }

        // Grid 2 section 6.6: the content-based minimum only replaces a min size of auto; a percentage or calc() min size is the item's own.
        if (!calcSize && (axis == 0 ? v.MinWidth.Kind : v.MinHeight.Kind) is not LengthKind.Auto)
        {
            return false;
        }

        bool autoMin = false;
        bool flex = false;
        for (int t = start; t < end && t < ax.Count; t++)
        {
            autoMin |= ax.MinKind[t] == TrackKind.Auto;
            flex |= ax.MaxKind[t] == TrackKind.Flex;
        }

        return autoMin && (end - start == 1 || !flex);
    }

    // The summed size of the rows an item spans when the grid has a plain template whose tracks there are all lengths.
    private GridTrackList RowsTemplateOf(GridLevel L, int ctx)
    {
        ref readonly ComputedValues v = ref _boxes.Make(L.Ctx[ctx].Box).Values;
        return LogicalAxis(in L.Ctx[ctx], 1) == 0 ? v.GridTemplateColumns : v.GridTemplateRows;
    }

    private bool FixedRowsOf(GridLevel L, int ii, out double length)
    {
        length = 0;
        ref GItem it = ref L.Item[ii];
        GridTrackList rows = RowsTemplateOf(L, L.Ctx[it.Ctx].Owner1);
        if (rows.IsSubgrid || rows.HasAutoRepeat || it.Span1 <= 0 || it.O1 < 0 || it.O1 + it.Span1 > rows.Head.Length)
        {
            return false;
        }

        for (int r = it.O1; r < it.O1 + it.Span1; r++)
        {
            GridTrackSize t = rows.Head[r];
            if (t.Min.Kind != GridBreadthKind.Length || t.Max.Kind != GridBreadthKind.Length || !t.Max.Length.IsPx)
            {
                return false;
            }

            length += t.Max.Length.Value;
        }

        // The gutters between the rows it spans belong to its grid area (Grid 2 §7.5).
        double gap = L.Ctx[it.Ctx].Eff1;
        if (it.Span1 > 1 && double.IsFinite(gap) && gap > 0)
        {
            length += gap * (it.Span1 - 1);
        }

        return true;
    }

    // The length of the columns an item spans, when all of them are fixed lengths.
    private static bool FixedColumnsOf(GridLevel L, in GItem it, out double length)
    {
        length = 0;
        GridAxis ax = L.AxisOf(L.Ctx[it.Ctx].Owner0, 0);
        if (it.Span0 <= 0 || it.O0 < 0 || it.O0 + it.Span0 > ax.Count)
        {
            return false;
        }

        for (int t = it.O0; t < it.O0 + it.Span0; t++)
        {
            if (ax.MinKind[t] != TrackKind.Fixed || ax.MaxKind[t] != TrackKind.Fixed)
            {
                return false;
            }

            length += ax.Base[t];
        }

        double gap = L.Ctx[it.Ctx].Eff0;
        if (it.Span0 > 1 && double.IsFinite(gap) && gap > 0)
        {
            length += gap * (it.Span0 - 1);
        }

        return true;
    }

    // Whether replaced content has a preferred aspect ratio of its own. The 300 by 150 it falls back to when it has no size is a default
    // size, not a ratio (HTML §15.4; Sizing 4 §5.1).
    private static bool HasRatio(Box b, in ComputedValues v)
    {
        StyledNode n = b.Node;
        if (v.AspectRatio > 0 || n.NaturalRatio > 0)
        {
            return true;
        }

        return !n.NaturalIsDefault && n.NaturalWidth > 0 && n.NaturalHeight > 0 && double.IsFinite(n.NaturalWidth) && double.IsFinite(n.NaturalHeight);
    }

    /// <summary>
    /// The summed size of the rows an item spans when the grid's height is definite and its rows are lengths and flexible lengths only:
    /// Grid 2 §12.1 sizes the rows against that height before the item is measured across them. A subgrid without a height of its own
    /// takes the area its parent gave it.
    /// </summary>
    private bool FlexRowsOf(GridLevel L, int ii, int depth, out double length)
    {
        length = 0;
        ref GItem it = ref L.Item[ii];
        int o = L.Ctx[it.Ctx].Owner1;
        ref GCtx oc = ref L.Ctx[o];
        GridTrackList rows = LogicalAxis(in oc, 1) == 0 ? _boxes.Make(oc.Box).Values.GridTemplateColumns : _boxes.Make(oc.Box).Values.GridTemplateRows;
        if (rows.IsSubgrid || rows.HasAutoRepeat || it.Span1 <= 0 || it.O1 < 0 || it.O1 + it.Span1 > rows.Head.Length)
        {
            return false;
        }

        double h = oc.CH;
        if (!double.IsFinite(h) && o > 0)
        {
            // A nested grid's own height, as SizeRowsOf will resolve it.
            ResolveHeights(in _boxes.Make(oc.Box).Values, double.NaN, oc.BpT + oc.BpB, 0, 0, oc.CW + oc.BpL + oc.BpR, oc.CW, out double specH, out _, out _, out _);
            h = specH;
        }

        if (!double.IsFinite(h) && o > 0 && depth < 8)
        {
            int parent = oc.Parent;
            for (int i = 0; i < L.Ctx[parent].ItemCount; i++)
            {
                int pi = L.Ctx[parent].FirstItem + i;
                if (L.Item[pi].Child == o)
                {
                    ref readonly ComputedValues ov = ref _boxes.Make(oc.Box).Values;
                    if (ov.Height.Kind == LengthKind.Auto && (FixedRowsOf(L, pi, out double area) || FlexRowsOf(L, pi, depth + 1, out area)))
                    {
                        h = Math.Max(0, area - oc.BpT - oc.BpB);
                    }

                    break;
                }
            }
        }

        if (!double.IsFinite(h))
        {
            return false;
        }

        double gap = double.IsFinite(oc.Eff1) ? oc.Eff1 : 0;
        double fixedSum = 0, flexSum = 0;
        for (int r = 0; r < rows.Head.Length; r++)
        {
            GridTrackSize t = rows.Head[r];
            if (t.Max.Kind == GridBreadthKind.Length && t.Min.Kind == GridBreadthKind.Length && t.Max.Length.IsPx)
            {
                fixedSum += t.Max.Length.Value;
            }
            else if (t.Max.Kind == GridBreadthKind.Flex && t.Min.Kind is GridBreadthKind.Auto)
            {
                flexSum += t.Max.Flex;
            }
            else
            {
                return false;
            }
        }

        double free = Math.Max(0, h - fixedSum - gap * (rows.Head.Length - 1));
        double per = free / Math.Max(flexSum, 1);
        for (int r = it.O1; r < it.O1 + it.Span1; r++)
        {
            GridTrackSize t = rows.Head[r];
            length += t.Max.Kind == GridBreadthKind.Flex ? per * t.Max.Flex : t.Max.Length.Value;
        }

        length += gap * (it.Span1 - 1);
        return true;
    }

    /// <summary>The length a percentage block size of an item resolves against: fixed rows, or the area registered once the rows were sized (Grid 2 §6.2).</summary>
    private bool AreaRowsOf(GridLevel L, int ii, out double length)
    {
        // The registered area comes first: rows with different lengths as their minimum and maximum are only known once sized.
        int box = L.Item[ii].Box;
        length = box < _gridRowLength.Length ? _gridRowLength[box] : double.NaN;
        if (double.IsFinite(length))
        {
            return true;
        }

        return FixedRowsOf(L, ii, out length) || FlexRowsOf(L, ii, 0, out length);
    }

    private static double NaturalRatioOf(Box b, in ComputedValues v)
    {
        ReplacedContentSize(b, in v, double.NaN, double.NaN, 0, 0, double.NaN, out double w, out double h);
        return h > 0 && double.IsFinite(w) && w > 0 && HasRatio(b, in v) ? w / h : 0;
    }

    // Grid 2 section 6.2 with Sizing 4 section 5.1: a box with a preferred aspect ratio that is stretched in the block axis to a definite grid
    // area takes its inline size from that height. The area is definite when its rows are fixed, or once they are sized (section 12.1 step 3).
    // Chrome stretches such a box in the block axis under `normal` too, unless the inline axis is stretched by name.
    private bool StretchedRatioWidth(GridLevel L, int ii, in ComputedValues v, out double width)
    {
        width = 0;
        ref GItem it = ref L.Item[ii];
        if (v.Width.Kind != LengthKind.Auto || v.Height.Kind != LengthKind.Auto || v.IsFlowRoot || v.MarginTop.IsAuto || v.MarginBottom.IsAuto)
        {
            return false;
        }

        double ratio = v.AspectRatio;
        if (it.Replaced ? !(SelfAlignIn(L, it.Ctx, in v, false, out _) == AlignKind.Stretch) : !(ratio > 0 && SelfAlignIn(L, it.Ctx, in v, false, out _) is AlignKind.Normal or AlignKind.Stretch))
        {
            return false;
        }

        if (SelfAlignIn(L, it.Ctx, in v, true, out _) == AlignKind.Stretch && !v.MarginLeft.IsAuto && !v.MarginRight.IsAuto)
        {
            return false;
        }

        if (!(it.Replaced ? FixedRowsOf(L, ii, out double length) : AreaRowsOf(L, ii, out length)))
        {
            return false;
        }

        Box b = _boxes.Make(it.Box);
        if (it.Replaced)
        {
            ratio = NaturalRatioOf(b, in v);
            if (!(ratio > 0))
            {
                return false;
            }
        }

        double pv = v.BorderTopWidth + v.BorderBottomWidth + BlockPad(v.PaddingTop, 0) + BlockPad(v.PaddingBottom, 0);
        double height = Math.Max(0, length - it.MT - it.MB);
        // Sizing 4 section 5.1.1: min-height and max-height clamp the stretched height before the ratio carries it over.
        double edge = v.BoxSizing == BoxSizingKind.BorderBox ? 0 : pv;
        if (v.MaxHeight.Kind == LengthKind.Px)
        {
            height = Math.Min(height, v.MaxHeight.Value + edge);
        }

        if (v.MinHeight.Kind == LengthKind.Px)
        {
            height = Math.Max(height, v.MinHeight.Value + edge);
        }

        bool borderBox = !it.Replaced && v.BoxSizing == BoxSizingKind.BorderBox && !v.AspectRatioAuto;
        width = borderBox ? Math.Max(0, (height * ratio) - FixedPadding(b.Index, in v)) : Math.Max(0, (height - pv) * ratio);
        return true;
    }

    private void ColumnContribution(GridLevel L, int ii, ref SizeItem si, GridAxis ax)
    {
        ref GItem it = ref L.Item[ii];
        Box b = _boxes.Make(it.Box);
        ref readonly ComputedValues v = ref b.Values;
        double basis = L.Ctx[it.Ctx].CW;
        if (double.IsNaN(basis))
        {
            basis = 0;
        }

        GetIntrinsic(b, out double imin, out double imax);
        Contribution(b, out double minC, out double maxC);
        if (it.Child >= 0 && L.Ctx[it.Child].HasOwnExtent0)
        {
            // An orthogonal subgrid that keeps its own tracks in this axis is as wide as those tracks are, edges apart.
            imin = imax = L.Ctx[it.Child].OwnExtent0;
            minC = maxC = imax + FixedPadding(b.Index, in v) + v.MarginLeft.Resolve(0) + v.MarginRight.Resolve(0);
        }
        else if (v.IsFlowRoot && (v.Frame == FlowFrame.HorizontalTb) != (v.OwnFrame == FlowFrame.HorizontalTb) && AreaRowsOf(L, ii, out double lineLength))
        {
            // An orthogonal item's width is its content's block size, which depends on the line length it gets: the rows it spans
            // when those are fixed (CSS Writing Modes 4 §7.3.1; Grid 2 §6.2).
            MeasureFlowRoot(b, _out.Count == 0 ? default : _out.Root, in v, double.NaN, lineLength, FixedPadding(b.Index, in v), 0, double.NaN, double.NaN, out double fw, out _);
            fw = double.IsFinite(fw) ? Math.Max(0, fw) : 0;
            imin = imax = fw;
            // The contribution is the margin box: the content measured plus padding, border and margins (Sizing 3 §5.1).
            minC = maxC = fw + FixedPadding(b.Index, in v) + v.MarginLeft.Resolve(0) + v.MarginRight.Resolve(0);
        }

        if (v.AspectRatio > 0 && b.Kind == BoxKind.Container && v.Width.Kind == LengthKind.Auto && v.Height.Kind == LengthKind.Percent
            && AreaRowsOf(L, ii, out double areaLength))
        {
            // Grid 2 §6.2 and Sizing 4 §5.1: a percentage block size resolves against the grid area when its rows are fixed, and the
            // preferred aspect ratio carries it into the inline axis.
            double pvBox = v.BorderTopWidth + v.BorderBottomWidth + BlockPad(v.PaddingTop, 0) + BlockPad(v.PaddingBottom, 0);
            double phBox = FixedPadding(b.Index, in v);
            double hb = Math.Max(0, v.Height.Value / 100.0 * areaLength - it.MT - it.MB);
            double hContent = Math.Max(0, v.BoxSizing == BoxSizingKind.BorderBox ? hb - pvBox : hb);
            bool boxRatio = v.BoxSizing == BoxSizingKind.BorderBox && !v.AspectRatioAuto;
            double rw = boxRatio ? Math.Max(0, (hContent + pvBox) * v.AspectRatio - phBox) : Math.Max(0, hContent * v.AspectRatio);
            imin = imax = rw;
            minC = maxC = rw + phBox + v.MarginLeft.Resolve(0) + v.MarginRight.Resolve(0);
        }

        if (v.AspectRatio > 0 && b.Kind == BoxKind.Container && v.Width.Kind == LengthKind.Percent && v.Height.Kind == LengthKind.Px)
        {
            // Sizing 3 §5.2.1: a percentage width that cannot resolve yet counts as auto for the intrinsic contribution, so a definite height
            // carries through the preferred aspect ratio (Sizing 4 §5.1).
            double pvBox = v.BorderTopWidth + v.BorderBottomWidth + BlockPad(v.PaddingTop, 0) + BlockPad(v.PaddingBottom, 0);
            double phBox = FixedPadding(b.Index, in v);
            ResolveHeights(in v, double.NaN, pvBox, 0, 0, 0, 0, out double specH, out _, out _, out _);
            if (!double.IsNaN(specH))
            {
                bool boxRatio = v.BoxSizing == BoxSizingKind.BorderBox && !v.AspectRatioAuto;
                double rw = boxRatio ? Math.Max(0, (specH + pvBox) * v.AspectRatio - phBox) : Math.Max(0, specH * v.AspectRatio);
                imin = imax = rw;
                minC = maxC = rw + phBox + v.MarginLeft.Resolve(0) + v.MarginRight.Resolve(0);
            }
        }

        if (StretchedRatioWidth(L, ii, in v, out double rwS))
        {
            // Sizing 4 section 4.2: a box with a preferred aspect ratio and no minimum width of its own is not narrower than its content.
            double contentS = v.MinWidth.Kind == LengthKind.Auto && !v.IsScrollContainer && !it.Replaced ? Math.Max(rwS, imin) : rwS;
            double outerS = contentS + FixedPadding(b.Index, in v) + v.MarginLeft.Resolve(0) + v.MarginRight.Resolve(0);
            imin = imax = contentS;
            minC = maxC = outerS;
        }

        double extra = it.ES0 + it.EE0 + it.ShimX;
        // Percent margins and paddings count as zero while the column is unsized (the same simplification as for block children).
        double edges = FixedPadding(b.Index, in v) + v.MarginLeft.Resolve(0) + v.MarginRight.Resolve(0);
        si.MinContent = minC + extra;
        si.MaxContent = maxC + extra;
        _ = basis;
        double ph = FixedPadding(b.Index, in v);
        double mnVal;
        if (v.Width.Kind is LengthKind.Px or LengthKind.MinContent or LengthKind.MaxContent or LengthKind.FitContentPx)
        {
            // Grid 2 §6.6 and §11.5: a preferred size that is not auto and does not depend on the containing block makes the minimum
            // contribution the min-content contribution, which for these keywords is the size they name.
            si.MinContribution = si.MinContent;
            return;
        }

        if (v.MinWidth.Kind is LengthKind.Px or LengthKind.Calc or LengthKind.Percent or LengthKind.Stretch)
        {
            // A minimum width of its own: a percentage in it is cyclic here and counts as 0. A scrollbar comes out of the width it gives, so
            // the contribution holds the padding and border only, however small the minimum (CSS Overflow 3 section 3.2; Chrome's widths).
            double plain = PlainPadding(in v);
            double given = Math.Max(0, v.MinWidth.Resolve(0));
            double outerWidth = v.BoxSizing == BoxSizingKind.BorderBox ? Math.Max(given, plain) : given + plain;
            si.MinContribution = outerWidth + v.MarginLeft.Resolve(0) + v.MarginRight.Resolve(0) + extra;
            return;
        }

        if (v.MinWidth.Kind is LengthKind.MaxContent or LengthKind.MinContent or LengthKind.FitContent)
        {
            // Sizing 3 §4: a min-width keyword is the item's own min- or max-content size, which is its minimum contribution too
            // (fit-content is the min-content size where nothing is available).
            si.MinContribution = (v.MinWidth.Kind == LengthKind.MaxContent ? imax : imin) + edges + extra;
            return;
        }

        // The reference browser runs the calculation of calc-size(auto, ...) on 0, not on a content-based minimum: under a content-based
        // one the item asks for the larger of that and what it would ask under `auto`.
        bool calcOnContent = v.MinWidth.Kind == LengthKind.CalcSize && v.MinWidth.CalcSize!.Basis.Kind == LengthKind.Auto
            && AutomaticMinimumApplies(ax, in v, 0, si.Start, si.End, calcSize: true);
        if (v.MinWidth.Kind == LengthKind.CalcSize && !calcOnContent)
        {
            // calc-size() on an automatic minimum of 0, or on the keyword it names.
            bool keyword = v.MinWidth.CalcSize!.Basis.Kind is LengthKind.MinContent or LengthKind.MaxContent;
            CalcSizePair(v.MinWidth.CalcSize, keyword ? imin : 0, keyword ? imax : 0, ph, v.BoxSizing == BoxSizingKind.BorderBox, out double low, out _);
            si.MinContribution = low + edges + extra;
            return;
        }

        if (AutomaticMinimumApplies(ax, in v, 0, si.Start, si.End, calcSize: calcOnContent))
        {
            // Grid 2 §6.6: the content-based minimum size, clamped by a definite maximum size.
            mnVal = imin;
            if (v.AspectRatio > 0 || it.Replaced)
            {
                // Sizing 4 §5.2: it holds what a preferred aspect ratio carries over from a definite block size.
                mnVal = Math.Max(mnVal, minC - edges);
            }

            if (v.MaxWidth.Kind == LengthKind.Px)
            {
                mnVal = Math.Min(mnVal, Math.Max(0, v.BoxSizing == BoxSizingKind.BorderBox ? v.MaxWidth.Value - ph : v.MaxWidth.Value));
            }

            // Spanning only fixed maximums, it is also limited to the room those tracks give it.
            bool allFixed = true;
            double room = ax.GapsBetween(si.Start, si.End);
            for (int t = si.Start; t < si.End && t < ax.Count; t++)
            {
                if (ax.MaxKind[t] != TrackKind.Fixed)
                {
                    allFixed = false;
                    break;
                }

                room += ax.MaxPx[t];
            }

            if (allFixed)
            {
                mnVal = Math.Min(mnVal, Math.Max(0, room - edges - extra));
            }
        }
        else
        {
            // Grid 2 section 6.6: no automatic minimum, a scroll container's case. Its padding, border and margins remain; its scrollbar
            // does not (Chrome's widths).
            mnVal = 0;
            edges = PlainPadding(in v) + v.MarginLeft.Resolve(0) + v.MarginRight.Resolve(0);
        }

        si.MinContribution = Math.Min(si.MinContent, mnVal + edges + extra);
        if (calcOnContent)
        {
            // The calculation run on 0 is still a minimum of the item's, and the larger of the two counts.
            CalcSizePair(v.MinWidth.CalcSize!, 0, 0, ph, v.BoxSizing == BoxSizingKind.BorderBox, out double floor, out _);
            si.MinContribution = Math.Max(si.MinContribution, floor + edges + extra);
        }
    }

    private void RowContribution(GridLevel L, int ii, ref SizeItem si, GridAxis ax)
    {
        ref GItem it = ref L.Item[ii];
        Box b = _boxes.Make(it.Box);
        ref readonly ComputedValues v = ref b.Values;
        double h = it.MeasH;
        double outer = h + it.MT + it.MB + it.ES1 + it.EE1 + it.Shim;
        double outerMin = outer, outerMax = outer;
        // A percentage height here is its inline size and cyclic while the rows are sized, so it behaves as auto (Sizing 3 §5.2.1).
        if (v.IsFlowRoot && (v.Height.Kind == LengthKind.Auto || (v.Height.IsPercentage && v.AspectRatio <= 0 && SpansIntrinsicRow(L, it.Ctx, in it)))
            && (v.Frame == FlowFrame.HorizontalTb) != (v.OwnFrame == FlowFrame.HorizontalTb) && it.Child < 0 && !it.Replaced)
        {
            // An orthogonal box is as tall as its lines are long: its min-content contribution is the longest unbreakable piece, not the
            // length of the unbroken line it was measured at (CSS Writing Modes 4 §7.3.1; Grid 2 §6.2).
            GetOrthogonalInner(b, out double innerMin, out double innerMax);
            if (double.IsFinite(innerMin) && double.IsFinite(innerMax))
            {
                double pvO = v.BorderTopWidth + v.BorderBottomWidth + BlockPad(v.PaddingTop, 0) + BlockPad(v.PaddingBottom, 0);
                double edgesO = pvO + it.MT + it.MB + it.ES1 + it.EE1 + it.Shim;
                outerMin = innerMin + edgesO;
                outerMax = innerMax + edgesO;
            }
        }

        si.MinContent = outerMin;
        si.MaxContent = outerMax;
        double pv = it.MT + it.MB;
        _ = pv;
        if (v.Height.Kind == LengthKind.Px)
        {
            si.MinContribution = outerMin;
            return;
        }

        double verticalPb = v.BorderTopWidth + v.BorderBottomWidth + BlockPad(v.PaddingTop, L.Ctx[it.Ctx].CW) + BlockPad(v.PaddingBottom, L.Ctx[it.Ctx].CW);
        if (v.MinHeight.Kind == LengthKind.Px)
        {
            double mh = Math.Max(0, v.BoxSizing == BoxSizingKind.BorderBox ? v.MinHeight.Value - verticalPb : v.MinHeight.Value);
            si.MinContribution = Math.Min(outer, mh + verticalPb + it.MT + it.MB + it.ES1 + it.EE1 + it.Shim);
            return;
        }

        if (AutomaticMinimumApplies(ax, in v, 1, si.Start, si.End))
        {
            si.MinContribution = outerMin;
            // Grid 2 §6.6: spanning only tracks with a fixed maximum, the automatic minimum is also limited to the room those tracks give.
            bool allFixed = si.End > si.Start;
            double room = ax.GapsBetween(si.Start, si.End);
            for (int t = si.Start; t < si.End && t < ax.Count; t++)
            {
                if (ax.MaxKind[t] != TrackKind.Fixed)
                {
                    allFixed = false;
                    break;
                }

                room += ax.MaxPx[t];
            }

            if (allFixed)
            {
                si.MinContribution = Math.Min(outer, Math.Max(room, verticalPb + it.MT + it.MB + it.ES1 + it.EE1 + it.Shim));
            }

            return;
        }

        si.MinContribution = Math.Min(outer, verticalPb + it.MT + it.MB + it.ES1 + it.EE1 + it.Shim);
    }

    // ---- alignment of the tracks (Box Alignment 3 §5, Grid 2 §11.5) ----

    private static void AlignTracks(GridAxis ax, in ComputedValues v, int a, double inner, bool rtl)
    {
        _ = rtl;
        int n = ax.Count;
        AlignKind kind = a == 0 ? v.JustifyContent : v.AlignContent;
        AlignOverflowKind ov = a == 0 ? v.JustifyContentOverflow : v.AlignContentOverflow;
        bool rtlAxis = a == 0 && v.Direction == DirectionKind.Rtl;
        if (v.IsGridLanes && v.GridLanesTrackReverse && LanesGridAxis(in v) == a)
        {
            // Grid 3 section 6.2: flow-start and flow-end follow the placement direction, which track-reverse turns around.
            kind = kind switch { AlignKind.FlexStart => AlignKind.End, AlignKind.FlexEnd => AlignKind.Start, _ => kind };
        }

        double total = 0;
        int nonCollapsed = 0;
        for (int t = 0; t < n; t++)
        {
            total += (ax.Collapsed[t] ? 0 : ax.Base[t]) + (t < n - 1 ? ax.GapAfter[t] : 0);
            if (!ax.Collapsed[t])
            {
                nonCollapsed++;
            }
        }

        double free = double.IsNaN(inner) ? 0 : inner - total;
        double lead = 0, extra = 0;
        switch (kind)
        {
            case AlignKind.End:
            case AlignKind.FlexEnd:
            case AlignKind.SelfEnd:
                lead = free;
                break;
            case AlignKind.Right:
                lead = rtlAxis ? 0 : free;
                break;
            case AlignKind.Left:
                lead = rtlAxis ? free : 0;
                break;
            case AlignKind.Center:
                lead = free / 2;
                break;
            case AlignKind.SpaceBetween:
                if (free > 0 && nonCollapsed > 1)
                {
                    extra = free / (nonCollapsed - 1);
                }

                break;
            case AlignKind.SpaceAround:
                if (free > 0 && nonCollapsed > 0)
                {
                    extra = free / nonCollapsed;
                    lead = extra / 2;
                }
                else
                {
                    lead = free > 0 ? free / 2 : 0;
                }

                break;
            case AlignKind.SpaceEvenly:
                if (free > 0 && nonCollapsed > 0)
                {
                    extra = free / (nonCollapsed + 1);
                    lead = extra;
                }
                else
                {
                    lead = free > 0 ? free / 2 : 0;
                }

                break;
        }

        if (ov == AlignOverflowKind.Safe && free < 0)
        {
            lead = 0;
        }

        double pos = lead;
        int lastNonCollapsed = -1;
        for (int t = n - 1; t >= 0; t--)
        {
            if (!ax.Collapsed[t])
            {
                lastNonCollapsed = t;
                break;
            }
        }

        for (int t = 0; t < n; t++)
        {
            ax.Start[t] = pos;
            double size = ax.Collapsed[t] ? 0 : ax.Base[t];
            ax.End[t] = pos + size;
            pos = ax.End[t] + (t < n - 1 ? ax.GapAfter[t] : 0);
            if (!ax.Collapsed[t] && t < lastNonCollapsed)
            {
                pos += extra;
            }
        }

        ax.Start[n] = pos;
        ax.End[n] = pos;
    }

    // ---- items: inline axis ----

    private static bool IsStretchLike(AlignKind j, bool replaced) => j == AlignKind.Stretch || (j == AlignKind.Normal && !replaced);

    private static AlignKind SelfAlign(in ComputedValues itemV, in ComputedValues containerV, bool inline, out AlignOverflowKind overflow)
    {
        AlignKind k = inline ? itemV.JustifySelf : itemV.AlignSelf;
        overflow = inline ? itemV.JustifySelfOverflow : itemV.AlignSelfOverflow;
        if (k == AlignKind.Auto)
        {
            k = inline ? containerV.JustifyItems : containerV.AlignItems;
            overflow = inline ? containerV.JustifyItemsOverflow : containerV.AlignItemsOverflow;
        }

        return k;
    }

    /// <summary>
    /// Sizes and places an item along the inline axis inside its grid area (Grid 2 §6.2, §11.2, §11.3): the used border-box width,
    /// the margins (auto margins absorb free space) and the offset in the owner's coordinates.
    /// </summary>
    private void ResolveInline(GridLevel L, int ii)
    {
        ref GItem it = ref L.Item[ii];
        ref GCtx cx = ref L.Ctx[it.Ctx];
        Box b = _boxes.Make(it.Box);
        ref readonly ComputedValues v = ref b.Values;
        Box cbox = _boxes.Make(cx.Box);
        GridAxis ax = L.AxisOf(cx.Owner0, 0);
        int s = it.O0, e = it.O0 + it.Span0;
        double areaStart = ax.Count == 0 ? 0 : ax.Start[Math.Min(s, ax.Count - 1)];
        double areaEnd = ax.Count == 0 ? 0 : ax.End[Math.Min(Math.Max(e, 1), ax.Count) - 1];
        double areaW = Math.Max(0, areaEnd - areaStart);
        it.AreaWidth = areaW;
        it.HasAreaWidth = true;
        bool rtl = cx.Sub0 ? L.Ctx[cx.Owner0].Rtl : cx.Rtl;
        bool mirrored = cx.Sub0 && cx.Dir0 != L.Ctx[cx.Owner0].Dir0;
        double mlv = MarginPx(v.MarginLeft, areaW), mrv = MarginPx(v.MarginRight, areaW);
        bool mlAuto = v.MarginLeft.IsAuto, mrAuto = v.MarginRight.IsAuto;
        double pl = Pad(v.PaddingLeft, areaW), pr = Pad(v.PaddingRight, areaW);
        double ph = pl + pr + v.BorderLeftWidth + v.BorderRightWidth + GutterWidth(it.Box, in v) + (it.CBX != 0 ? it.ShimX : 0);
        bool isSubgridInline = it.Child >= 0 && L.Ctx[it.Child].Sub0;

        // Logical (start, end) margins.
        double ms = (rtl ? mrv : mlv) + it.ES0, me = (rtl ? mlv : mrv) + it.EE0;
        bool msAuto = rtl ? mrAuto : mlAuto, meAuto = rtl ? mlAuto : mrAuto;
        AlignKind j = SelfAlignIn(L, it.Ctx, in v, true, out AlignOverflowKind jo);
        if (j == AlignKind.Baseline || j == AlignKind.LastBaseline)
        {
            // Box Alignment 3 §9.3: a baseline in the inline axis falls back to start (first) or safe end (last).
            if (j == AlignKind.LastBaseline && cx.LaneAxis != 1)
            {
                // A group on the side the box's own flow starts from (a box flowing right to left in a left-to-right grid) sits at the start.
                j = it.JL && !it.GEnd ? AlignKind.Start : AlignKind.End;
                jo = AlignOverflowKind.Safe;
            }
            else
            {
                j = AlignKind.Start;
                if (L.Ctx[0].LaneAxis < 0 && it.JB && it.GEnd)
                {
                    j = AlignKind.End;
                    jo = AlignOverflowKind.Safe;
                }
            }
        }

        if (cx.LaneAxis == 1 && j == AlignKind.Normal)
        {
            j = AlignKind.Start; // Grid 3 §6.4: in the stacking axis only an explicit stretch stretches; normal behaves as the start.
        }

        if (cx.LaneAxis == 1 ? cbox.Values.GridLanesFillReverse : cx.LaneAxis == 0 && cbox.Values.GridLanesTrackReverse)
        {
            j = j switch { AlignKind.FlexStart => AlignKind.End, AlignKind.FlexEnd => AlignKind.Start, _ => j };
        }

        bool widthAuto = v.Width.Kind is LengthKind.Auto or LengthKind.Stretch || v.WidthIsIntrinsic;
        bool stretch = (isSubgridInline || IsStretchLike(j, it.Replaced) && widthAuto) && !msAuto && !meAuto;
        if (_lanesFit && !isSubgridInline)
        {
            // Grid 3 §4.4: items are stacked at their fit-content size; stretching happens once the alignment containers are known.
            stretch = false;
        }

        // A scrollbar never makes a box wider than its area or its own width ask for (see ResolveWidthBesideGutter).
        double gutter = GutterWidth(it.Box, in v);
        double availContent = Math.Max(-gutter, areaW - ms - me - ph);
        double borderW;
        if (it.Replaced)
        {
            double rowBasis = (v.Height.IsPercentage || v.MaxHeight.IsPercentage || v.MinHeight.IsPercentage) && b.Index < _gridRowLength.Length ? _gridRowLength[b.Index] : double.NaN;
            ReplacedContentSize(b, in v, areaW, rowBasis, ph, v.BorderTopWidth + v.BorderBottomWidth, availContent, out double rw, out double rh);
            // HTML 15.4: the 300 by 150 default of a replaced box with no size or ratio of its own is not an aspect ratio.
            bool hasRatio = rh > 0 && double.IsFinite(rw) && HasRatio(b, in v);
            it.NatRatio = hasRatio && v.Width.Kind == LengthKind.Auto && v.Height.Kind == LengthKind.Auto ? rw / rh : 0;
            if (stretch && j == AlignKind.Stretch)
            {
                double ratio = hasRatio ? rw / rh : 0;
                rw = availContent;
                rh = ratio > 0 ? rw / ratio : rh;
            }

            borderW = rw + ph;
            it.MeasH = rh + v.BorderTopWidth + v.BorderBottomWidth + BlockPad(v.PaddingTop, areaW) + BlockPad(v.PaddingBottom, areaW);
            if (!double.IsFinite(it.MeasH))
            {
                it.MeasH = 0;
            }
        }
        else
        {
            // CSS Values 5: calc-size(auto, ...) works on the width this item would get as auto: the area for a stretching item, else fit-content.
            if (v.Width.Kind == LengthKind.CalcSize || v.MaxWidth.Kind == LengthKind.CalcSize)
            {
                if (IsStretchLike(j, it.Replaced) && !msAuto && !meAuto)
                {
                    _calcSizeAuto = availContent;
                }
                else
                {
                    GetIntrinsic(b, out double cimin, out double cimax);
                    _calcSizeAuto = Math.Min(cimax, Math.Max(cimin, availContent));
                }
            }

            double cwv = isSubgridInline ? availContent : v.WidthIsIntrinsic ? double.NaN : ResolveWidthBesideGutter(b, v.Width, areaW, ph, gutter, v.BoxSizing, availContent, false);
            double maxW = isSubgridInline ? double.NaN : ResolveWidthBesideGutter(b, v.MaxWidth, areaW, ph, gutter, v.BoxSizing, availContent, false);
            // calc-size(auto, ...) as a minimum works on 0 here: the content-based minimum is the tracks' business (section 6.6).
            _calcSizeAuto = 0;
            if (v.MinWidth.Kind == LengthKind.CalcSize && !v.IsScrollContainer && v.MinWidth.CalcSize!.Basis.Kind != LengthKind.Auto)
            {
                GetIntrinsic(b, out double aimin, out _);
                _calcSizeAuto = double.IsNaN(cwv) ? aimin : Math.Min(aimin, cwv);
            }

            double minW = isSubgridInline ? 0 : ResolveWidthBesideGutter(b, v.MinWidth, areaW, ph, gutter, v.BoxSizing, availContent, true);
            _calcSizeAuto = double.NaN;
            if (double.IsNaN(cwv) && !isSubgridInline && v.AspectRatio > 0 && v.Width.Kind == LengthKind.Auto)
            {
                // Grid 2 §6.2 and CSS Sizing 4 §5.1: a box with a preferred aspect ratio takes its inline size from a definite block size;
                // otherwise `normal` stretches it in the inline axis, unless the block axis is explicitly stretched (then the
                // width follows the final height, see PlaceGridItem).
                double pvv = v.BorderTopWidth + v.BorderBottomWidth + BlockPad(v.PaddingTop, areaW) + BlockPad(v.PaddingBottom, areaW);
                // A percentage block size resolves against the grid area when its rows are fixed (Grid 2 §6.2).
                double ratioBasis = v.Height.Kind == LengthKind.Percent && AreaRowsOf(L, ii, out double rowsLength) ? rowsLength : double.NaN;
                RatioTransfer(in v, ratioBasis, it.MT, it.MB, ph, pvv, out double ratioW, out double tMin, out double tMax);
                minW = double.IsNaN(minW) ? tMin : Math.Max(minW, tMin);
                maxW = double.IsNaN(maxW) ? (double.IsPositiveInfinity(tMax) ? double.NaN : tMax) : Math.Min(maxW, tMax);
                if (!double.IsNaN(ratioW) && j != AlignKind.Stretch)
                {
                    cwv = ratioW;
                    stretch = false;
                }
                else if (SelfAlignIn(L, it.Ctx, in v, false, out _) == AlignKind.Stretch && j != AlignKind.Stretch)
                {
                    stretch = false;
                }

                if (!stretch && !it.Replaced && StretchedRatioWidth(L, ii, in v, out double fromRow))
                {
                    GetIntrinsic(b, out double contentMin, out _);
                    cwv = v.MinWidth.Kind == LengthKind.Auto && !v.IsScrollContainer ? Math.Max(fromRow, contentMin) : fromRow;
                }
            }

            if (double.IsNaN(cwv) && (cx.LaneAxis == 1 && !_lanesMeasure || cx.LaneAxis < 0 && !stretch) && v.IsFlowRoot && (v.Frame == FlowFrame.HorizontalTb) != (v.OwnFrame == FlowFrame.HorizontalTb) && (cx.LaneAxis < 0 ? AreaRowsOf(L, ii, out double lineLength) : FixedRowsOf(L, ii, out lineLength)))
            {
                // An orthogonal item in row lanes, or in rows of a known height, is as wide as its content is tall, which depends on the length its area gives its lines
                // (CSS Writing Modes 4 section 7.3.1).
                // The flow root takes its own margins off the room it is given; lanes hand it their length with them already off.
                double lineRoom = cx.LaneAxis < 0 ? lineLength : Math.Max(0, lineLength - BlockMargin(v.MarginTop, areaW) - BlockMargin(v.MarginBottom, areaW));
                MeasureFlowRoot(b, _out.Count == 0 ? default : _out.Root, in v, double.NaN, lineRoom, FixedPadding(b.Index, in v), 0, double.NaN, double.NaN, out double fw, out _);
                if (double.IsFinite(fw))
                {
                    cwv = Math.Max(0, fw);
                }
            }

            if (double.IsNaN(cwv))
            {
                if (stretch)
                {
                    cwv = availContent;
                }
                else
                {
                    GetIntrinsic(b, out double imin, out double imax);
                    cwv = Math.Min(imax, Math.Max(imin, availContent));
                }
            }

            if (!double.IsNaN(maxW))
            {
                cwv = Math.Min(cwv, maxW);
            }

            if (!double.IsNaN(minW))
            {
                cwv = Math.Max(cwv, minW);
            }

            borderW = Math.Max(-gutter, cwv) + ph;
        }

        if (it.UseForceW)
        {
            borderW = it.ForceW;
        }

        double free = areaW - (borderW + ms + me);
        double offset;
        if ((msAuto || meAuto) && free > 0)
        {
            if (msAuto && meAuto)
            {
                ms += free / 2;
                me += free / 2;
            }
            else if (msAuto)
            {
                ms += free;
            }
            else
            {
                me += free;
            }

            offset = ms;
        }
        else
        {
            double shift = 0;
            AlignKind eff = stretch ? AlignKind.Start : j;
            if (eff == AlignKind.Normal || eff == AlignKind.Stretch)
            {
                eff = AlignKind.Start;
            }

            if (mirrored && !((it.JB || it.JL) && L.Ctx[0].LaneAxis < 0))
            {
                // Start and end are those of the subgrid, which runs against the tracks' order. A baseline group's side is already
                // in the tracks' terms.
                eff = eff switch { AlignKind.Start or AlignKind.FlexStart => AlignKind.End, AlignKind.End or AlignKind.FlexEnd => AlignKind.Start, _ => eff };
            }

            switch (eff)
            {
                case AlignKind.End:
                case AlignKind.FlexEnd:
                    shift = free;
                    break;
                case AlignKind.SelfEnd:
                case AlignKind.SelfStart:
                    // The fraction is from the line-left side; the shift runs from the grid's inline start.
                    double fraction = SelfFraction(eff, in v, v.Frame, rtl, inlineAxis: true);
                    shift = free * (rtl ? 1 - fraction : fraction);
                    break;
                case AlignKind.Left:
                    shift = rtl ? free : 0;
                    break;
                case AlignKind.Right:
                    shift = rtl ? 0 : free;
                    break;
                case AlignKind.Center:
                    shift = free / 2;
                    break;
            }

            if (jo == AlignOverflowKind.Safe && free < 0)
            {
                shift = 0;
            }

            offset = ms + shift + (it.JB || it.JL ? (it.GEnd && (it.JL || L.Ctx[0].LaneAxis < 0) ? -it.ShimX : it.ShimX) : 0);
        }

        it.X = areaStart + offset;
        it.W = double.IsFinite(borderW) ? Math.Max(0, borderW) : 0;
        borderW = it.W;
        it.StretchW = stretch;
        it.J = j;
        it.JO = jo;
        // Physical used margins (own margins only; the extras are positional).
        double ownS = ms - it.ES0, ownE = me - it.EE0;
        if (msAuto && !(free > 0))
        {
            ownS = 0;
        }

        if (meAuto && !(free > 0))
        {
            ownE = 0;
        }

        it.ML = rtl ? ownE : ownS;
        it.MR = rtl ? ownS : ownE;

        if (it.Child >= 0)
        {
            ref GCtx child = ref L.Ctx[it.Child];
            child.CW = Math.Max(0, borderW - child.BpL - child.BpR);
            ResolveSubgridPercentGap(L, it.Child, 0, child.CW);
            if (child.Sub0)
            {
                child.Org0 = it.X + (L.Ctx[child.Owner0].Rtl ? child.BpR : child.BpL);
            }
        }
    }

    // ---- items: measuring ----

    /// <summary>Lays an item out at its inline size to learn its block size and baseline, then discards the fragments.</summary>
    private void MeasureItem(GridLevel L, int ii, bool needBaseline, bool needLast = false)
    {
        needBaseline |= needLast;
        ref GItem it = ref L.Item[ii];
        Box b = _boxes.Make(it.Box);
        ref readonly ComputedValues v = ref b.Values;
        ref GCtx cx = ref L.Ctx[it.Ctx];
        // Grid 2 §6: percentages of an item's margins and padding are of its grid area's inline size, once the columns are sized.
        double areaW = it.HasAreaWidth && cx.LaneAxis < 0 ? it.AreaWidth : cx.CW;
        double basisW = double.IsNaN(areaW) ? 0 : areaW;
        double mt = BlockMargin(v.MarginTop, basisW), mb = BlockMargin(v.MarginBottom, basisW);
        it.MT = mt;
        it.MB = mb;
        it.Shim = 0;
        it.MeasLastBase = double.NaN;
        if (it.Child >= 0)
        {
            ref GCtx child = ref L.Ctx[it.Child];
            if (!child.Sub1)
            {
                // A subgrid in columns only: its height is its own rows plus its edges.
                it.MeasH = child.CH + child.BpT + child.BpB;
                it.MeasBase = double.NaN;
                it.Measured = true;
                return;
            }

            it.MeasH = 0;
            it.MeasBase = double.NaN;
            it.Measured = true;
            return;
        }

        double pv = v.BorderTopWidth + v.BorderBottomWidth + BlockPad(v.PaddingTop, basisW) + BlockPad(v.PaddingBottom, basisW);
        if (it.Replaced)
        {
            // Computed with the width in ResolveInline.
            it.MeasBase = double.NaN;
            it.Measured = true;
            return;
        }

        if (v.Height.Kind == LengthKind.Px && !needBaseline)
        {
            ResolveHeights(in v, double.NaN, pv, mt, mb, it.W, Math.Max(0, it.W - FixedPadding(it.Box, in v)), out double sh, out double mnh, out double mxh, out _);
            it.MeasH = (double.IsNaN(sh) ? 0 : Math.Max(mnh, Math.Min(mxh, sh))) + pv;
            it.MeasBase = double.NaN;
            it.Measured = true;
            return;
        }

        // A measurement depends on the box's subtree, its inline size and the grid area width, so each is made once per layout:
        // without the memo every grid nested in a grid is laid out twice per level (measure, then place), doubling per level.
        // Besides the box, its inline size and the area width, the layout reads the margins it is given, the intrinsic mode (the measuring
        // convention) and the row length a percentage height resolves against (the grid sizes items a second time against another one).
        double memoX = 0.0009765625 + it.ML + (it.MR * 4194304.0) + (_gridIntrinsicMode * 1099511627776.0);
        double memoY = b.Index < _gridRowLength.Length ? _gridRowLength[b.Index] : double.NaN;
        if (!needLast && MemoLookup(b.Index, it.W, double.NaN, areaW, double.NaN, out double memoH, out double memoBase, memoX, memoY))
        {
            it.MeasH = memoH;
            it.MeasBase = memoBase;
            it.Measured = true;
            return;
        }

        Fragment parent = new(_out, L.Ctx[0].Frag);
        // A container measured before any fragment exists (a relayout from the change) hangs its trials from no parent.
        FragmentMark mark = parent.Index < 0 ? _out.MarkRoot() : _out.Mark(parent);
        int savedAbs = _absCount;
        _shrinkNext = false;
        _absForce = true;
        _absW = it.CBX != 0 ? Math.Max(0, it.W - it.ShimX) : it.W;
        double ml = it.ML, mr = it.MR;
        _absMl = ml;
        _absMr = mr;
        _absH = double.NaN;
        // A measurement is a trial: it is undone, and the bars it would give or take are not those of the item as it is placed.
        _trialNesting++;
        _measureNesting++;
        // A box that lines up on its baseline needs its height now: a percentage of rows of a known length resolves here.
        double containingH = cx.LaneAxis == 0 && double.IsFinite(cx.CH) ? cx.CH : needBaseline && cx.LaneAxis < 0 && v.Height.IsPercentage ? memoY : double.NaN;
        _measureWithItems = needLast && b.Context == FormattingContext.Flex;
        Fragment f = RunIndependent(b, parent, areaW, containingH, out _);
        _trialNesting--;
        _measureNesting--;
        _measureWithItems = false;
        _absForce = false;
        if (f.IsNull)
        {
            it.MeasH = pv;
            it.MeasBase = double.NaN;
        }
        else
        {
            Rect r = _out.BorderBoxOf(f.Index);
            it.MeasH = r.Height;
            it.MeasBase = WithinScroller(b, _out.BaselineOf(f.Index), r.Height);
            if (needLast)
            {
                it.MeasLastBase = WithinScroller(b, LastBaselineFromFragment(f, r.Height, true, it.Opp), r.Height);
            }

            MemoStore(b.Index, it.W, double.NaN, areaW, double.NaN, it.MeasH, it.MeasBase, memoX, memoY);
        }

        _out.Truncate(mark);
        MemoTruncate(mark.Count);
        _frag.DropPlansFrom(mark.Count);
        _absCount = savedAbs;
        it.Measured = true;
    }
}
