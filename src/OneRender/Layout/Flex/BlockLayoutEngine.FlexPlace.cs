using OneRender.Style;
using OneRender.Tree;

namespace OneRender.Layout;

public sealed partial class BlockLayoutEngine
{
    /// <summary>
    /// CSS Box Alignment 3 §5 and §6 inside a flex container: the space before the first item and between neighbours for
    /// <paramref name="n"/> items in <paramref name="free"/> px of free space (negative when they overflow).
    /// </summary>
    private static void Distribute(AlignKind k, AlignOverflowKind ov, double free, int n, bool startFlip, bool horizontal, bool leftIsStart, out double lead, out double between)
    {
        between = 0;
        AlignKind e;
        switch (k)
        {
            case AlignKind.Start:
            case AlignKind.SelfStart:
                e = startFlip ? AlignKind.FlexEnd : AlignKind.FlexStart;
                break;
            case AlignKind.End:
            case AlignKind.SelfEnd:
                e = startFlip ? AlignKind.FlexStart : AlignKind.FlexEnd;
                break;
            case AlignKind.Left:
                e = horizontal ? (leftIsStart ? AlignKind.FlexStart : AlignKind.FlexEnd) : (startFlip ? AlignKind.FlexEnd : AlignKind.FlexStart);
                break;
            case AlignKind.Right:
                // Box Alignment 3 section 5.1: left and right behave as start when the property's axis is not the physical horizontal one.
                e = horizontal ? (leftIsStart ? AlignKind.FlexEnd : AlignKind.FlexStart) : (startFlip ? AlignKind.FlexEnd : AlignKind.FlexStart);
                break;
            case AlignKind.Center:
            case AlignKind.FlexEnd:
            case AlignKind.SpaceBetween:
            case AlignKind.SpaceAround:
            case AlignKind.SpaceEvenly:
                e = k;
                break;
            default:
                e = AlignKind.FlexStart;
                break;
        }

        // Box Alignment 3 §4.4: safe alignment falls back to the start edge instead of overflowing it.
        bool safe = ov == AlignOverflowKind.Safe && free < 0;
        if (safe && e is AlignKind.FlexStart or AlignKind.FlexEnd or AlignKind.Center)
        {
            // The fallback is the start edge of the writing mode, which is where the flow ends when wrap-reverse or a reversed direction
            // runs the flow the other way (Box Alignment 3 §4.4).
            lead = startFlip ? free : 0;
            return;
        }

        switch (e)
        {
            case AlignKind.FlexEnd:
                lead = safe ? 0 : free;
                break;
            case AlignKind.Center:
                lead = safe ? 0 : free / 2;
                break;
            case AlignKind.SpaceBetween:
                lead = 0;
                if (n > 1 && free > 0)
                {
                    between = free / (n - 1);
                }

                break;
            case AlignKind.SpaceAround:
                if (free > 0)
                {
                    between = free / n;
                    lead = between / 2;
                }
                else
                {
                    // Flexbox §8.2: with no positive free space the value is identical to (safe) center.
                    lead = ov == AlignOverflowKind.Unsafe ? free / 2 : 0;
                }

                break;
            case AlignKind.SpaceEvenly:
                if (free > 0)
                {
                    between = free / (n + 1);
                    lead = between;
                }
                else
                {
                    lead = ov == AlignOverflowKind.Unsafe ? free / 2 : 0;
                }

                break;
            default:
                lead = 0;
                break;
        }
    }

    /// <summary>Flexbox §9.4 to §9.6: cross sizes, line positions, alignment of every item, and the container's final size.</summary>
    private void FlexCrossAndPlace(int fi)
    {
        ref FlexFrame fx = ref _fx[fi];
        Box c = _boxes.Make(fx.BoxIdx);
        ref readonly ComputedValues v = ref c.Values;
        int s = fx.ItemStart, n = fx.ItemCount;
        bool row = fx.Row;
        for (int i = s; i < s + n; i++)
        {
            ref FlexItem it = ref _items[i];
            if ((it.Flags & NeedCrossTrial) != 0)
            {
                it.HypoCross = Math.Max(it.PBCross, it.TrialH);
            }
        }

        if (!row)
        {
            MeasureColumnBaselines(fi);
            fx = ref _fx[fi];
        }


        // §9.4 steps 8 and 9: the cross size of each line.
        double sumCross = 0;
        for (int l = 0; l < fx.LineCount; l++)
        {
            ref FlexLine line = ref _lines[fx.LineStart + l];
            // A baseline outside its item leaves a negative distance below it, which counts: it must not stretch the line (Flexbox 1 §9.4 step 8).
            line.MaxAbove = line.MaxBelow = line.MaxAboveLast = line.MaxBelowLast = double.NegativeInfinity;
            double maxOuter = 0;
            // CSS Sizing 4 §5: a height that follows the preferred aspect ratio is the line's, as a specified one is, so items stretch to it.
            bool fromRatio = row && !fx.Wrap && double.IsNaN(fx.CrossSize) && !double.IsNaN(fx.RatioCross);
            for (int i = line.First; i < line.First + line.Count; i++)
            {
                ref FlexItem it = ref _items[i];
                double outer = it.HypoCross + it.CS + it.CE;
                if ((it.Flags & BaselineFlag) == 0)
                {
                    if (it.Align != AlignKind.Stretch || !double.IsNaN(it.CrossStyle) || (it.AutoMask & 12) != 0 || !(row && !fx.Wrap && !double.IsNaN(fx.CrossSize) || fromRatio))
                    {
                        maxOuter = Math.Max(maxOuter, outer);
                    }

                    continue;
                }

                // The baseline's distance from the low edge of the item's border box in the container's flow frame.
                bool last = (it.Flags & LastBaselineFlag) != 0;
                bool vertical = v.OwnFrame != FlowFrame.HorizontalTb;
                double at;
                if (row)
                {
                    at = last ? it.TrialBaseLast : it.TrialBase;
                    if (double.IsNaN(at))
                    {
                        at = SynthesizedBaseline(in it, it.HypoCross, in v);
                    }
                }
                else
                {
                    // A column's cross axis has no baseline of horizontal text: those items are synthesized.
                    at = (it.Flags & MeasureBaselineFlag) != 0 ? it.CrossBase : double.NaN;
                    if (double.IsNaN(at))
                    {
                        // In a horizontal container the left edge stands for a first baseline and the right edge for a last one; a vertical
                        // one shares central baselines.
                        at = vertical && InlineWorker.CentralBaseline(in v) ? it.HypoCross / 2 : last ? it.HypoCross : 0;
                    }
                }

                // Measured from the side the line starts at, which wrap-reverse turns around (Flexbox §8.3).
                it.BaseAbove = it.CS + (fx.CrossRev ? it.HypoCross - at : at);
                it.BaseBelow = outer - it.BaseAbove;
                if ((it.Flags & BaselineEndFlag) == 0)
                {
                    line.MaxAbove = Math.Max(line.MaxAbove, it.BaseAbove);
                    line.MaxBelow = Math.Max(line.MaxBelow, it.BaseBelow);
                }
                else
                {
                    line.MaxAboveLast = Math.Max(line.MaxAboveLast, it.BaseAbove);
                    line.MaxBelowLast = Math.Max(line.MaxBelowLast, it.BaseBelow);
                }
            }

            if (double.IsNegativeInfinity(line.MaxAbove))
            {
                line.MaxAbove = line.MaxBelow = 0;
            }

            if (double.IsNegativeInfinity(line.MaxAboveLast))
            {
                line.MaxAboveLast = line.MaxBelowLast = 0;
            }

            if (!fx.Wrap && !double.IsNaN(fx.CrossSize))
            {
                line.Cross = fx.CrossSize;
            }
            else
            {
                line.Cross = Math.Max(maxOuter, Math.Max(line.MaxAbove + line.MaxBelow, line.MaxAboveLast + line.MaxBelowLast));
                if (!fx.Wrap)
                {
                    line.Cross = Clamp(line.Cross, fx.MinCross, fx.MaxCross);
                }
            }

            // What the other items reach past a line of that height still makes the box taller, unless it scrolls or has a minimum
            // height of its own (CSS Sizing 4 §5.2).
            double past = 0;
            if (fromRatio)
            {
                Box box = _boxes.Make(fx.BoxIdx);
                if (!box.Values.IsScrollContainer && box.Values.MinHeight.Kind == LengthKind.Auto)
                {
                    past = Math.Max(0, line.Cross - fx.RatioCross);
                }

                line.Cross = fx.RatioCross;
            }

            if (fx.Round2)
            {
                // Flexbox §9.4 step 11: a line is never thinner than the strut of a collapsed item that was in it.
                for (int i = line.First; i < line.First + line.Count; i++)
                {
                    if ((_items[i].Flags & CollapsedFlag) != 0)
                    {
                        line.Cross = Math.Max(line.Cross, _items[i].Strut);
                    }
                }
            }

            sumCross += line.Cross + past;
        }

        sumCross += fx.CrossGap * Math.Max(0, fx.LineCount - 1);
        if (double.IsNaN(fx.CrossSize))
        {
            fx.CrossSize = Clamp(sumCross, fx.MinCross, fx.MaxCross);
        }

        // §9.4 step 9 and §9.6: align-content for a multi-line container.
        double lead = 0, between = 0;
        fx.LineSlack = 0;
        if (fx.Wrap && fx.LineCount > 0)
        {
            double free = fx.CrossSize - sumCross;
            AlignKind ac = v.AlignContent;
            if (ac is AlignKind.Normal or AlignKind.Stretch)
            {
                if (free > 0)
                {
                    // Box Alignment 3 00a77.2 (stretch): equal shares of the free space, cut to the layout grid as lengths are.
                    double share = fx.LineCount > 1 ? LayoutUnits.Floor(free / fx.LineCount) : free;
                    fx.LineSlack = free - (share * fx.LineCount);
                    for (int l = 0; l < fx.LineCount; l++)
                    {
                        _lines[fx.LineStart + l].Cross += share;
                    }

                    if (!fx.CrossRev)
                    {
                        // What the cut leaves over goes to the last line, so that it ends at the container's end.
                        _lines[fx.LineStart + fx.LineCount - 1].Cross += fx.LineSlack;
                        fx.LineSlack = 0;
                    }
                }
            }
            else
            {
                Distribute(ac, v.AlignContentOverflow, free, fx.LineCount, fx.WrapRev, !row, !fx.CrossRev, out lead, out between);
            }
        }

        if (fx.Collapsing && !fx.Round2)
        {
            FlexStartCollapseRound(ref fx);
            return;
        }

        // Where the lines take up all the room, the last one ends exactly at the end: adding the sizes up can miss it by a rounding step.
        bool linesFill = fx.LineCount > 1 && fx.LineSlack == 0 && Math.Abs(lead + sumCross + (between * (fx.LineCount - 1)) - fx.CrossSize) < 1e-7;
        double linePos = lead;
        for (int l = 0; l < fx.LineCount; l++)
        {
            ref FlexLine line = ref _lines[fx.LineStart + l];
            line.CrossPos = linesFill && l == fx.LineCount - 1 ? fx.CrossSize - line.Cross : linePos;
            linePos += line.Cross + fx.CrossGap + between;
            FlexPlaceLine(ref fx, in line, in v);
        }

        FlexFinishPlacement(fi);
    }

    /// <summary>
    /// Flexbox §9.4 step 11: the lines of the first round give every collapsed item its strut, then the container is laid out again with
    /// the collapsed items at zero size and without margins (§9.3: treated as zero main size, then ignored as if display: none).
    /// </summary>
    private void FlexStartCollapseRound(ref FlexFrame fx)
    {
        for (int l = 0; l < fx.LineCount; l++)
        {
            FlexLine line = _lines[fx.LineStart + l];
            for (int i = line.First; i < line.First + line.Count; i++)
            {
                ref FlexItem it = ref _items[i];
                if ((it.Flags & CollapsedFlag) == 0)
                {
                    continue;
                }

                it.Strut = line.Cross;
                it.Base = it.MinM = it.MaxM = it.Hypo = 0;
                it.Grow = it.Shrink = 0;
                it.MS = it.ME = it.CS = it.CE = it.OMS = it.OME = it.OCS = it.OCE = 0;
                it.PBMain = it.PBCross = 0;
                it.MainSpec = double.NaN;
                it.CrossStyle = double.NaN;
                it.MinC = 0;
                it.MaxC = double.PositiveInfinity;
                it.HypoCross = it.Cross = 0;
                it.AutoMask = 0;
                it.Flags &= ~(NeedBaseTrial | NeedMinTrial | NeedCrossTrial | BaselineFlag | LastBaselineFlag | BasisCalcFlag | BaselineEndFlag | MeasureBaselineFlag);
                it.Align = AlignKind.FlexStart;
            }
        }

        fx.Round2 = true;
        fx.Restart = true;
        fx.MainSize = fx.MainSize0;
        fx.CrossSize = fx.CrossSize0;
    }

    private void FlexPlaceLine(ref FlexFrame fx, in FlexLine line, in ComputedValues v)
    {
        int a = line.First, b = line.First + line.Count;
        bool row = fx.Row;
        int active = ActiveCount(in fx, in line);
        double used = fx.MainGap * Math.Max(0, active - 1);
        int autos = 0;
        for (int i = a; i < b; i++)
        {
            ref FlexItem it = ref _items[i];
            used += it.Target + it.PBMain + it.MS + it.ME;
            autos += (it.AutoMask & 1) + ((it.AutoMask >> 1) & 1);
        }

        double free = fx.MainSize - used;
        double lead = 0, between = 0;
        if (free > 0 && autos > 0)
        {
            // Flexbox §8.1: auto margins take the free space before any justification.
            double share = free / autos;
            for (int i = a; i < b; i++)
            {
                ref FlexItem it = ref _items[i];
                if ((it.AutoMask & 1) != 0)
                {
                    it.MS = share;
                }

                if ((it.AutoMask & 2) != 0)
                {
                    it.ME = share;
                }
            }

            used += free;
        }
        else
        {
            // left and right are the line-left and line-right sides along the inline axis (a row) and the physical sides along a physically
            // horizontal block axis (a column in a vertical writing mode, where the block-start side is the left in vertical-lr and
            // sideways-lr and the right in vertical-rl); along a vertical column they behave as start.
            bool vertical = v.WritingMode != WritingModeKind.HorizontalTb;
            bool horizontalAxis = row || vertical;
            bool leftIsStart = row ? !fx.MainRev : (v.WritingMode is WritingModeKind.VerticalLr or WritingModeKind.SidewaysLr ? !fx.MainRev : fx.MainRev);
            Distribute(v.JustifyContent, v.JustifyContentOverflow, free, active, fx.DirRev, horizontalAxis, leftIsStart, out lead, out between);
        }

        double pos = lead;
        bool fills = active > 1 && !fx.Round2 && Math.Abs(lead + used + (between * (active - 1)) - fx.MainSize) < 1e-7;
        for (int i = a; i < b; i++)
        {
            ref FlexItem it = ref _items[i];
            it.PosMain = fills && i == b - 1 ? fx.MainSize - (it.Target + it.PBMain + it.MS + it.ME) : pos;
            if (fx.Round2 && (it.Flags & CollapsedFlag) != 0)
            {
                it.PosCross = line.CrossPos;
                continue;
            }

            pos += it.Target + it.PBMain + it.MS + it.ME + fx.MainGap + between;

            // Cross axis.
            double lineC = line.Cross;
            bool crossAuto = double.IsNaN(it.CrossStyle) || (it.Flags & CrossStretchFlag) != 0;
            bool autoStart = (it.AutoMask & 4) != 0, autoEnd = (it.AutoMask & 8) != 0;
            if (it.Align == AlignKind.Stretch && crossAuto && !autoStart && !autoEnd)
            {
                double inner = Clamp(lineC - it.CS - it.CE - it.PBCross, it.MinC, it.MaxC);
                it.Cross = inner + it.PBCross;
                it.Flags |= StretchFlag;
            }
            else
            {
                it.Cross = it.HypoCross;
                it.Flags &= ~StretchFlag;
            }

            double outer = it.Cross + it.CS + it.CE;
            double freeC = lineC - outer;
            double off;
            if (autoStart || autoEnd)
            {
                // Flexbox §8.1: auto margins in the cross axis absorb the free space; align-self is ignored.
                off = 0;
                if (freeC > 0)
                {
                    if (autoStart && autoEnd)
                    {
                        it.CS = freeC / 2;
                        it.CE = freeC / 2;
                    }
                    else if (autoStart)
                    {
                        it.CS = freeC;
                    }
                    else
                    {
                        it.CE = freeC;
                    }
                }
            }
            else if ((it.Flags & BaselineFlag) != 0)
            {
                off = (it.Flags & BaselineEndFlag) == 0 ? line.MaxAbove - it.BaseAbove : lineC - (line.MaxBelowLast - it.BaseBelow) - outer;
            }
            else
            {
                AlignKind ak = it.Align;
                if (ak is AlignKind.SelfStart or AlignKind.SelfEnd && SelfStartOpposesContainer(in _boxes.Make(it.Box).Values, in v, row))
                {
                    ak = ak == AlignKind.SelfStart ? AlignKind.SelfEnd : AlignKind.SelfStart;
                }

                Distribute(ak, it.AlignOv, freeC, 1, fx.WrapRev, !row, !fx.CrossRev, out off, out _);
            }

            it.PosCross = line.CrossPos + off;
        }
    }

    /// <summary>Turns flow positions into the physical position of each item's border box and the sizes the real layout is opened at.</summary>
    /// <summary>
    /// Box Alignment 3 §4.2: <c>self-start</c> and <c>self-end</c> name the item's own start and end edges. True when the item's start edge
    /// in the container's cross axis lies on the side where the container's own start is not, so the two keywords swap.
    /// </summary>
    private static bool SelfStartOpposesContainer(in ComputedValues item, in ComputedValues container, bool row)
    {
        FlowFrame cf = container.OwnFrame, bf = item.OwnFrame;
        // The cross axis is the container's block axis for a row, its inline axis for a column.
        bool crossVertical = (cf == FlowFrame.HorizontalTb) == row;
        return StartIsLow(bf, item.Direction == DirectionKind.Rtl, crossVertical) != StartIsLow(cf, container.Direction == DirectionKind.Rtl, crossVertical);
    }

    /// <summary>Whether a box's start edge on the vertical or horizontal axis is the top or left one, given its writing mode (Writing Modes 4 §3.2).</summary>
    private static bool StartIsLow(FlowFrame f, bool rtl, bool vertical)
    {
        bool inlineAxisVertical = f != FlowFrame.HorizontalTb;
        if (vertical == inlineAxisVertical)
        {
            // The inline axis: left to right, or top to bottom, unless the direction is rtl (sideways-lr starts from the bottom).
            return f == FlowFrame.SidewaysLr ? rtl : !rtl;
        }

        // The block axis: top for horizontal text, the right edge for vertical-rl, the left for vertical-lr and sideways-lr.
        return f != FlowFrame.VerticalRl;
    }

    private void FlexFinishPlacement(int fi)
    {
        ref FlexFrame fx = ref _fx[fi];
        for (int i = fx.ItemStart; i < fx.ItemStart + fx.ItemCount; i++)
        {
            ref FlexItem it = ref _items[i];
            double mainBB = it.Target + it.PBMain;
            double mpos = it.PosMain + it.MS;
            double physMain = fx.MainRev ? fx.MainSize - (mpos + mainBB) : mpos;
            double cpos = it.PosCross + it.CS;
            double physCross = fx.CrossRev ? fx.CrossSize - fx.LineSlack - (cpos + it.Cross) : cpos;
            if (fx.Row)
            {
                it.X = physMain;
                it.Y = physCross;
                it.FinalW = mainBB;
                it.FinalH = (it.Flags & StretchFlag) != 0 ? it.Cross : double.NaN;
            }
            else
            {
                it.X = physCross;
                it.Y = physMain;
                it.FinalW = it.Cross;
                it.FinalH = mainBB;
            }
        }
    }

    // Box Alignment 3 section 9.1 and Writing Modes 3 section 5.2.1: an item with no baseline of its own gets one from its border box on the
    // container's dominant baseline, which is the central one (the middle of the box across the lines) in a vertical writing mode whose text
    // is not sideways and the alphabetic one (the end edge) otherwise.
    private double SynthesizedBaseline(in FlexItem it, double borderBoxCross, in ComputedValues container)
    {
        if (container.OwnFrame != FlowFrame.HorizontalTb && InlineWorker.CentralBaseline(in container))
        {
            return borderBoxCross / 2;
        }

        // The alphabetic baseline of sideways text in vertical-lr lies on the line's left (block-start) side; elsewhere the border box's far
        // edge in the writing mode's block direction stands in (Box Alignment 3 §9.1, Writing Modes 4 §3.3).
        return _boxes.Make(it.Box).Values.WritingMode == WritingModeKind.VerticalLr ? 0 : borderBoxCross;
    }

    // A column's cross axis is the container's inline axis, so an item whose lines run along the main axis flows across the container's own
    // and is measured in its frame: where its first or last baseline falls, from the low edge of the cross axis.
    private void MeasureColumnBaselines(int fi)
    {
        int s = _fx[fi].ItemStart, n = _fx[fi].ItemCount;
        for (int k = 0; k < n; k++)
        {
            // Layout of an item may move the item and frame arrays, so everything is copied out first.
            FlexItem it = _items[s + k];
            if ((it.Flags & MeasureBaselineFlag) == 0)
            {
                continue;
            }

            _items[s + k].CrossBase = double.NaN;
            Box b = _boxes.Make(it.Box);
            ComputedValues v = b.Values;
            if (b.Kind != BoxKind.Container || !v.IsFlowRoot || !IsFlowRootContext(b.Context) || ++_flexWork > _flexBudget)
            {
                continue;
            }

            FlowFrame container = _boxes.Make(_fx[fi].BoxIdx).Values.OwnFrame;
            _measureRootLast = (it.Flags & LastBaselineFlag) != 0;
            _trialNesting++;
            MeasureFlowRoot(b, _out.Count == 0 ? default : _out.Root, in v, double.NaN, it.Target + it.PBMain, FixedPadding(b.Index, in v), 0, double.NaN, double.NaN, out _, out _);
            _trialNesting--;
            double baseline = b.FirstChild.IsNull ? double.NaN : _measureRootLast ? _measuredRootLastBaseline : _measuredRootBaseline;
            _measureRootLast = false;
            // Measured from the item's block start: turned to the page's left or top, then to the frame's low edge.
            bool fromLow = StartIsLow(v.OwnFrame, v.Direction == DirectionKind.Rtl, container != FlowFrame.HorizontalTb);
            double fromPageLow = fromLow ? baseline : it.HypoCross - baseline;
            _items[s + k].CrossBase = container != FlowFrame.SidewaysLr ? fromPageLow : it.HypoCross - fromPageLow;
        }
    }

    /// <summary>Flexbox §8.5: the container's first baseline, relative to its content box (NaN when it has no items).</summary>
    private void FlexComputeBaseline(int fi)
    {
        ref FlexFrame fx = ref _fx[fi];
        fx.Baseline = double.NaN;
        if (fx.ItemCount == 0 || fx.LineCount == 0)
        {
            return;
        }

        int pick = FlexBaselineItem(fi);
        ref FlexItem it = ref _items[pick];
        double b = fx.Trial || double.IsNaN(it.FinalBase) ? it.TrialBase : it.FinalBase;
        if (fx.Row && (it.Flags & LastBaselineFlag) != 0)
        {
            // An item aligned on its last baseline gives the container that one (Chrome 156).
            double last = fx.Trial || double.IsNaN(it.FinalLastBase) ? it.TrialBaseLast : it.FinalLastBase;
            b = double.IsNaN(last) ? b : last;
        }
        if (double.IsNaN(b))
        {
            // Flexbox §8.5: an item without a baseline contributes one synthesized from its border box.
            b = fx.Row ? SynthesizedBaseline(in it, it.Cross, in _boxes.Make(fx.BoxIdx).Values) : it.Cross;
            if (!fx.Row)
            {
                b = it.Target + it.PBMain;
            }
        }

        fx.Baseline = it.Y + b;
    }

    // The item the container takes its first baseline from; the container has at least one line.
    private int FlexBaselineItem(int fi)
    {
        ref readonly FlexFrame fx = ref _fx[fi];
        // Flexbox 1 §8.5: the baseline of the items that share one on the first line, those aligned on their first baselines before those
        // aligned on their last ones, else that of the startmost item. With wrap-reverse the
        // first line is the one at the physical start of the cross axis, the last in order (observed in Chrome 156).
        ref readonly FlexLine line = ref _lines[fx.LineStart + (fx.WrapRev ? fx.LineCount - 1 : 0)];
        int pick = -1;
        if (fx.Row)
        {
            for (int i = line.First; i < line.First + line.Count; i++)
            {
                if ((_items[i].Flags & BaselineFlag) == 0)
                {
                    continue;
                }

                if ((_items[i].Flags & LastBaselineFlag) == 0)
                {
                    pick = i;
                    break;
                }

                if (pick < 0)
                {
                    pick = i;
                }
            }
        }

        if (pick < 0)
        {
            // A column's startmost item is the one at its top: the last in order when the main axis is reversed. Browsers take the last in
            // order for a reversed row too (observed in Chrome 156), although its startmost item is the first.
            bool fromEnd = fx.MainRev;
            pick = fromEnd ? line.First + line.Count - 1 : line.First;
            for (int k = 0; k < line.Count; k++)
            {
                int i = fromEnd ? line.First + line.Count - 1 - k : line.First + k;
                if ((_items[i].Flags & CollapsedFlag) == 0)
                {
                    pick = i;
                    break;
                }
            }
        }

        return pick;
    }

    /// <summary>Gives the absolutely positioned children of a container the alignment of a sole flex item (Flexbox §4.1).</summary>
    private void FlexPatchAbsolute(int fi)
    {
        ref FlexFrame fx = ref _fx[fi];
        if (fx.AbsCount == 0)
        {
            return;
        }

        ref Frame t = ref _frames[fx.FrameIdx];
        Box c = _boxes.Make(fx.BoxIdx);
        double h = fx.Row ? fx.CrossSize : fx.MainSize;
        for (int i = fx.AbsStart; i < fx.AbsStart + fx.AbsCount; i++)
        {
            ref AbsEntry e = ref _abs[_absBoxes[i]];
            Box k = _boxes.Make(e.Box);
            ref readonly ComputedValues kv = ref k.Values;
            AlignKind cross = kv.AlignSelf == AlignKind.Auto ? c.Values.AlignItems : kv.AlignSelf;
            AlignOverflowKind crossOv = kv.AlignSelf == AlignKind.Auto ? c.Values.AlignItemsOverflow : kv.AlignSelfOverflow;
            Distribute(c.Values.JustifyContent, c.Values.JustifyContentOverflow, 1, 1, fx.DirRev, fx.Row, !fx.MainRev, out double mf, out _);
            Distribute(cross, crossOv, 1, 1, fx.WrapRev, !fx.Row, !fx.CrossRev, out double cf, out _);
            mf = Math.Clamp(mf, 0, 1);
            cf = Math.Clamp(cf, 0, 1);
            if (fx.MainRev)
            {
                mf = 1 - mf;
            }

            if (fx.CrossRev)
            {
                cf = 1 - cf;
            }

            e.HasArea = true;
            e.AreaX = t.ContentLeft;
            e.AreaY = t.ContentTop;
            e.AreaW = fx.CW;
            e.AreaH = double.IsNaN(h) ? 0 : h;
            e.FracX = fx.Row ? mf : cf;
            e.FracY = fx.Row ? cf : mf;
            // The main axis takes its overflow position from justify-content and the cross axis from the item's own alignment; the fallback is
            // the writing mode's start edge whichever way the flex flow runs.
            bool safeMain = c.Values.JustifyContentOverflow == AlignOverflowKind.Safe, safeCross = crossOv == AlignOverflowKind.Safe;
            e.SafeX = fx.Row ? safeMain : safeCross;
            e.SafeY = fx.Row ? safeCross : safeMain;
            e.StartRight = e.ParentRtl;
        }
    }


    /// <summary>
    /// Stands the placeholders of the absolutely positioned children among the items: they paint as if their <c>order</c> were 0
    /// (Flexbox §5.4.1), so positioned boxes of the same level stay in order-modified document order (CSS2 Appendix E). The placeholders
    /// were queued before every item, in document order, and the items follow in order-modified order.
    /// </summary>
    private void FlexOrderAbsolute(int top, int fi)
    {
        ref FlexFrame fx = ref _fx[fi];
        if (fx.AbsCount == 0)
        {
            return;
        }

        int container = _frames[top].Frag;
        RankChildBoxes(fx.BoxIdx);
        int cursor = _out.LastChildOf(container);

        // Last box first: each one's place is at or before the place of the one after it, so the cursor only ever moves back.
        for (int i = fx.AbsStart + fx.AbsCount - 1; i >= fx.AbsStart; i--)
        {
            int placeholder = _abs[_absBoxes[i]].Frag;
            int box = _abs[_absBoxes[i]].Box;
            while (cursor >= 0 && cursor != placeholder && PaintsAfterPositioned(cursor, box))
            {
                cursor = _out.PreviousSiblingOf(cursor);
            }

            if (cursor == placeholder)
            {
                cursor = _out.PreviousSiblingOf(cursor);
            }
            else if (cursor >= 0)
            {
                _out.MoveAfter(placeholder, cursor);
            }
        }
    }
}
