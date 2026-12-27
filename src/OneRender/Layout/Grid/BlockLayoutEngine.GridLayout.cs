using OneRender.Style;
using OneRender.Tree;

namespace OneRender.Layout;

public sealed partial class BlockLayoutEngine
{
    /// <summary>0 while laying out; 1 / 2 while measuring a grid container's min-content / max-content width.</summary>
    private static bool HasFlexTrack(GridAxis ax)
    {
        for (int t = 0; t < ax.Count; t++)
        {
            if (ax.MaxKind[t] == TrackKind.Flex)
            {
                return true;
            }
        }

        return false;
    }

    private int _gridIntrinsicMode;

    // ---- final layout: rows, alignment, fragments ----

    /// <summary>
    /// Places every item in its grid area (Grid 2 §11): the block-axis size and alignment, then the item's own layout at the used
    /// size. Contexts are visited parents first, so a subgrid's fragment exists before its items are added to it.
    /// </summary>
    private void LayoutGridItems(GridLevel L, int ni)
    {
        int absLo = _absCount;
        for (int k = 0; k < L.CtxCount; k++)
        {
            ref GCtx cx = ref L.Ctx[k];
            cx.OvL = cx.OvT = double.PositiveInfinity;
            cx.OvR = cx.OvB = double.NegativeInfinity;
            if (k == 0)
            {
                cx.CbFrag = _frames[ni].CbFrag;
                cx.TfFrag = _frames[ni].TfFrag;
            }
        }

        for (int k = 0; k < L.CtxCount; k++)
        {
            if ((++_counter & 63) == 0)
            {
                _token.ThrowIfCancellationRequested();
            }

            int first = L.Ctx[k].FirstItem, n = L.Ctx[k].ItemCount;
            for (int i = 0; i < n; i++)
            {
                if ((i & 255) == 255)
                {
                    _token.ThrowIfCancellationRequested();
                }

                PlaceGridItem(L, first + i);
            }

            QueueGridAbsolutes(L, k, ni);
        }

        PlaceGridAbsoluteDescendants(L, absLo);
        RecordGridGaps(L);
        RecordGridTracks(L);

        // Scrollable overflow flows from the deepest subgrid up to the container's frame.
        for (int k = L.CtxCount - 1; k >= 1; k--)
        {
            ref GCtx cx = ref L.Ctx[k];
            var frag = new Fragment(_out, cx.Frag);
            Rect bb = _out.BorderBoxOf(cx.Frag);
            double l = Math.Min(0, cx.OvL), t = Math.Min(0, cx.OvT);
            double r = Math.Max(bb.Width - cx.GutR, cx.OvR), b = Math.Max(bb.Height - cx.GutB, cx.OvB);
            _out.SetScrollableOverflow(frag, new Rect(l, t, r - l, b - t));
            // A subgrid that is a scroll container wants the bars its content calls for, as a block container does when it closes.
            ObserveScrollbarsAfterAbsolutes(cx.Frag);
            ref GCtx p = ref L.Ctx[cx.Parent];
            Box cbx = _boxes.Make(cx.Box);
            bool contains = cbx.Values.ContainsOverflow;
            bool clipX = contains || cbx.Values.OverflowX != OverflowKind.Visible, clipY = contains || cbx.Values.OverflowY != OverflowKind.Visible;
            p.OvL = Math.Min(p.OvL, bb.X + (clipX ? 0 : l));
            p.OvT = Math.Min(p.OvT, bb.Y + (clipY ? 0 : t));
            p.OvR = Math.Max(p.OvR, bb.X + (clipX ? bb.Width : r));
            p.OvB = Math.Max(p.OvB, bb.Y + (clipY ? bb.Height : b));
        }

        ref GCtx root = ref L.Ctx[0];
        ref Frame f = ref _frames[ni];
        {
            // CSS Overflow 3 §2.2 and Grid 2 §5.3: the tracks themselves are scrollable overflow of a grid that is a scroll container, items or not.
            // A grid that scrolls nothing itself only passes its items up, so empty tracks past the viewport add no scroll range.
            GridAxis tcols = L.AxisOf(0, 0), trows = L.AxisOf(0, 1);
            double tw = tcols.Count == 0 ? 0 : tcols.End[tcols.Count - 1], th = trows.Count == 0 ? 0 : trows.End[trows.Count - 1];
            ref readonly ComputedValues rootV = ref _boxes.Make(root.Box).Values;
            if ((tw > 0 || th > 0) && (rootV.OverflowX != OverflowKind.Visible || rootV.OverflowY != OverflowKind.Visible))
            {
                double cwid = double.IsNaN(root.CW) ? 0 : root.CW;
                // Reversed track or fill order puts the first tracks at the other edge (Grid 3 section 2.3).
                bool tracksRtl = root.Rtl != (root.LaneAxis == 0 ? rootV.GridLanesTrackReverse : root.LaneAxis == 1 && rootV.GridLanesFillReverse);
                double x0 = tracksRtl ? root.PadL + cwid - tw : root.PadL;
                // The padding at the end of the tracks joins them when they, not an item, reach furthest (Overflow 3 §2.2); layout then
                // does not add it a second time.
                Insets rp = _out.PaddingOf(root.Frag);
                bool tracksEndX = !(root.OvR > x0 + tw + 0.001) || root.OvR < root.OvL;
                bool tracksEndY = !(root.OvB > root.PadT + th + 0.001) || root.OvR < root.OvL;
                root.OvL = Math.Min(root.OvL, x0);
                // The tracks' far edge is where the in-flow content ends for the end padding; an item overflowing past it keeps its own extent.
                f.InflowEndX = Math.Max(f.InflowEndX, x0 + tw);
                root.OvT = Math.Min(root.OvT, root.PadT);
                root.OvR = Math.Max(root.OvR, x0 + tw);
                root.OvB = Math.Max(root.OvB, root.PadT + th);
                if (tracksEndY)
                {
                    // The end padding joins the tracks below too when they reach furthest; the block's close takes the larger of this and
                    // the in-flow end plus padding, so it is not counted twice.
                    root.OvB += rp.Bottom;
                }
                if (tracksEndX && !tracksRtl)
                {
                    root.OvR += rp.Right;
                    f.Flags |= FrameFlags.EndPaddingInOverflow;
                }
            }
        }

        if (root.OvR >= root.OvL)
        {
            f.OvL = Math.Min(f.OvL, root.OvL);
            f.OvT = Math.Min(f.OvT, root.OvT);
            f.OvR = Math.Max(f.OvR, root.OvR);
            f.OvB = Math.Max(f.OvB, root.OvB);
        }

        f.Cursor = double.IsNaN(root.CH) ? 0 : root.CH;
        GridAxis rows = L.AxisOf(0, 1);
        f.InflowEnd = f.ContentTop + (rows.Count == 0 ? 0 : Math.Max(0, rows.End[rows.Count - 1]));
        f.NextChild = -1;
        f.Flags |= FrameFlags.HasContent | FrameFlags.AnyChild;
        f.FirstBaseline = GridFirstBaseline(L);
    }

    /// <summary>Grid 2 §11.6: the first baseline is that of the first item in the first row (preferring baseline-aligned ones).</summary>
    private double GridFirstBaseline(GridLevel L) => GridFirstBaseline(L, 0, 0);

    /// <summary>
    /// The first baseline of the grid context <paramref name="k"/>, from its own border box top. An item that is itself a grid
    /// (a subgrid or a nested one) in the first row contributes the first baseline of its own first row (Grid 2 §11.6).
    /// </summary>
    private double GridFirstBaseline(GridLevel L, int k, int depth)
    {
        ref GCtx cx = ref L.Ctx[k];
        int best = -1;
        for (int i = 0; i < cx.ItemCount; i++)
        {
            ref GItem it = ref L.Item[cx.FirstItem + i];
            if (it.O1 != cx.Off1 || it.Frag < 0 || (it.Child >= 0 && depth > 32))
            {
                continue;
            }

            // Grid 2 section 11.6: items aligned on a baseline give the grid its own, those on their first before those on their last.
            if (best < 0 || BaselineRank(in it, cx.Off1) > BaselineRank(in L.Item[best], cx.Off1))
            {
                best = cx.FirstItem + i;
            }
        }

        if (best < 0)
        {
            return double.NaN;
        }

        ref GItem bi = ref L.Item[best];
        if (bi.Child >= 0)
        {
            // The nested grid's frag is its item's: its rows are measured from its own border box top.
            double inner = GridFirstBaseline(L, bi.Child, depth + 1);
            if (!double.IsNaN(inner))
            {
                return _out.BorderBoxOf(L.Ctx[bi.Child].Frag).Y + inner;
            }

            Rect cb = _out.BorderBoxOf(L.Ctx[bi.Child].Frag);
            return cb.Y + cb.Height;
        }

        Rect bb = _out.BorderBoxOf(bi.Frag);
        double baseline = BaselineRank(in bi, cx.Off1) == 1 && !double.IsNaN(bi.MeasLastBase) ? bi.MeasLastBase
            : WithinScroller(_boxes.Make(bi.Box), _out.BaselineOf(bi.Frag), bb.Height);
        if (double.IsNaN(baseline))
        {
            // CSS Align 3 §9.1: an item with no baseline of its own contributes one synthesized from its border box (its bottom edge).
            return bb.Y + bb.Height;
        }

        return bb.Y + baseline;
    }

    // An item aligned on its last baseline shares it with the row it ends in, so it speaks for the first row only when it ends there.
    private static int BaselineRank(in GItem it, int firstRow) => it.Baseline ? 2 : it.LastB && it.O1 + it.Span1 - 1 == firstRow ? 1 : 0;

    private void PlaceGridItem(GridLevel L, int ii)
    {
        ref GItem it = ref L.Item[ii];
        ref GCtx cx = ref L.Ctx[it.Ctx];
        Box b = _boxes.Make(it.Box);
        ref readonly ComputedValues v = ref b.Values;
        GridAxis ax0 = L.AxisOf(cx.Owner0, 0);
        GridAxis ax1 = L.AxisOf(cx.Owner1, 1);
        int s0 = Math.Min(it.O0, Math.Max(0, ax0.Count - 1)), e0 = Math.Min(Math.Max(it.O0 + it.Span0, 1), ax0.Count);
        double aw = ax0.Count == 0 ? 0 : Math.Max(0, ax0.End[Math.Max(e0 - 1, 0)] - ax0.Start[s0]);
        int s1 = Math.Min(it.O1, Math.Max(0, ax1.Count - 1)), e1 = Math.Min(Math.Max(it.O1 + it.Span1, 1), ax1.Count);
        double areaTop = ax1.Count == 0 ? 0 : ax1.Start[s1];
        double areaH = ax1.Count == 0 ? 0 : Math.Max(0, ax1.End[Math.Max(e1 - 1, 0)] - areaTop);
        double padV = v.BorderTopWidth + v.BorderBottomWidth + BlockPad(v.PaddingTop, aw) + BlockPad(v.PaddingBottom, aw);
        double padH = v.BorderLeftWidth + v.BorderRightWidth + Pad(v.PaddingLeft, aw) + Pad(v.PaddingRight, aw);
        bool sub1 = it.Child >= 0 && L.Ctx[it.Child].Sub1;
        double mt = BlockMargin(v.MarginTop, aw), mb = BlockMargin(v.MarginBottom, aw);
        bool mtAuto = v.MarginTop.IsAuto, mbAuto = v.MarginBottom.IsAuto;
        double basisH = Math.Max(0, areaH - it.ES1 - it.EE1);
        double avail = Math.Max(0, basisH - mt - mb);
        AlignKind a = SelfAlignIn(L, it.Ctx, in v, false, out AlignOverflowKind ao);
        if (cx.Sub1 && cx.Dir1 != L.Ctx[cx.Owner1].Dir1)
        {
            // Start and end are those of the subgrid, whose rows run against the order of the tracks they share.
            a = a switch { AlignKind.Start or AlignKind.FlexStart => AlignKind.End, AlignKind.End or AlignKind.FlexEnd => AlignKind.Start, _ => a };
        }
        if (cx.LaneAxis == 0)
        {
            // Grid 3 §6.4: in the stacking axis normal behaves as start, and a baseline falls back to its fallback alignment.
            a = a switch { AlignKind.Normal or AlignKind.Baseline => AlignKind.Start, AlignKind.LastBaseline => AlignKind.End, _ => a };
            if (_boxes.Make(cx.Box).Values.GridLanesFillReverse)
            {
                // The flow-relative positions (flow-start, flow-end) run against the physical direction when the stacking reverses.
                a = a switch { AlignKind.FlexStart => AlignKind.End, AlignKind.FlexEnd => AlignKind.Start, _ => a };
            }
        }

        else if (cx.LaneAxis == 1 && _boxes.Make(cx.Box).Values.GridLanesTrackReverse)
        {
            a = a switch { AlignKind.FlexStart => AlignKind.End, AlignKind.FlexEnd => AlignKind.Start, _ => a };
        }

        if (a is AlignKind.SelfStart or AlignKind.SelfEnd && OppositeBlockFlow(v.Frame, v.OwnFrame))
        {
            // Box Alignment 3 §6.1: self-start is the start of the box's own writing mode, and a box whose blocks stack against the grid's has it at the grid's end.
            a = a == AlignKind.SelfStart ? AlignKind.SelfEnd : AlignKind.SelfStart;
        }

        it.A = a;
        it.AO = ao;
        // Grids size the row axis's baseline groups in MeasureRowItems; grid lanes set their own shims and leave the edge unset.
        bool firstPref = a == AlignKind.Baseline && it.Baseline, lastPref = a == AlignKind.LastBaseline && it.LastB;
        bool baselineItem = cx.LaneAxis != 0 && (it.BEdge == 1 ? firstPref || lastPref : it.BEdge == 0 && firstPref);
        bool endBaseline = cx.LaneAxis != 0 && (it.BEdge == 2 ? firstPref || lastPref : it.BEdge == 0 && lastPref);
        double h;
        if (sub1)
        {
            h = avail;
        }
        else
        {
            ResolveHeights(in v, cx.LaneAxis == 0 && double.IsFinite(cx.CH) ? cx.CH : basisH, padV, mt, mb, it.W, Math.Max(0, it.W - padH), out double specH, out double minH, out double maxH, out double ratioH);
            bool heightAuto = v.Height.Kind is LengthKind.Auto or LengthKind.Stretch || v.HeightIsIntrinsic;
            bool stretch = heightAuto && !mtAuto && !mbAuto && (it.Replaced ? a == AlignKind.Stretch : a is AlignKind.Normal or AlignKind.Stretch);
            // Grid 2 §6.2: with a preferred aspect ratio, `normal` in the block axis behaves as `start`: the height follows the width. An
            // explicit stretch in the block axis wins, unless the inline axis is explicitly stretched too (then the ratio is ignored).
            bool ratioItem = !it.Replaced && v.AspectRatio > 0 && heightAuto && !v.HeightIsIntrinsic;
            bool jStretchExplicit = SelfAlignIn(L, it.Ctx, in v, true, out _) == AlignKind.Stretch && !v.MarginLeft.IsAuto && !v.MarginRight.IsAuto;
            bool replRatio = it.Replaced && it.NatRatio > 0 && a == AlignKind.Stretch && heightAuto;
            bool widthFromHeight = (ratioItem || replRatio) && a == AlignKind.Stretch && !jStretchExplicit && v.Width.Kind == LengthKind.Auto && !double.IsNaN(avail);
            if (ratioItem && a != AlignKind.Stretch && !double.IsNaN(ratioH))
            {
                h = ratioH + padV;
            }
            else if (widthFromHeight && !mtAuto && !mbAuto)
            {
                h = Math.Max(minH, Math.Min(maxH, Math.Max(0, avail - padV))) + padV;
                double cw = replRatio ? Math.Max(0, (h - padV) * it.NatRatio) + padH : v.BoxSizing == BoxSizingKind.BorderBox && !v.AspectRatioAuto ? Math.Max(0, h * v.AspectRatio) : Math.Max(0, (h - padV) * v.AspectRatio) + padH;
                double freeW = aw - (cw + it.ML + it.MR);
                AlignKind ja = SelfAlignIn(L, it.Ctx, in v, true, out _);
                double dx = ja switch { AlignKind.End or AlignKind.FlexEnd => freeW, AlignKind.Center => freeW / 2, _ => 0 };
                if (cx.Rtl)
                {
                    dx = ja is AlignKind.End or AlignKind.FlexEnd ? 0 : dx;
                }

                it.X += dx - (cx.Rtl ? 0 : 0);
                it.W = cw;
            }
            else if (!it.Replaced && !double.IsNaN(specH) && !v.HeightIsIntrinsic)
            {
                h = Math.Max(minH, Math.Min(maxH, specH)) + padV;
            }
            else if (stretch)
            {
                h = Math.Max(minH, Math.Min(maxH, Math.Max(0, avail - padV))) + padV;
            }
            else
            {
                h = it.MeasH;
                if (!it.Replaced && !v.HeightIsIntrinsic && (v.MinHeight.Kind == LengthKind.Percent || v.MaxHeight.Kind == LengthKind.Percent) && !double.IsNaN(minH) && !double.IsNaN(maxH))
                {
                    // Sizing 3 section 5.2.1: a percentage min or max height unresolved while the row was sized applies to the content height
                    // against the area the row ended up with.
                    h = Math.Max(minH, Math.Min(maxH, Math.Max(0, h - padV))) + padV;
                }

                if (it.ContentBaseline != 0 && cx.LaneAxis != 1 && !it.Replaced)
                {
                    // Box Alignment 3 §7.1, §9.3: the room that lines its baseline up with its group is part of the item's own box.
                    h += it.Shim;
                }
            }
        }

        if (!double.IsFinite(h) || h < 0)
        {
            h = Math.Max(0, padV);
        }

        it.H = h;
        double free = basisH - (h + mt + mb);
        double shift = 0;
        double ownT = mt;
        if ((mtAuto || mbAuto) && free > 0 && !sub1)
        {
            if (mtAuto && mbAuto)
            {
                ownT += free / 2;
            }
            else if (mtAuto)
            {
                ownT += free;
            }
        }
        else if (!sub1)
        {
            switch (a)
            {
                case AlignKind.End:
                case AlignKind.FlexEnd:
                case AlignKind.SelfEnd:
                case AlignKind.LastBaseline:
                    shift = free;
                    break;
                case AlignKind.Baseline when endBaseline:
                    shift = free;
                    break;
                case AlignKind.Center:
                    shift = free / 2;
                    break;
            }

            if (baselineItem || (ao == AlignOverflowKind.Safe && free < 0))
            {
                shift = 0;
            }
        }

        it.Y = areaTop + it.ES1 + ownT + shift + (baselineItem ? it.Shim : 0) - (endBaseline ? it.Shim : 0);
        if (!double.IsFinite(it.Y))
        {
            it.Y = areaTop;
        }

        if (cx.Swap && !cx.Sub1 && it.Child < 0 && cx.Parent >= 0 && cx.Dir1 != L.Ctx[0].Dir1 && double.IsFinite(cx.CH))
        {
            // Grid 2 §9.1, Writing Modes 4 §7.3: the tracks a subgrid keeps for itself along the level's block axis follow the subgrid's
            // own inline direction, which runs against the level's here (a vertical subgrid with direction rtl starts at the bottom).
            it.Y = cx.CH - it.Y - h;
        }

        double ox0 = cx.Sub0 ? cx.Org0 : 0, oy1 = cx.Sub1 ? cx.Org1 : 0;
        double lx = it.X - ox0;
        double mirrorBasis = cx.CW;
        if (cx.Rtl && cx.LaneAxis == 0 && _boxes.Make(cx.Box).Values.GridLanesTrackReverse)
        {
            // Reversed against the right-to-left direction, the tracks start at the left edge: they hang from it when they overflow.
            mirrorBasis = Math.Max(mirrorBasis, ax0.Count == 0 ? 0 : ax0.End[ax0.Count - 1]);
        }

        double px = (cx.Sub0 ? L.Ctx[cx.Owner0].Rtl : cx.Rtl) ? mirrorBasis - lx - it.W : lx;
        double localX = cx.PadL + px;
        double localY = cx.PadT + (it.Y - oy1);
        RelativeOffset(in v, aw, basisH, cx.Rtl, out double relDx, out double relDy);
        var parent = new Fragment(_out, cx.Frag);
        Fragment frag;
        if (it.Child >= 0)
        {
            frag = _out.AddBox(parent, b, new Rect(localX + relDx, localY + relDy, it.W, h));
            _out.SetEdges(frag, new Insets(v.BorderTopWidth, v.BorderRightWidth, v.BorderBottomWidth, v.BorderLeftWidth),
                new Insets(BlockPad(v.PaddingTop, aw), Pad(v.PaddingRight, aw), BlockPad(v.PaddingBottom, aw), Pad(v.PaddingLeft, aw)));
            _out.SetBaseline(frag, double.NaN);
            ref GCtx child = ref L.Ctx[it.Child];
            child.Frag = frag.Index;
            child.CbFrag = v.Position != PositionKind.Static || v.WillChangePosition || v.CreatesTransformContext || (v.CreatesFilterContainingBlock && frag.Index != 0) ? frag.Index : cx.CbFrag;
            child.TfFrag = v.CreatesTransformContext || (v.CreatesFilterContainingBlock && frag.Index != 0) ? frag.Index : cx.TfFrag;
            if (child.Sub1)
            {
                child.CH = Math.Max(0, h - child.BpT - child.BpB);
                child.Org1 = it.Y + child.BpT;
                ResolveSubgridPercentGap(L, it.Child, 1, child.CH);
            }
            else
            {
                // The subgrid's own rows were sized before the item's final height was known: auto rows now take the extra room.
                double room = Math.Max(0, h - child.BpT - child.BpB);
                if (room > child.CH + 1e-6)
                {
                    ref readonly ComputedValues cv = ref _boxes.Make(child.Box).Values;
                    GridAxis own = L.AxisOf(it.Child, 1);
                    if (HasFlexTrack(own))
                    {
                        // Flexible rows resolve against the height the item ended up with (Grid 2 §11.7).
                        child.CH = room;
                        SizeRowsOf(L, it.Child, definiteHeight: true);
                    }
                    else if ((LogicalAxis(in child, 1) == 0 ? cv.JustifyContent : cv.AlignContent) is AlignKind.Normal or AlignKind.Stretch)
                    {
                        GridTrackSizer.StretchAuto(own, room, double.NaN);
                    }

                    AlignTracks(own, in cv, LogicalAxis(in child, 1), room, false);
                    child.CH = room;
                }
            }
        }
        else
        {
            double contentShim = it.ContentBaseline != 0 && cx.LaneAxis != 1 && !it.Replaced ? Math.Min(it.Shim, Math.Max(0, h - padV)) : 0;
            frag = LayoutGridLeaf(L, ii, b, in v, aw, areaH, h, padH, padV + contentShim);
            if (it.CBX != 0 && it.ShimX > 0 && !frag.IsNull && (it.CBX == 1) == (v.OwnFrame != FlowFrame.VerticalRl))
            {
                // The shim of a column-axis content baseline is padding on the box's block-start side (first baseline) or block-end side
                // (last). The content sits in the box's own frame, so it only moves when that side is the top or left one.
                if (v.OwnFrame == FlowFrame.HorizontalTb)
                {
                    ShiftContent(frag, it.ShimX);
                }
                else
                {
                    ShiftContentX(frag, it.ShimX);
                }
            }

            if (it.CBX != 0 && it.ShimX > 0 && !frag.IsNull)
            {
                AddShimPadding(frag, true, (it.CBX == 1) == (v.OwnFrame != FlowFrame.VerticalRl), it.ShimX);
            }
            // A box whose blocks stack against the grid's lays its content out from the side it started on: the shim is padding on its
            // block-start side (first baseline) or block-end side (last), which is the left one only for vertical-lr (first) or vertical-rl (last).
            bool shiftsContent = it.Opp ? (it.ContentBaseline == 1 ? v.OwnFrame != FlowFrame.VerticalRl : v.OwnFrame == FlowFrame.VerticalRl) : it.ContentBaseline == 1;
            if (contentShim > 0 && shiftsContent && !frag.IsNull)
            {
                // The first-baseline shim sits above the content (as extra block-start padding); the last-baseline one sits below it, where the
                // content already ends.
                if (it.Opp)
                {
                    ShiftContentX(frag, contentShim);
                }
                else
                {
                    ShiftContent(frag, contentShim);
                }
            }

            if (contentShim > 0 && !frag.IsNull)
            {
                AddShimPadding(frag, false, it.Opp ? it.ContentBaseline == 2 : shiftsContent, contentShim);
            }

            if (frag.IsNull)
            {
                it.Frag = -1;
                return;
            }

            _out.SetBorderBox(frag, new Rect(localX + relDx, localY + relDy, it.W, h));
            // CSS Overflow 3 §2.2: what an item clips or scrolls stays in it; only its border box counts for the grid.
            Rect ov = _out.OverflowOf(frag.Index);
            if (b.Index != _vpSource)
            {
                ov = ClippedOverflow(in v, ov, it.W, h);
            }

            double gL = Math.Min(0, ov.X), gT = Math.Min(0, ov.Y), gR = Math.Max(it.W, ov.X + ov.Width), gB = Math.Max(h, ov.Y + ov.Height);
            TransformOverflow(in v, it.W, h, ref gL, ref gT, ref gR, ref gB);
            cx.OvL = Math.Min(cx.OvL, localX + relDx + gL);
            cx.OvT = Math.Min(cx.OvT, localY + relDy + gT);
            cx.OvR = Math.Max(cx.OvR, localX + relDx + gR);
            cx.OvB = Math.Max(cx.OvB, localY + relDy + gB);
        }

        it.Frag = frag.Index;
    }

    /// <summary>
    /// Box Alignment 3 §5.4: baseline content-alignment increases the box's padding, so a background clipped to the content box leaves the
    /// added space out. The padding goes on the side the content was moved away from (<paramref name="atStart"/>), or the opposite one.
    /// </summary>
    /// <param name="frag">The item's fragment.</param>
    /// <param name="alongX">Whether the shim runs along the horizontal axis of the grid's frame, rather than the vertical one.</param>
    /// <param name="atStart">Whether the padding is on the left or top side.</param>
    /// <param name="shim">The added padding, in px.</param>
    private void AddShimPadding(Fragment frag, bool alongX, bool atStart, double shim)
    {
        Insets p = _out.PaddingOf(frag.Index);
        double t = p.Top, r = p.Right, b = p.Bottom, l = p.Left;
        if (alongX)
        {
            if (atStart) { l += shim; } else { r += shim; }
        }
        else if (atStart)
        {
            t += shim;
        }
        else
        {
            b += shim;
        }

        _out.SetEdges(frag, _out.BorderOf(frag.Index), new Insets(t, r, b, l));
    }

    private void ShiftContentX(Fragment frag, double dx)
    {
        for (int c = _out.FirstChildOf(frag.Index); c >= 0; c = _out.NextSiblingOf(c))
        {
            Rect cb = _out.BorderBoxOf(c);
            _out.SetBorderBox(new Fragment(_out, c), new Rect(cb.X + dx, cb.Y, cb.Width, cb.Height));
        }
    }

    private void ShiftContent(Fragment frag, double dy)
    {
        for (int c = _out.FirstChildOf(frag.Index); c >= 0; c = _out.NextSiblingOf(c))
        {
            Rect cb = _out.BorderBoxOf(c);
            _out.SetBorderBox(new Fragment(_out, c), new Rect(cb.X, cb.Y + dy, cb.Width, cb.Height));
        }
    }

    private Fragment LayoutGridLeaf(GridLevel L, int ii, Box b, in ComputedValues v, double areaW, double areaH, double h, double padH, double padV)
    {
        ref GItem it = ref L.Item[ii];
        var parent = new Fragment(_out, L.Ctx[it.Ctx].Frag);
        _shrinkNext = false;
        if (it.Replaced)
        {
            _gridReplacedForce = true;
            _absRepW = Math.Max(0, it.W - padH);
            _absRepH = Math.Max(0, h - padV);
        }
        else
        {
            _absForce = true;
            // The room a column-axis content baseline adds is padding of the box: the lines are laid out in what is left of it.
            _absW = it.CBX != 0 ? Math.Max(0, it.W - it.ShimX) : it.W;
            _absMl = it.ML;
            _absMr = it.MR;
            _absH = Math.Max(0, h - padV);
        }

        // Grid 3 section 6.6: the stacking axis of lanes has no tracks, so a percentage block size resolves against the container's content box.
        double basisH = L.Ctx[it.Ctx].LaneAxis == 0 && double.IsFinite(L.Ctx[it.Ctx].CH) ? L.Ctx[it.Ctx].CH : areaH - it.ES1 - it.EE1;
        Fragment f = RunIndependent(b, parent, areaW, basisH, out _);
        _absForce = false;
        _gridReplacedForce = false;
        _ = v;
        return f;
    }

    // ---- absolutely positioned children (Grid 2 §10) ----

    /// <summary>
    /// Grid 2 §10.1: a positioned box whose containing block is a grid container, even through other boxes, takes the grid area its
    /// placement names as the containing block. Boxes that are children of the container are handled by <see cref="QueueGridAbsolutes"/>.
    /// </summary>
    private void PlaceGridAbsoluteDescendants(GridLevel L, int absLo)
    {
        Dictionary<int, int>? byFrag = null;
        for (int i = absLo; i < _absCount; i++)
        {
            ref AbsEntry e = ref _abs[i];
            if (e.Cb < 0 || e.Fixed || e.HasGridArea || e.HasArea)
            {
                continue;
            }

            Box c = _boxes.Make(e.Box);
            ref readonly ComputedValues av = ref c.Values;
            if (av.GridColumnStart.Kind == GridLineKind.Auto && av.GridColumnEnd.Kind == GridLineKind.Auto
                && av.GridRowStart.Kind == GridLineKind.Auto && av.GridRowEnd.Kind == GridLineKind.Auto)
            {
                continue;
            }

            if (byFrag is null)
            {
                byFrag = new Dictionary<int, int>();
                for (int k = 0; k < L.CtxCount; k++)
                {
                    byFrag.TryAdd(L.Ctx[k].Frag, k);
                }
            }

            if (!byFrag.TryGetValue(e.Cb, out int ck))
            {
                continue;
            }

            ref GCtx cx = ref L.Ctx[ck];
            if (e.Parent == cx.Frag || cx.CbFrag != cx.Frag)
            {
                continue;
            }

            GridAreaLines(L, ck, ref cx, c, out _, out _, out double t0, out double t1, out double a, out double z, out double ta, out double tz, out _);
            _ = t0;
            _ = t1;
            Insets border = _out.BorderOf(cx.Frag);
            double padL = cx.PadL - border.Left, padT = cx.PadT - border.Top;
            e.HasGridArea = true;
            e.GridAreaL = double.IsNaN(a) ? double.NaN : padL + a;
            e.GridAreaR = double.IsNaN(z) ? double.NaN : padL + z;
            e.GridAreaT = double.IsNaN(ta) ? double.NaN : padT + ta;
            e.GridAreaB = double.IsNaN(tz) ? double.NaN : padT + tz;
        }
    }


    // The place of each child box of a grid container among its siblings, for FollowsInTree. A stamp tells this call's entries from stale ones.
    private int[] _childRank = new int[16];
    private int[] _childRankStamp = new int[16];
    private int _childRankCall;

    private void RankChildBoxes(int container)
    {
        _childRankCall++;
        int n = 0;
        for (Box b = _boxes.Make(container).FirstChild; !b.IsNull; b = b.NextSibling)
        {
            if (b.Index >= _childRank.Length)
            {
                int size = Math.Max(b.Index + 1, _childRank.Length * 2);
                Array.Resize(ref _childRank, size);
                Array.Resize(ref _childRankStamp, size);
            }

            _childRank[b.Index] = ++n;
            _childRankStamp[b.Index] = _childRankCall;
        }
    }

    /// <summary>Whether box <paramref name="other"/> comes after box <paramref name="box"/> in tree order, for two children of the container ranked last.</summary>
    private bool FollowsInTree(int other, int box)
    {
        if ((uint)other < (uint)_childRank.Length && (uint)box < (uint)_childRank.Length
            && _childRankStamp[other] == _childRankCall && _childRankStamp[box] == _childRankCall)
        {
            return _childRank[other] > _childRank[box];
        }

        return other > box;
    }

    /// <summary>
    /// Whether the sibling fragment paints after an absolutely positioned child box of the container ranked last: in order-modified
    /// document order, where the positioned box counts as <c>order</c> 0 (Flexbox §5.4.1, Grid 2 §9).
    /// </summary>
    private bool PaintsAfterPositioned(int sibling, int box)
    {
        if ((FragmentKind)_out.KindOf(sibling) != FragmentKind.Box)
        {
            return false;
        }

        int other = _out.BoxOf(sibling);
        ref readonly ComputedValues v = ref _boxes.Make(other).Values;
        int order = v.Position is PositionKind.Absolute or PositionKind.Fixed ? 0 : v.Order;
        return order > 0 || (order == 0 && FollowsInTree(other, box));
    }

    private void QueueGridAbsolutes(GridLevel L, int k, int ni)
    {
        ref GCtx cx = ref L.Ctx[k];
        if (cx.AbsCount == 0)
        {
            return;
        }

        Frame tf = _frames[ni];
        tf.Frag = cx.Frag;
        tf.CbFrag = cx.CbFrag;
        tf.TfFrag = cx.TfFrag;
        tf.Flags = cx.Rtl ? FrameFlags.Rtl : FrameFlags.None;
        tf.ContentLeft = cx.PadL;
        tf.ContentTop = cx.PadT;
        tf.ContentWidth = double.IsNaN(cx.CW) ? 0 : cx.CW;
        bool areaCb = cx.CbFrag == cx.Frag;
        Insets border = _out.BorderOf(cx.Frag);
        Insets padding = _out.PaddingOf(cx.Frag);
        RankChildBoxes(cx.Box);
        for (int i = 0; i < cx.AbsCount; i++)
        {
            if (_absCount >= MaxAbsolute)
            {
                return;
            }

            Box c = _boxes.Make(L.Abs[cx.AbsFirst + i]);
            int before = _absCount;
            Enqueue(in tf, c, tf.ContentLeft, tf.ContentLeft + tf.ContentWidth, tf.ContentTop);
            if (_absCount == before)
            {
                continue;
            }

            // CSS2 Appendix E: positioned boxes paint in tree order, so the placeholder stands before the first item that follows the box
            // in the document, not after every item. Box slots are reused by edits, so the order is the boxes' places among their siblings.
            int placeholder = _abs[_absCount - 1].Frag;
            for (int sib = _out.FirstChildOf(cx.Frag); sib >= 0 && sib != placeholder; sib = _out.NextSiblingOf(sib))
            {
                if (PaintsAfterPositioned(sib, c.Index))
                {
                    _out.MoveBefore(placeholder, sib);
                    break;
                }
            }

            ref readonly ComputedValues av = ref c.Values;
            if (av.GridColumnStart.Kind == GridLineKind.Auto && av.GridColumnEnd.Kind == GridLineKind.Auto
                && av.GridRowStart.Kind == GridLineKind.Auto && av.GridRowEnd.Kind == GridLineKind.Auto)
            {
                // Grid 2 §10.2: with no grid placement the static position is where the box would sit, aligned by its own alignment, in the container's content box.
                ref AbsEntry s = ref _abs[_absCount - 1];
                ref readonly ComputedValues cv = ref _boxes.Make(cx.Box).Values;
                s.HasArea = true;
                s.AreaX = cx.PadL;
                s.AreaY = cx.PadT;
                s.AreaW = double.IsNaN(cx.CW) ? 0 : cx.CW;
                s.AreaH = double.IsNaN(cx.CH) ? 0 : cx.CH;
                s.FracX = AbsFraction(in av, in cv, !cx.Swap, cx.Rtl);
                s.FracY = AbsFraction(in av, in cv, cx.Swap, false);
                AbsSafety(ref s, in cx, in av, in cv);
                LanesReverseStatic(ref s, in cx, in av, in cv);
                continue;
            }

            ref AbsEntry e = ref _abs[_absCount - 1];
            ref readonly ComputedValues gcv = ref _boxes.Make(cx.Box).Values;
            double l0, l1, t0, t1, a, z, ta, tz, w;
            GridAreaLines(L, k, ref cx, c, out l0, out l1, out t0, out t1, out a, out z, out ta, out tz, out w);
            if (!areaCb)
            {
                // Grid 2 §10.2: a box whose containing block is elsewhere has the static position of a sole grid item in an area that
                // coincides with the container's content box, whatever grid lines it names.
                if (av.Position == PositionKind.Fixed)
                {
                    // The static position of a fixed box is measured in the viewport; it keeps the content-box start.
                    continue;
                }

                e.HasArea = true;
                e.AreaX = cx.PadL;
                e.AreaY = cx.PadT;
                e.AreaW = w;
                e.AreaH = double.IsNaN(cx.CH) ? 0 : cx.CH;
                e.FracX = AbsFraction(in av, in gcv, !cx.Swap, cx.Rtl);
                e.FracY = AbsFraction(in av, in gcv, cx.Swap, false);
                AbsSafety(ref e, in cx, in av, in gcv);
                LanesReverseStatic(ref e, in cx, in av, in gcv);
                continue;
            }

            e.HasGridArea = true;
            e.StaticInArea = av.Position != PositionKind.Fixed && true;
            e.FracX = AbsFraction(in av, in gcv, !cx.Swap, cx.Rtl);
            e.FracY = AbsFraction(in av, in gcv, cx.Swap, false);
            AbsSafety(ref e, in cx, in av, in gcv);
            LanesReverseStatic(ref e, in cx, in av, in gcv);
            double padL = cx.PadL - border.Left, padT = cx.PadT - border.Top;
            _ = padding;
            if (!double.IsNaN(l0) || !double.IsNaN(l1))
            {
                e.GridAreaL = double.IsNaN(a) ? double.NaN : padL + a;
                e.GridAreaR = double.IsNaN(z) ? double.NaN : padL + z;
            }
            else
            {
                e.GridAreaL = e.GridAreaR = double.NaN;
            }

            e.GridAreaT = double.IsNaN(ta) ? double.NaN : padT + ta;
            e.GridAreaB = double.IsNaN(tz) ? double.NaN : padT + tz;
        }
    }

    /// <summary>
    /// Grid 3 §6.4 with fill-reverse: an out-of-flow box with no alignment of its own is placed where the content starts, which is
    /// the far end of the stacking axis.
    /// </summary>
    private static void LanesReverseStatic(ref AbsEntry e, in GCtx cx, in ComputedValues av, in ComputedValues cv)
    {
        if (cx.LaneAxis < 0 || !cv.GridLanesFillReverse)
        {
            return;
        }

        if (cx.LaneAxis == 0)
        {
            if (SelfAlign(in av, in cv, false, out _) is AlignKind.Normal or AlignKind.Auto)
            {
                e.FracY = 1;
            }
        }
        else if (SelfAlign(in av, in cv, true, out _) is AlignKind.Normal or AlignKind.Auto)
        {
            e.FracX = cx.Rtl ? 0 : 1;
        }
    }

    /// <summary>Track-space lines of a positioned box's grid placement in a grid context, flipped for rtl, relative to the context's content box.</summary>
    private static void GridAreaLines(GridLevel L, int k, ref GCtx cx, Box c, out double l0, out double l1, out double t0, out double t1, out double a, out double z, out double ta, out double tz, out double w)
    {
        GridAxis ax0 = L.AxisOf(cx.Owner0, 0), ax1 = L.AxisOf(cx.Owner1, 1);
        bool ownerRtl = cx.Sub0 ? L.Ctx[cx.Owner0].Rtl : cx.Rtl;
        // Grid 2 section 9: in a subgrid, line numbers and names are the subgrid's own; its first line is the parent grid line at Off.
        // The positioned box's placement names lines of this box's own axes: the level's other way round when it is orthogonal.
        ref readonly ComputedValues pv = ref c.Values;
        GridLine cs = cx.Swap ? pv.GridRowStart : pv.GridColumnStart, ce = cx.Swap ? pv.GridRowEnd : pv.GridColumnEnd;
        GridLine rs = cx.Swap ? pv.GridColumnStart : pv.GridRowStart, re = cx.Swap ? pv.GridColumnEnd : pv.GridRowEnd;
        AbsLines(cs, ce, ax0, cx.Sub0 ? L.AxisOf(k, 0) : ax0, cx.Sub0 ? cx.Off0 : 0, cx.Sub0 ? cx.Span0 : -1, ownerRtl ? cx.BpR : cx.BpL, ownerRtl ? cx.BpL : cx.BpR, cx.Sub0 && cx.Dir0 != L.Ctx[cx.Owner0].Dir0, out l0, out l1, cx.LaneAxis == 0 ? Math.Max(0, cx.Eff0) : 0);
        AbsLines(rs, re, ax1, cx.Sub1 ? L.AxisOf(k, 1) : ax1, cx.Sub1 ? cx.Off1 : 0, cx.Sub1 ? cx.Span1 : -1, cx.BpT, cx.BpB, cx.Sub1 && cx.Dir1 != L.Ctx[cx.Owner1].Dir1, out t0, out t1);
        w = double.IsNaN(cx.CW) ? 0 : cx.CW;
        a = double.IsNaN(l0) ? double.NaN : l0 - (cx.Sub0 ? cx.Org0 : 0);
        z = double.IsNaN(l1) ? double.NaN : l1 - (cx.Sub0 ? cx.Org0 : 0);
        if (ownerRtl)
        {
            (a, z) = (double.IsNaN(z) ? double.NaN : w - z, double.IsNaN(a) ? double.NaN : w - a);
        }

        ta = double.IsNaN(t0) ? double.NaN : t0 - (cx.Sub1 ? cx.Org1 : 0);
            tz = double.IsNaN(t1) ? double.NaN : t1 - (cx.Sub1 ? cx.Org1 : 0);
    }

    /// <summary>
    /// Where along the free space of the alignment container a box lands (0 start, 1 end) for a self-alignment value. <c>self-start</c> and
    /// <c>self-end</c> follow the box's own direction, <c>right</c> and <c>left</c> are physical in the inline axis and act as <c>start</c> in the block axis.
    /// </summary>
    /// <summary>
    /// <see cref="StaticFraction"/> for a positioned child of a grid container: <c>self-start</c> and <c>self-end</c> of a box in the other
    /// orientation than the container name the side its own inline (container block axis) or block (container inline axis) start lies on
    /// (Box Alignment 3 §4.2). Fractions are in the container's logical axes.
    /// </summary>
    private static double AbsFraction(in ComputedValues child, in ComputedValues container, bool inlineAxis, bool containerRtl)
    {
        AlignKind k = SelfAlign(in child, in container, inlineAxis, out _);
        bool childRtl = child.Direction == DirectionKind.Rtl;
        FlowFrame cf = container.OwnFrame, bf = child.OwnFrame;
        bool orthogonal = (cf == FlowFrame.HorizontalTb) != (bf == FlowFrame.HorizontalTb);
        if (!orthogonal || k is not (AlignKind.SelfStart or AlignKind.SelfEnd))
        {
            return StaticFraction(k, containerRtl, inlineAxis && childRtl, inlineAxis);
        }

        bool start = k == AlignKind.SelfStart;
        double f;
        if (cf != FlowFrame.HorizontalTb)
        {
            // A horizontal box in a vertical container.
            if (inlineAxis)
            {
                // The container's inline axis runs down the page; the box's block start is its top.
                f = cf == FlowFrame.SidewaysLr ? 1 : 0;
                f = containerRtl ? 1 - f : f;
            }
            else
            {
                // The container's block axis is horizontal; the box's inline start is its left edge (right when rtl).
                bool left = !childRtl;
                f = left == (cf == FlowFrame.VerticalRl) ? 1 : 0;
            }
        }
        else if (inlineAxis)
        {
            // A vertical box in a horizontal container: its block start is the right edge for vertical-rl, else the left.
            f = bf == FlowFrame.VerticalRl ? 1 : 0;
        }
        else
        {
            bool top = (bf != FlowFrame.SidewaysLr) != childRtl;
            f = top ? 0 : 1;
        }

        return start ? f : 1 - f;
    }

    private static void AbsSafety(ref AbsEntry e, in GCtx cx, in ComputedValues child, in ComputedValues container)
    {
        SelfAlign(in child, in container, !cx.Swap, out AlignOverflowKind x);
        SelfAlign(in child, in container, cx.Swap, out AlignOverflowKind y);
        e.SafeX = x == AlignOverflowKind.Safe;
        e.SafeY = y == AlignOverflowKind.Safe;
        e.StartRight = cx.Rtl;
    }

    // CSS Box Alignment 3 section 6.1: self-start and self-end are the sides where the box's own writing mode and direction start and end,
    // on whichever of the container's axes is aligned. The fraction is measured in the container's flow frame (the box's parent frame).
    private static double SelfFraction(AlignKind k, in ComputedValues box, bool containerRtl, bool inlineAxis)
    {
        if (k is not (AlignKind.SelfStart or AlignKind.SelfEnd))
        {
            return StaticFraction(k, containerRtl, false, inlineAxis);
        }

        FlowFrame container = box.Frame;
        bool vertical = inlineAxis ? container != FlowFrame.HorizontalTb : container == FlowFrame.HorizontalTb;
        // Whether the low end of the frame's axis is the page's top or left: lines of sideways-lr run up, blocks of vertical-rl run leftwards.
        bool frameLow = inlineAxis ? container != FlowFrame.SidewaysLr : container != FlowFrame.VerticalRl;
        bool startIsAtLow = StartIsLow(box.OwnFrame, box.Direction == DirectionKind.Rtl, vertical) == frameLow;
        return startIsAtLow == (k == AlignKind.SelfStart) ? 0 : 1;
    }

    internal static double StaticFraction(AlignKind k, bool containerRtl, bool childRtl, bool inlineAxis = true) => k switch
    {
        AlignKind.End or AlignKind.FlexEnd or AlignKind.LastBaseline => containerRtl ? 0 : 1,
        AlignKind.SelfEnd => childRtl ? 0 : 1,
        AlignKind.SelfStart => childRtl ? 1 : 0,
        AlignKind.Right => inlineAxis ? 1 : 0,
        AlignKind.Center => 0.5,
        AlignKind.Left => 0,
        _ => containerRtl ? 1 : 0,
    };

    /// <summary>Track-space positions of an absolutely positioned child's start and end lines; NaN for <c>auto</c> or a line outside the grid (the padding edge).</summary>
    // Grid 2 section 9: the outer lines of a subgrid lie inside its own border and padding, which the subgrid adds as extra margin to its first and last tracks.
    private static double EdgeInset(int rel, int subSpan, double insetStart, double insetEnd) =>
        subSpan < 0 ? 0 : rel == 0 ? insetStart : rel == subSpan ? -insetEnd : 0;

    // laneGap: in a grid-lanes container a line past the explicit grid names a lane that exists only implicitly, and its line sits where that
    // lane would start, one gap after the last lane; a plain grid's last line (and an explicit one) is the end edge of the last track.
    private static void AbsLines(GridLine start, GridLine end, GridAxis ax, GridAxis nameAx, int offset, int subSpan, double insetStart, double insetEnd, bool mirrored, out double p0, out double p1, double laneGap = 0)
    {
        p0 = p1 = double.NaN;
        int n = ax.Count;
        bool sLine = start.Kind == GridLineKind.Line, eLine = end.Kind == GridLineKind.Line;
        int s = sLine ? GridPlacer.LineIndex(start, nameAx.Explicit, nameAx.Names, false) : 0;
        int e = eLine ? GridPlacer.LineIndex(end, nameAx.Explicit, nameAx.Names, true) : 0;
        if (sLine && eLine)
        {
            // Grid 2 §8.3: lines that are the same line drop the end line (it is then `auto`); a start line after the end line swaps them.
            if (s == e)
            {
                eLine = false;
            }
            else if (s > e)
            {
                (s, e) = (e, s);
            }
        }

        // Grid 2 §10.1: a span next to a definite line is counted from that line, as for an in-flow item (a line past the implicit grid is then auto).
        bool endIsSpan = end.Kind == GridLineKind.Span && sLine, startIsSpan = start.Kind == GridLineKind.Span && eLine;
        if (endIsSpan)
        {
            e = GridPlacer.EndForSpan(s, end, nameAx.Explicit, nameAx.Names);
        }
        else if (startIsSpan)
        {
            s = GridPlacer.StartForSpan(e, start, nameAx.Explicit, nameAx.Names);
        }

        if (sLine || startIsSpan)
        {
            int own = s + nameAx.Before;
            int rel = mirrored && own >= 0 && own <= subSpan ? subSpan - own : own;
            int idx = rel + offset;
            if (own >= 0 && (subSpan < 0 || own <= subSpan) && idx >= 0 && idx <= n)
            {
                p0 = (idx == n ? (n == 0 ? 0 : ax.End[n - 1] + (own > nameAx.Before + nameAx.Explicit ? laneGap : 0)) : ax.Start[idx]) + EdgeInset(rel, subSpan, insetStart, insetEnd);
            }
        }

        if (eLine || endIsSpan)
        {
            int own = e + nameAx.Before;
            int rel = mirrored && own >= 0 && own <= subSpan ? subSpan - own : own;
            int idx = rel + offset;
            if (own >= 0 && (subSpan < 0 || own <= subSpan) && idx >= 0 && idx <= n)
            {
                p1 = (idx == n ? (n == 0 ? 0 : ax.End[n - 1] + (own > nameAx.Before + nameAx.Explicit ? laneGap : 0)) : ax.Start[idx]) + EdgeInset(rel, subSpan, insetStart, insetEnd);
            }
        }

        if (mirrored)
        {
            // The box's start line sits at the far end of the shared tracks; hand them back in track order.
            (p0, p1) = (p1, p0);
        }
    }

    // ---- intrinsic sizes ----

    /// <summary>The number of tracks a subgrid's own placement spans: an explicit span, the distance between two numbered lines, or the line-name list's count.</summary>
    private static int SubgridSpanOf(GridLine start, GridLine end, GridTrackList list)
    {
        if (start.Kind == GridLineKind.Span && end.Kind != GridLineKind.Span)
        {
            return Math.Clamp(start.Number, 1, GridTrackList.MaxTracks);
        }

        if (end.Kind == GridLineKind.Span && start.Kind != GridLineKind.Span)
        {
            return Math.Clamp(end.Number, 1, GridTrackList.MaxTracks);
        }

        if (start.Kind == GridLineKind.Line && end.Kind == GridLineKind.Line && start.Name is null && end.Name is null && start.Number > 0 && end.Number > start.Number)
        {
            return Math.Min(end.Number - start.Number, GridTrackList.MaxTracks);
        }

        GridLine s = start, e = end;
        AutoSubgridSpan(ref s, ref e, list);
        return Math.Clamp(s.Kind == GridLineKind.Span ? s.Number : e.Kind == GridLineKind.Span ? e.Number : 1, 1, GridTrackList.MaxTracks);
    }

    /// <summary>The min-content and max-content widths of a grid container's content (Grid 2 §11.1); false when grids nest too deeply.</summary>
    private bool GridIntrinsicSizes(Box b, out double min, out double max)
    {
        min = max = 0;
        if (_gridDepth >= MaxGridDepth)
        {
            return false;
        }

        GridLevel L = LevelAt(_gridDepth);
        _gridDepth++;
        int savedMode = _gridIntrinsicMode;
        int trimMark = _trimSaved.Count;
        try
        {
            L.Reset();
            int root = L.AddCtx();
            ref GCtx rc = ref L.Ctx[root];
            rc = default;
            rc.Box = b.Index;
            rc.LaneAxis = LaysOutAsLanes(in b.Values) ? LanesGridAxis(in b.Values) : -1;
            rc.Frag = -1;
            rc.Parent = -1;
            rc.FirstChild = -1;
            rc.NextSibling = -1;
            rc.Owner0 = rc.Owner1 = root;
            rc.CW = double.NaN;
            rc.CH = double.NaN;
            rc.MinCH = 0;
            rc.MaxCH = double.PositiveInfinity;
            rc.Rtl = b.Values.Direction == DirectionKind.Rtl;
            DirectionsOf(in b.Values, b.Values.OwnFrame, false, out rc.Dir0, out rc.Dir1);
            if (b.Values.GridTemplateRows.IsSubgrid)
            {
                // Grid 2 §9: measured on its own (as a contribution in the other axis), a subgrid still spans the rows its placement
                // names, so auto-placement fills that many rows instead of one.
                rc.Sub1 = true;
                rc.Span1 = SubgridSpanOf(b.Values.GridRowStart, b.Values.GridRowEnd, b.Values.GridTemplateRows);
            }

            if (rc.LaneAxis == 1)
            {
                // Grid 3 §5: row lanes whose row tracks repeat to fill need the container's block size to know how many lanes there are,
                // even when only the inline size is being measured.
                double pv = b.Values.BorderTopWidth + b.Values.BorderBottomWidth + BlockPad(b.Values.PaddingTop, 0) + BlockPad(b.Values.PaddingBottom, 0);
                ResolveHeights(in b.Values, double.NaN, pv, 0, 0, double.NaN, double.NaN, out double specH, out double minH, out double maxH, out _);
                rc.CH = specH;
                rc.MinCH = minH;
                rc.MaxCH = maxH;
            }

            rc.Gap0 = rc.Gap1 = double.NaN;
            rc.Eff0 = ResolveGap(b.Values.ColumnGap, double.NaN);
            rc.Eff1 = ResolveGap(b.Values.RowGap, double.NaN);
            BuildGrid(L);
            if (b.Values.Ext.MarginTrim != 0 && rc.LaneAxis < 0)
            {
                TrimGridItemMargins(L, in b.Values);
            }

            if (rc.LaneAxis == 1)
            {
                // Grid 3 §5: with the lanes running along the rows the stacking axis is the inline one. Its min-content size is the widest
                // item; its max-content size is the longest run of items packed into the rows at their max-content widths.
                ref GCtx lc = ref L.Ctx[0];
                lc.BpL = lc.BpR = lc.BpT = lc.BpB = 0;
                // Item heights are measured in trial layouts, which need some fragment to hang from; they are cut off again.
                lc.Frag = _out.Count > 0 ? 0 : -1;
                bool outerMeasure = _lanesMeasure;
                _lanesMeasure = true;
                try
                {
                    lc.CW = 1e7;
                    LanesLayout(L, -1, b);
                    max = _lanesExtent;
                    lc.CW = 0;
                    LanesLayout(L, -1, b);
                    // Grid 3 section 5: under a min-content constraint the stacking range is stacked from the items' min-content sizes.
                    min = _lanesExtent;
                }
                finally
                {
                    // Measuring may nest: a lanes container inside the one being measured is measured by this same path.
                    _lanesMeasure = outerMeasure;
                }

                max = Math.Max(min, max);
                return true;
            }

            if (rc.LaneAxis == 0)
            {
                // The repetition count of intrinsic auto repeats follows from the room the minimum width gives (Grid 3 section 3.1.1).
                LanesIntrinsicRepeat(L, 0);
            }

            GridAxis ax = L.AxisOf(0, 0);
            _gridIntrinsicMode = 1;
            SizeAllColumns(L);
            min = ax.Count == 0 ? 0 : ax.End[ax.Count - 1];
            _gridIntrinsicMode = 2;
            SizeAllColumns(L);
            max = ax.Count == 0 ? 0 : ax.End[ax.Count - 1];
            min = Math.Max(0, min);
            max = Math.Max(min, max);
            return true;
        }
        finally
        {
            RestoreTrimmedMargins(trimMark);
            _gridIntrinsicMode = savedMode;
            _gridDepth--;
        }
    }
}
