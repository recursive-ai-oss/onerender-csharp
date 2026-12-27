using OneRender.Style;
using OneRender.Tree;

namespace OneRender.Layout;

public sealed partial class BlockLayoutEngine
{
    // The natural width-to-height ratio of replaced content; 0 when it has none or size containment drops it.
    private static double NaturalRatioOf(Box k)
    {
        if (k.Values.HasSizeContainment)
        {
            return 0;
        }

        StyledNode node = k.Node;
        if (node.NaturalIsDefault)
        {
            // HTML Standard section 15.4: the 300 by 150 of a frame or embedded resource with no size is a default size, not a ratio.
            return 0;
        }

        double nw = node.ScaledNaturalWidth, nh = node.ScaledNaturalHeight;
        if (nw > 0 && nh > 0 && double.IsFinite(nw) && double.IsFinite(nh))
        {
            return nw / nh;
        }

        return node.NaturalRatio > 0 ? node.NaturalRatio : 0;
    }

    private static double GapPx(Length g, double basis)
    {
        switch (g.Kind)
        {
            case LengthKind.Px:
                return Math.Max(0, g.Value);
            case LengthKind.Percent:
            case LengthKind.Calc:
                // Box Alignment 3 §8.1: a percentage against an indefinite size counts as 0, so a calc() keeps its fixed part.
                double r = g.Resolve(double.IsNaN(basis) ? 0 : basis);
                return double.IsNaN(r) ? 0 : Math.Max(0, r);
            default:
                return 0;
        }
    }

    private static double HeightLen(Length l, double basis, double pb, bool borderBox, double marginsV = 0)
    {
        if (l.Kind == LengthKind.Stretch)
        {
            // CSS Sizing 4 §4.2: against a definite container height the box fills it, margins excluded; otherwise it behaves as auto.
            return double.IsNaN(basis) ? double.NaN : Math.Max(0, basis - marginsV - pb);
        }

        if (l.Kind == LengthKind.Px || (l.Kind is LengthKind.Percent or LengthKind.Calc && !double.IsNaN(basis)))
        {
            double v = l.Resolve(basis);
            if (double.IsNaN(v))
            {
                return double.NaN;
            }

            return Math.Max(0, borderBox ? v - pb : v);
        }

        return double.NaN;
    }

    private static bool AutoBasedCalcMin(Length l) => l.Kind == LengthKind.CalcSize && !l.CalcSize!.Any && l.CalcSize.Basis.Kind == LengthKind.Auto;

    // The calculation of a calc-size(auto, ...) minimum, run on the automatic minimum size <paramref name="auto"/> (a content-box size).
    private double ApplyCalcMin(in FlexItem it, bool row, double auto)
    {
        ref readonly ComputedValues iv = ref _boxes.Make(it.Box).Values;
        Length l = row ? iv.MinWidth : iv.MinHeight;
        if (!AutoBasedCalcMin(l))
        {
            return auto;
        }

        double pad = iv.BoxSizing == BoxSizingKind.BorderBox ? it.PBMain : 0;
        return l.CalcSize!.TryEval(auto + pad, 0, out double r) ? Math.Max(0, r - pad) : auto;
    }

    // CSS Values 5 calc-size() as a column item's flex-basis: the basis is what flex-basis would give without it (auto: the height, or
    // the content height when that is auto; a keyword: the content height; a length: itself) and the calculation runs on it.
    private double CalcBasisColumn(in FlexItem it, double content, double containerH)
    {
        ref readonly ComputedValues iv = ref _boxes.Make(it.Box).Values;
        CalcSizeValue cs = iv.FlexBasis.CalcSize!;
        bool bb = iv.BoxSizing == BoxSizingKind.BorderBox;
        double size = content;
        if (!cs.Any)
        {
            Length b = cs.Basis;
            if (b.Kind == LengthKind.Auto)
            {
                size = double.IsNaN(it.MainSpec) ? content : it.MainSpec;
            }
            else if (b.Kind is LengthKind.Px or LengthKind.Percent or LengthKind.Calc)
            {
                double r0 = b.Resolve(containerH);
                size = double.IsNaN(r0) ? content : Math.Max(0, bb ? r0 - it.PBMain : r0);
            }
        }

        if (!cs.TryEval(size + (bb ? it.PBMain : 0), containerH, out double r))
        {
            return content;
        }

        return Math.Max(0, bb ? r - it.PBMain : r);
    }

    // A width as a content size beside the box's scrollbar, where ph holds the gutter. A scrollbar comes out of a given width and never adds
    // to it (CSS Overflow 3 section 3): a border box narrower than the bar stays that narrow. Content sizes leave the gutter out, so for such
    // a box they go below zero, down to the gutter's width.
    private double ResolveWidthBesideGutter(Box c, Length l, double containing, double ph, double gutter, BoxSizingKind sizing, double available, bool isMin) =>
        gutter > 0 && l.Kind is LengthKind.Px or LengthKind.Percent or LengthKind.Calc
            ? ResolveWidthLength(c, l, containing, ph - gutter, sizing, available, isMin, gutterInPadding: true) - gutter
            : ResolveWidthLength(c, l, containing, ph, sizing, available, isMin, gutterInPadding: true);

    private static double Clamp(double v, double min, double max) => Math.Max(min, Math.Min(max, v));

    /// <summary>Flexbox §9.1 to §9.2: collects the items and settles everything about them that needs no layout.</summary>
    private void FlexInit(int fi)
    {
        ref FlexFrame fx = ref _fx[fi];
        int top = fx.FrameIdx;
        Box c = _boxes.Make(fx.BoxIdx);
        ref readonly ComputedValues v = ref c.Values;
        ref Frame fr = ref _frames[top];
        double cw = fr.ContentWidth;
        fx.CW = cw;
        fx.SpecH = fr.SpecH;
        // Flexbox §9.8: the used height of a flexed item of an indefinite column is not one a percentage of its content can resolve against.
        fx.MinH = fr.MinH;
        fx.MaxH = fr.MaxH;
        fx.RatioCross = Math.Max(fr.MinH, Math.Min(fr.MaxH, fr.RatioH));
        bool rtl = v.Direction == DirectionKind.Rtl;
        FlexDirectionKind dir = v.FlexDirection;
        bool row = dir is FlexDirectionKind.Row or FlexDirectionKind.RowReverse;
        fx.Row = row;
        // CSS Sizing 4 §5.1: a column container whose height comes from its preferred aspect ratio is as definite for its items' percentages.
        double pctBasis = !row && double.IsNaN(fr.SpecH) ? fx.RatioCross : fr.SpecH;
        fx.PctH = (fr.Flags & FrameFlags.PercentHeightIndefinite) != 0 ? double.NaN : pctBasis;
        fx.Rtl = rtl;
        fx.DirRev = dir is FlexDirectionKind.RowReverse or FlexDirectionKind.ColumnReverse;
        fx.MainRev = row ? fx.DirRev ^ rtl : fx.DirRev;
        fx.Wrap = v.FlexWrap != FlexWrapKind.NoWrap;
        fx.WrapRev = v.FlexWrap is FlexWrapKind.WrapReverse or FlexWrapKind.BalanceReverse;
        fx.Balance = v.FlexWrap is FlexWrapKind.Balance or FlexWrapKind.BalanceReverse;
        fx.MinLines = v.Ext.FlexLineCountM1 + 1;
        fx.CrossRev = row ? fx.WrapRev : rtl ^ fx.WrapRev;
        if (v.Ext.MarginTrim != 0)
        {
            PhysicalMarginTrim(in v, out bool trimTop, out bool trimRight, out bool trimBottom, out bool trimLeft);
            fx.TrimMS = row ? (fx.MainRev ? trimRight : trimLeft) : (fx.MainRev ? trimBottom : trimTop);
            fx.TrimME = row ? (fx.MainRev ? trimLeft : trimRight) : (fx.MainRev ? trimTop : trimBottom);
            fx.TrimCS = row ? (fx.CrossRev ? trimBottom : trimTop) : (fx.CrossRev ? trimRight : trimLeft);
            fx.TrimCE = row ? (fx.CrossRev ? trimTop : trimBottom) : (fx.CrossRev ? trimLeft : trimRight);
        }
        double columnGap = GapPx(v.ColumnGap, cw);
        double rowGap = GapPx(v.RowGap, fx.PctH);
        fx.MainGap = row ? columnGap : rowGap;
        fx.CrossGap = row ? rowGap : columnGap;
        if (row)
        {
            fx.MainSize = cw;
            fx.CrossSize = fx.SpecH;
            fx.MinCross = fx.MinH;
            fx.MaxCross = fx.MaxH;
            fx.AvailMain = cw;
        }
        else
        {
            fx.MainSize = fx.SpecH;
            fx.CrossSize = cw;
            fx.MinCross = cw;
            fx.MaxCross = cw;
            fx.AvailMain = double.IsNaN(fx.SpecH) ? fx.MaxH : fx.SpecH;
            if (double.IsNaN(fx.SpecH) && fx.Wrap && !double.IsNaN(fr.RatioH))
            {
                // CSS Sizing 4 §5.1: a block size that comes from the preferred aspect ratio is the room a wrapping column breaks its lines at.
                fx.AvailMain = Math.Min(fx.AvailMain, fr.RatioH);
            }
        }

        int start = _itemTop;
        int n = 0;
        fx.AbsStart = _absTop;
        for (Box k = c.FirstChild; !k.IsNull; k = k.NextSibling)
        {
            if (k.Kind is not (BoxKind.Container or BoxKind.Replaced) || (k.Flags & BoxTraits.OutsideMarker) != 0)
            {
                continue;
            }

            if (k.Values.Position is PositionKind.Absolute or PositionKind.Fixed)
            {
                // Flexbox §4.1: laid out later, with the container's content box as its static-position rectangle. A trial
                // layout is thrown away, so it queues nothing.
                if (!fx.Trial && _absCount < MaxAbsolute)
                {
                    Enqueue(in _frames[top], k, fr.ContentLeft, fr.ContentLeft + cw, fr.ContentTop);
                    if (_absTop == _absBoxes.Length)
                    {
                        Array.Resize(ref _absBoxes, _absBoxes.Length * 2);
                    }

                    _absBoxes[_absTop++] = _absCount - 1;
                }

                continue;
            }

            if (start + n == _items.Length)
            {
                Array.Resize(ref _items, _items.Length * 2);
            }

            // Sizing an item can lay out a flex container inside it (a box whose lines cross this one's), which takes item slots of its own:
            // this item's slot is claimed first and filled from a copy, since those layouts may also move the arrays.
            _itemTop = start + n + 1;
            FlexItem item = default;
            FlexPrepItem(ref fx, k, ref item, in v);
            _items[start + n] = item;
            fx = ref _fx[fi];
            n++;
        }

        fx = ref _fx[fi];
        fx.AbsCount = _absTop - fx.AbsStart;
        fx.ItemStart = start;
        fx.ItemCount = n;
        fx.MainSize0 = fx.MainSize;
        fx.CrossSize0 = fx.CrossSize;
        for (int i = start; i < start + n; i++)
        {
            if ((_items[i].Flags & CollapsedFlag) != 0)
            {
                fx.Collapsing = true;
                break;
            }
        }

        _itemTop = start + n;
        FlexSortByOrder(start, n);
        fx.LineStart = _lineTop;
        fx.Phase = PhaseBase;
        fx.Cursor = 0;
    }

    /// <summary>Flexbox §5.4: a stable sort of the items by <c>order</c>; already-sorted input (the common case) is left alone.</summary>
    private void FlexSortByOrder(int start, int n)
    {
        bool sorted = true;
        for (int i = 1; i < n; i++)
        {
            if (_items[start + i].Order < _items[start + i - 1].Order)
            {
                sorted = false;
                break;
            }
        }

        if (sorted)
        {
            return;
        }

        if (_itemScratch.Length < n)
        {
            _itemScratch = new FlexItem[Math.Max(n, _itemScratch.Length * 2)];
        }

        // Bottom-up merge sort: stable, no recursion.
        FlexItem[] src = _items;
        FlexItem[] dst = _itemScratch;
        int srcOff = start, dstOff = 0;
        for (int width = 1; width < n; width *= 2)
        {
            for (int lo = 0; lo < n; lo += 2 * width)
            {
                int mid = Math.Min(lo + width, n), hi = Math.Min(lo + 2 * width, n);
                int a = lo, b = mid, o = lo;
                while (a < mid && b < hi)
                {
                    dst[dstOff + o++] = src[srcOff + b].Order < src[srcOff + a].Order ? src[srcOff + b++] : src[srcOff + a++];
                }

                while (a < mid)
                {
                    dst[dstOff + o++] = src[srcOff + a++];
                }

                while (b < hi)
                {
                    dst[dstOff + o++] = src[srcOff + b++];
                }
            }

            (src, dst) = (dst, src);
            (srcOff, dstOff) = (dstOff, srcOff);
        }

        if (!ReferenceEquals(src, _items))
        {
            Array.Copy(src, srcOff, _items, start, n);
        }
    }

    private void FlexPrepItem(ref FlexFrame fx, Box k, ref FlexItem it, in ComputedValues cv)
    {
        it = default;
        it.TrialBase = it.TrialBaseLast = it.FinalBase = it.FinalLastBase = double.NaN;
        ref readonly ComputedValues iv = ref k.Values;
        double cw = fx.CW;
        bool row = fx.Row;
        it.Box = k.Index;
        it.Order = iv.Order;
        it.Grow = iv.FlexGrow;
        it.Shrink = iv.FlexShrink;
        bool borderBox = iv.BoxSizing == BoxSizingKind.BorderBox;
        double pl = Pad(iv.PaddingLeft, cw), pr = Pad(iv.PaddingRight, cw), pt = BlockPad(iv.PaddingTop, cw), pb = BlockPad(iv.PaddingBottom, cw);
        double gutter = GutterWidth(k.Index, in iv);
        double ph = pl + pr + iv.BorderLeftWidth + iv.BorderRightWidth + gutter;
        double pv = pt + pb + iv.BorderTopWidth + iv.BorderBottomWidth;
        bool mlA = iv.MarginLeft.IsAuto, mrA = iv.MarginRight.IsAuto, mtA = iv.MarginTop.IsAuto, mbA = iv.MarginBottom.IsAuto;
        double mL = mlA ? 0 : MarginPx(iv.MarginLeft, cw), mR = mrA ? 0 : MarginPx(iv.MarginRight, cw);
        double mT = mtA ? 0 : BlockMargin(iv.MarginTop, cw), mB = mbA ? 0 : BlockMargin(iv.MarginBottom, cw);
        int mask = 0;
        if (row)
        {
            // Physical to flow: with a reversed main axis the right margin sits at the main start.
            if (fx.MainRev)
            {
                it.MS = mR;
                it.ME = mL;
                mask |= (mrA ? 1 : 0) | (mlA ? 2 : 0);
            }
            else
            {
                it.MS = mL;
                it.ME = mR;
                mask |= (mlA ? 1 : 0) | (mrA ? 2 : 0);
            }

            if (fx.CrossRev)
            {
                it.CS = mB;
                it.CE = mT;
                mask |= (mbA ? 4 : 0) | (mtA ? 8 : 0);
            }
            else
            {
                it.CS = mT;
                it.CE = mB;
                mask |= (mtA ? 4 : 0) | (mbA ? 8 : 0);
            }

            it.PBMain = ph;
            it.MainGutter = gutter;
            it.PBCross = pv;
        }
        else
        {
            if (fx.MainRev)
            {
                it.MS = mB;
                it.ME = mT;
                mask |= (mbA ? 1 : 0) | (mtA ? 2 : 0);
            }
            else
            {
                it.MS = mT;
                it.ME = mB;
                mask |= (mtA ? 1 : 0) | (mbA ? 2 : 0);
            }

            if (fx.CrossRev)
            {
                it.CS = mR;
                it.CE = mL;
                mask |= (mrA ? 4 : 0) | (mlA ? 8 : 0);
            }
            else
            {
                it.CS = mL;
                it.CE = mR;
                mask |= (mlA ? 4 : 0) | (mrA ? 8 : 0);
            }

            it.PBMain = pv;
            it.PBCross = ph;
        }

        it.AutoMask = (byte)mask;
        it.OMS = it.MS;
        it.OME = it.ME;
        it.OCS = it.CS;
        it.OCE = it.CE;
        bool ownAlign = iv.AlignSelf != AlignKind.Auto && !cv.Ext.LegacyBox;
        AlignKind a = ownAlign ? iv.AlignSelf : cv.AlignItems;
        it.AlignOv = ownAlign ? iv.AlignSelfOverflow : cv.AlignItemsOverflow;
        if (a == AlignKind.Normal)
        {
            a = AlignKind.Stretch;
        }

        // Box Alignment 3 §9.1: an item shares its own baseline along the cross axis when its lines run along the main axis. A column of
        // horizontal text has no baseline to share there, so those items are synthesized from their border boxes and still share it. Any other
        // column item falls back to the start edge of the writing mode for a first baseline and the end edge for a last one (§9.3).
        bool crossVertical = (cv.OwnFrame == FlowFrame.HorizontalTb) == row;
        bool alongMain = (iv.OwnFrame != FlowFrame.HorizontalTb) != crossVertical;
        if (!row && a is AlignKind.Baseline or AlignKind.LastBaseline && !alongMain
            && (cv.WritingMode != WritingModeKind.HorizontalTb || iv.WritingMode != WritingModeKind.HorizontalTb))
        {
            a = iv.WritingMode != cv.WritingMode ? AlignKind.FlexStart : a == AlignKind.Baseline ? AlignKind.Start : AlignKind.End;
        }

        it.Align = a;
        if (iv.Visibility == VisibilityKind.Collapse)
        {
            it.Flags |= CollapsedFlag;
        }

        // Flexbox 1 §8.3: with an auto margin in the cross axis align-self has no effect, so the item shares no baseline.
        if (a is AlignKind.Baseline or AlignKind.LastBaseline && (mask & 12) == 0)
        {
            bool last = a == AlignKind.LastBaseline;
            it.Flags |= last ? BaselineFlag | LastBaselineFlag : BaselineFlag;
            // Items whose baselines lie on the same side share one group (§9.3): an item's first baseline sits at its block-start side, its
            // last one at the other. An item with a synthesized baseline goes with the container.
            bool end = last;
            if (alongMain)
            {
                bool lowSide = StartIsLow(iv.OwnFrame, iv.Direction == DirectionKind.Rtl, crossVertical) != last;
                end = lowSide != StartIsLow(cv.OwnFrame, cv.Direction == DirectionKind.Rtl, crossVertical);
                if (!row)
                {
                    it.Flags |= MeasureBaselineFlag;
                }
            }

            if (end)
            {
                it.Flags |= BaselineEndFlag;
            }
        }

        bool replaced = k.Kind == BoxKind.Replaced;
        if (replaced)
        {
            it.Flags |= ReplacedFlag;
        }

        // An element whose content is an image (CSS Content 3 §2) is drawn by browsers as a block container around the image, so a scroll
        // value of overflow does not take its automatic minimum size down to 0 (Flexbox 1 §4.5); svg and img items still do.
        bool scroll = iv.IsScrollContainer && !(replaced && iv.ContentImage.Kind != ImageSourceKind.None);
        if (scroll)
        {
            it.Flags |= ScrollFlag;
        }

        // Flexbox 2 section 6.1: with flex-line-count N the room the items of a wrapping column are measured in is one of N equal shares of the
        // cross size less the N - 1 gaps; percentages still resolve against the container.
        double shareW = !row && fx.Wrap && fx.MinLines > 1 ? Math.Max(0, (cw - ((fx.MinLines - 1) * fx.CrossGap)) / fx.MinLines) : cw;
        double availInner = Math.Max(-gutter, shareW - mL - mR - ph);
        // The least a content size can be: below zero the gutter gives way (see ResolveWidthBesideGutter).
        double mainFloor = row ? -gutter : 0, crossFloor = row ? 0 : -gutter;
        double wS = ResolveWidthBesideGutter(k, iv.Width, cw, ph, gutter, iv.BoxSizing, availInner, false);
        // In a column the width is the cross axis, where the automatic minimum is 0: calc-size(auto, ...) works on that.
        if (!row && AutoBasedCalcMin(iv.MinWidth))
        {
            _calcSizeAuto = 0;
        }

        double wMin = ResolveWidthBesideGutter(k, iv.MinWidth, cw, ph, gutter, iv.BoxSizing, availInner, true);
        _calcSizeAuto = double.NaN;
        double wMax = ResolveWidthBesideGutter(k, iv.MaxWidth, cw, ph, gutter, iv.BoxSizing, availInner, false);

        if (k.Kind == BoxKind.Container && k.Context == FormattingContext.Table)
        {
            // CSS Tables 3 section 4.1 and 5: a table is never narrower than its min-content width, whatever width, min-width or max-width
            // (or flexing) asks for.
            GetIntrinsic(k, out double tableMin, out _);
            if (!double.IsNaN(wS))
            {
                wS = Math.Max(wS, tableMin);
            }

            wMin = double.IsNaN(wMin) ? tableMin : Math.Max(wMin, tableMin);
            if (!double.IsNaN(wMax))
            {
                wMax = Math.Max(wMax, tableMin);
            }
        }

        double marginsV = (double.IsNaN(mT) ? 0 : mT) + (double.IsNaN(mB) ? 0 : mB);
        double hS = HeightLen(iv.Height, fx.PctH, pv, borderBox, marginsV);
        double hMin = HeightLen(iv.MinHeight, fx.PctH, pv, borderBox, marginsV);
        double hMax = HeightLen(iv.MaxHeight, fx.PctH, pv, borderBox, marginsV);
        double mainS = row ? wS : hS;
        double crossS = row ? (iv.HeightIsIntrinsic ? double.NaN : hS) : iv.WidthIsIntrinsic ? double.NaN : wS;
        double minMain = row ? wMin : hMin, maxMain = row ? wMax : hMax;
        double minCross = row ? hMin : wMin, maxCross = row ? hMax : wMax;
        // CSS Sizing 3 §5.1: in the block axis (a column's main axis) min-content, max-content and fit-content are the same as auto.
        bool minAuto = row ? iv.MinWidth.Kind == LengthKind.Auto : iv.MinHeight.Kind is LengthKind.Auto or LengthKind.MinContent or LengthKind.MaxContent or LengthKind.FitContent or LengthKind.FitContentPx or LengthKind.FitContentPercent;
        // CSS Values 5: min-width: calc-size(auto, ...) works on the automatic minimum size, so that is computed first and the calculation applied to it.
        minAuto |= AutoBasedCalcMin(row ? iv.MinWidth : iv.MinHeight);
        if (!row && iv.MinHeight.Kind is LengthKind.MinContent or LengthKind.MaxContent or LengthKind.FitContent or LengthKind.FitContentPx or LengthKind.FitContentPercent)
        {
            // An explicit intrinsic minimum is the content size, which a smaller max-height does not hold down (CSS Sizing 3 §5.1: it is not the
            // automatic minimum, which Flexbox §4.5 clamps).
            it.Flags |= MinKeywordFlag;
        }
        it.Flags &= ~CrossStretchFlag;
        if ((row ? iv.Height : iv.Width).Kind == LengthKind.Stretch && (it.AutoMask & 12) == 0 && (fx.Wrap || double.IsNaN(crossS)))
        {
            // CSS Sizing 4 §4.2: a stretch cross size fills the item's flex line, as align-self: stretch does with an auto one (observed in
            // Chrome). Against a definite container it still counts as that size while the line is measured.
            it.Align = AlignKind.Stretch;
            it.Flags |= CrossStretchFlag;
        }

        if (it.Align == AlignKind.Stretch && double.IsNaN(crossS) && (row ? iv.Height : iv.Width) is var cross
            && !(row ? iv.HeightIsIntrinsic : iv.WidthIsIntrinsic)
            && (cross.Kind is LengthKind.Percent or LengthKind.Calc || (cross.IsIntrinsicKeyword && cross.Kind != LengthKind.Stretch)))
        {
            // Flexbox §8.3: stretch needs a computed cross size of auto; a percentage that behaves as auto (its basis is indefinite) is not auto,
            // and neither is a sizing keyword such as fit-content.
            it.Align = AlignKind.FlexStart;
        }

        it.MainSpec = mainS;
        it.RatioMain = double.NaN;
        it.CrossStyle = crossS;
        it.MinC = double.IsNaN(minCross) ? crossFloor : minCross;
        it.MaxC = double.IsNaN(maxCross) ? double.PositiveInfinity : maxCross;
        it.MaxM = double.IsNaN(maxMain) ? double.PositiveInfinity : maxMain;

        double rw = 0, rh = 0;
        if (replaced)
        {
            double definiteH = double.IsNaN(fx.SpecH) && !fx.Wrap ? fx.RatioCross : fx.SpecH;
            double stretchH = row && !double.IsNaN(definiteH) ? Math.Max(0, definiteH - marginsV - pv) : double.NaN;
            ReplacedContentSize(k, in iv, cw, fx.SpecH, ph, pv, availInner, out rw, out rh, stretchH);
        }

        if (replaced && !row && !fx.Wrap && double.IsNaN(crossS) && it.Align == AlignKind.Stretch && (mask & 12) == 0 && iv.AspectRatio > 0)
        {
            // Flexbox §9.8: a stretched item of a single-line container has a definite cross size, so its ratio gives the height from the width.
            bool rbb = borderBox && !iv.AspectRatioAuto;
            double stretchedW = Clamp(availInner, it.MinC, it.MaxC);
            rw = stretchedW;
            double hb = rbb ? (stretchedW + it.PBCross) / iv.AspectRatio - it.PBMain : stretchedW / iv.AspectRatio;
            rh = Math.Max(0, hb);
        }

        // Flexbox §9.2 step 3: the flex base size.
        double basis = double.NaN;
        bool contentBasis = iv.FlexBasisContent;
        if (!contentBasis)
        {
            Length fb = iv.FlexBasis;
            if (fb.Kind == LengthKind.Auto)
            {
                basis = mainS;
            }
            else if (fb.Kind == LengthKind.CalcSize && !row)
            {
                // CSS Values 5 calc-size() on a column's flex-basis: the basis keyword is measured by the content-height trial, and the
                // calculation runs on that size when the trial is back (see FlexResolve).
                it.Flags |= BasisCalcFlag;
            }
            else if (row)
            {
                if (fb.Kind == LengthKind.CalcSize)
                {
                    // flex-basis: auto means the item's width, or its content when that is auto (Flexbox section 9.2 step 3).
                    GetIntrinsic(k, out _, out double basisMax);
                    _calcSizeAuto = double.IsNaN(mainS) ? basisMax : mainS;
                }

                basis = ResolveWidthBesideGutter(k, fb, cw, ph, gutter, iv.BoxSizing, availInner, false);
                _calcSizeAuto = double.NaN;
            }
            else
            {
                basis = HeightLen(fb, fx.PctH, pv, borderBox);
            }
        }

        double ratio = iv.AspectRatio;
        if (replaced && !(ratio > 0))
        {
            // CSS Sizing 4 §5: replaced content brings its natural ratio, which the flex algorithm uses like a preferred ratio (Flexbox §9.2 step 3 B).
            ratio = NaturalRatioOf(k);
        }

        // CSS Sizing 4 §5.1: `aspect-ratio: auto <ratio>` sizes the content box whatever box-sizing says.
        bool ratioBorderBox = borderBox && !iv.AspectRatioAuto;
        double crossForRatio = crossS;
        if (ratio > 0 && !replaced)
        {
            // The cross size the ratio transfers is held by min and max cross sizes (Flexbox §9.2 step 3 B, CSS Sizing 4 §5.1).
            if (!double.IsNaN(crossForRatio))
            {
                crossForRatio = Clamp(crossForRatio, it.MinC, it.MaxC);
            }
        }

        if (double.IsNaN(crossForRatio) && ratio > 0 && it.Align == AlignKind.Stretch && (mask & 12) == 0 && !fx.Wrap)
        {
            // Flexbox §9.8 (definite sizes): the stretched cross size of a single-line container with a definite cross size is definite.
            // A height that comes from the container's preferred aspect ratio is just as definite for an image, whose size does not
            // depend on its content (CSS Sizing 4 section 5.1).
            double contCross = row ? (double.IsNaN(fx.SpecH) && !fx.Wrap && replaced ? fx.RatioCross : fx.SpecH) : cw;
            if (!double.IsNaN(contCross))
            {
                double boxCross = Math.Max(0, contCross - it.CS - it.CE);
                crossForRatio = Clamp(Math.Max(0, boxCross - it.PBCross), it.MinC, it.MaxC);
            }
        }

        if (double.IsNaN(crossForRatio) && ratio > 0 && !replaced && it.MinC > 0)
        {
            // A minimum cross size transfers through the ratio even when the cross size itself is auto.
            crossForRatio = it.MinC;
        }

        double ratioMain = double.NaN;
        if (ratio > 0 && !double.IsNaN(crossForRatio))
        {
            double cb = ratioBorderBox ? crossForRatio + it.PBCross : crossForRatio;
            double mb2 = row ? cb * ratio : cb / ratio;
            ratioMain = Math.Max(0, ratioBorderBox ? mb2 - it.PBMain : mb2);
        }

        it.RatioMain = ratioMain;
        it.RatioMaxMain = double.PositiveInfinity;
        if (ratio > 0 && !replaced && double.IsFinite(it.MaxC))
        {
            // CSS Sizing 4 §5.1: a maximum cross size reaches the main axis through the ratio and bounds the content size suggestion.
            double mc = ratioBorderBox ? it.MaxC + it.PBCross : it.MaxC;
            double mm = row ? mc * ratio : mc / ratio;
            it.RatioMaxMain = Math.Max(0, ratioBorderBox ? mm - it.PBMain : mm);
        }
        bool needBaseTrial = false;
        double baseSize;
        if (!double.IsNaN(basis))
        {
            baseSize = basis;
        }
        else if (replaced && double.IsNaN(crossS) && ratio > 0 && !double.IsNaN(crossForRatio))
        {
            // Flexbox §9.8: a stretched item's cross size is definite, so the natural ratio carries it to the main size.
            baseSize = Math.Max(0, row ? crossForRatio * ratio : crossForRatio / ratio);
        }
        else if (replaced)
        {
            baseSize = row ? rw : rh;
            // Flexbox 1 section 9.2: the flex base size is not held by the item's own minimum. With nothing but a main minimum in the way, it is
            // the natural size; the minimum then applies to the hypothetical size and to the flexed one.
            double natural = row ? k.Node.ScaledNaturalWidth : k.Node.ScaledNaturalHeight;
            if (double.IsNaN(mainS) && double.IsNaN(crossS) && it.MinC == 0 && double.IsPositiveInfinity(it.MaxC) && minMain > natural && natural > 0
                && iv.Frame == FlowFrame.HorizontalTb && !iv.HasSizeContainment && !k.Node.NaturalIsDefault)
            {
                baseSize = natural;
            }
        }
        else if (ratio > 0 && !double.IsNaN(crossForRatio))
        {
            // Flexbox §9.2 step 3 B: an item with a preferred aspect ratio and a definite cross size takes its main size from the ratio.
            double crossBox = ratioBorderBox ? crossForRatio + it.PBCross : crossForRatio;
            double mainBox = row ? crossBox * ratio : crossBox / ratio;
            baseSize = Math.Max(0, ratioBorderBox ? mainBox - it.PBMain : mainBox);
        }
        else if (row && IsOrthogonalFlowRoot(k) && it.Align == AlignKind.Stretch && (mask & 12) == 0 && !fx.Wrap && !double.IsNaN(fx.SpecH))
        {
            // Flexbox §9.8: the stretched cross size of an orthogonal item is definite, so its content is measured at that line length.
            baseSize = OrthogonalContentWidth(k, Math.Max(0, fx.SpecH - it.CS - it.CE - it.PBCross));
        }
        else if (row)
        {
            GetIntrinsic(k, out _, out double imax);
            baseSize = Math.Min(imax, it.RatioMaxMain);
        }
        else
        {
            baseSize = 0;
            needBaseTrial = true;
        }

        it.Base = Math.Max(mainFloor, baseSize);

        // Flexbox §4.5: the automatic minimum size.
        if (minAuto)
        {
            if (scroll)
            {
                it.MinM = AutoBasedCalcMin(row ? iv.MinWidth : iv.MinHeight) ? ApplyCalcMin(in it, row, 0) : mainFloor;
            }
            else if (row)
            {
                GetIntrinsic(k, out double imin, out _);
                if (replaced)
                {
                    // A replaced item whose width is auto and whose minimum height gives it a width through its ratio has that width as its
                    // content size suggestion (Flexbox section 4.5, CSS Sizing 4 section 5.1).
                    imin = double.IsNaN(crossS) && ratio > 0 && it.MinC > 0 ? (ratioBorderBox ? ((it.MinC + it.PBCross) * ratio) - it.PBMain : it.MinC * ratio) : rw;
                    if (ratio > 0 && !double.IsNaN(crossForRatio) && !(double.IsNaN(crossS) && it.MinC > 0))
                    {
                        // Flexbox §4.5 and §9.8: a definite cross size (the style's, or a stretched item's) held by the minimum and maximum
                        // cross sizes gives, through the ratio, the width the content needs (CSS Sizing 4 §5.1).
                        double cc = Clamp(crossForRatio, it.MinC, it.MaxC);
                        double cbox = ratioBorderBox ? cc + it.PBCross : cc;
                        double mbox = cbox * ratio;
                        imin = Math.Max(0, ratioBorderBox ? mbox - it.PBMain : mbox);
                    }
                }
                else if (IsOrthogonalFlowRoot(k))
                {
                    // Flexbox 1 section 4.5: the content size suggestion is the content-based size; the root's width is its block size, which
                    // the specified size suggestion already covers.
                    imin = OrthogonalContentWidth(k);
                }
                else if (!double.IsNaN(ratioMain))
                {
                    // Flexbox §4.5 with CSS Sizing 4 §5.1: the content size suggestion of a box with a preferred ratio and a definite cross size.
                    imin = Math.Max(imin, ratioMain);
                }

                imin = Math.Min(imin, it.RatioMaxMain);

                double spec = double.IsNaN(mainS) ? double.PositiveInfinity : mainS;
                it.MinM = ApplyCalcMin(in it, row, Math.Min(Math.Min(spec, imin), it.MaxM));
            }
            else if (replaced)
            {
                double spec = double.IsNaN(mainS) ? double.PositiveInfinity : mainS;
                // Flexbox section 4.5: with a preferred ratio and a definite cross size the content size suggestion is the main size that ratio
                // gives, not the natural one (and not the specified height, which is the specified size suggestion).
                double contentSize = rh;
                if (!double.IsNaN(ratioMain) && !double.IsNaN(crossForRatio))
                {
                    // The cross size (a stretched item's is definite, Flexbox §9.8) reaches the ratio held by its minimum and maximum
                    // (Flexbox section 4.5, transferred size suggestion).
                    double cc = Clamp(crossForRatio, it.MinC, it.MaxC);
                    double cbox = ratioBorderBox ? cc + it.PBCross : cc;
                    contentSize = Math.Max(0, ratioBorderBox ? (cbox / ratio) - it.PBMain : cbox / ratio);
                }
                it.MinM = ApplyCalcMin(in it, row, Math.Min(Math.Min(spec, contentSize), it.MaxM));
            }
            else if (iv.HeightIsIntrinsic && !double.IsNaN(mainS))
            {
                // A form control's own height is its content size (it has no children to measure), so it is its automatic minimum.
                it.MinM = ApplyCalcMin(in it, row, Math.Min(mainS, it.MaxM));
            }
            else
            {
                it.Flags |= NeedMinTrial;
            }
        }
        else
        {
            it.MinM = double.IsNaN(minMain) ? mainFloor : minMain;
        }

        if (!row && k.Kind == BoxKind.Container && k.Context == FormattingContext.Table && !scroll)
        {
            // CSS Tables 3 §3.2 and §4: a table is never shorter than its rows need, whatever min-height and height say, so the content
            // height is a floor for it (on top of an explicit minimum).
            it.Flags |= NeedMinTrial | TableMinFlag;
            double def = double.IsNaN(basis) ? (iv.FlexBasisContent || iv.FlexBasis.Kind != LengthKind.Auto ? double.NaN : mainS) : basis;
            if (!double.IsNaN(def))
            {
                it.Flags |= NeedBaseTrial | TableCapFlag;
                it.TableDef = def;
            }
            it.MinExplicit = double.IsNaN(minMain) ? 0 : minMain;
        }

        if (needBaseTrial || (it.Flags & BasisCalcFlag) != 0)
        {
            it.Flags |= NeedBaseTrial;
        }

        // The cross size of a column item is settled now: its width decides the content height (Flexbox §9.2 step 3 C).
        if (!row)
        {
            double inner;
            bool stretchOk = it.Align == AlignKind.Stretch && double.IsNaN(crossS) && (mask & 12) == 0 && !fx.Wrap;
            if (!double.IsNaN(crossS))
            {
                inner = Clamp(crossS, it.MinC, it.MaxC);
            }
            else if (stretchOk)
            {
                inner = Clamp(availInner, it.MinC, it.MaxC);
            }
            else if (replaced)
            {
                inner = Clamp(rw, it.MinC, it.MaxC);
            }
            else
            {
                GetIntrinsic(k, out double imin, out double imax);
                inner = Clamp(Math.Min(imax, Math.Max(imin, availInner)), it.MinC, it.MaxC);
            }

            it.Cross = inner + it.PBCross;
            it.HypoCross = it.Cross;
        }
    }

    /// <summary>Flexbox §9.3 to §9.7: hypothetical main sizes, flex lines and flexible lengths.</summary>
    /// <summary>
    /// The physical sides a box's <c>margin-trim</c> names (CSS Box 4 section 3.3): block-start and block-end follow the writing mode,
    /// inline-start and inline-end the writing mode and direction.
    /// </summary>
    private static void PhysicalMarginTrim(in ComputedValues v, out bool top, out bool right, out bool bottom, out bool left)
    {
        int bits = v.Ext.MarginTrim;
        bool blockStart = (bits & 1) != 0, blockEnd = (bits & 2) != 0, inlineStart = (bits & 4) != 0, inlineEnd = (bits & 8) != 0;
        bool rtl = v.Direction == DirectionKind.Rtl;
        switch (v.WritingMode)
        {
            case WritingModeKind.VerticalRl:
            case WritingModeKind.SidewaysRl:
                top = rtl ? inlineEnd : inlineStart;
                bottom = rtl ? inlineStart : inlineEnd;
                right = blockStart;
                left = blockEnd;
                break;
            case WritingModeKind.VerticalLr:
                top = rtl ? inlineEnd : inlineStart;
                bottom = rtl ? inlineStart : inlineEnd;
                left = blockStart;
                right = blockEnd;
                break;
            case WritingModeKind.SidewaysLr:
                top = rtl ? inlineStart : inlineEnd;
                bottom = rtl ? inlineEnd : inlineStart;
                left = blockStart;
                right = blockEnd;
                break;
            default:
                top = blockStart;
                bottom = blockEnd;
                left = rtl ? inlineEnd : inlineStart;
                right = rtl ? inlineStart : inlineEnd;
                break;
        }
    }

    private void FlexResolve(int fi)
    {
        ref FlexFrame fx = ref _fx[fi];
        int s = fx.ItemStart, n = fx.ItemCount;
        bool trim = fx.TrimMS || fx.TrimME || fx.TrimCS || fx.TrimCE;
        if (trim)
        {
            // Resolving runs again when sizes are re-measured, and which margins sit at an edge can change with the lines.
            for (int i = s; i < s + n; i++)
            {
                ref FlexItem it = ref _items[i];
                it.MS = it.OMS;
                it.ME = it.OME;
                it.CS = it.OCS;
                it.CE = it.OCE;
            }
        }

        for (int i = s; i < s + n; i++)
        {
            ref FlexItem it = ref _items[i];
            if ((it.Flags & (NeedBaseTrial | NeedMinTrial)) != 0)
            {
                double content = Math.Max(0, it.TrialH - it.PBMain);
                if ((it.Flags & NeedBaseTrial) != 0)
                {
                    it.Base = (it.Flags & TableCapFlag) != 0 ? it.TableDef + it.TrialCaps : (it.Flags & BasisCalcFlag) != 0 ? CalcBasisColumn(in it, content, fx.SpecH) : content;
                }

                if ((it.Flags & NeedMinTrial) != 0)
                {
                    double spec = double.IsNaN(it.MainSpec) ? double.PositiveInfinity : it.MainSpec;
                    // With a preferred ratio and a definite cross size the content size suggestion also holds the size the ratio gives.
                    double suggestion = Math.Min(double.IsNaN(it.RatioMain) ? content : Math.Max(content, it.RatioMain), it.RatioMaxMain);
                    it.MinM = (it.Flags & TableMinFlag) != 0
                        ? Math.Max(it.MinExplicit, content)
                        : ApplyCalcMin(in it, fx.Row, Math.Min(Math.Min(spec, suggestion), (it.Flags & MinKeywordFlag) != 0 ? double.PositiveInfinity : it.MaxM));
                }
            }

            it.Hypo = Clamp(it.Base, it.MinM, it.MaxM);
            it.Flags &= ~(FrozenFlag | MinViolationFlag);
        }

        // §9.3: flex lines.
        double avail = fx.AvailMain;
        int lineStart = fx.LineStart;
        int lines = 0;
        int first = s;
        double sum = 0;
        double maxLine = 0;
        // With margin-trim the item that ends a line has its main-end margin discarded and the one that starts it its main-start margin, so a
        // line's size counts the margin of the last item so far as discarded until another item joins it.
        double lastTrim = 0;
        bool lineActive = false;
        bool balanced = fx.Wrap && fx.Balance && n > 1 && BalanceBreaks(in fx, s, n, avail);
        for (int i = s; i < s + n; i++)
        {
            ref FlexItem it = ref _items[i];
            double outer = it.Hypo + it.PBMain + it.MS + it.ME;
            double tEnd = fx.TrimME ? it.ME : 0;
            bool ignored = fx.Round2 && (it.Flags & CollapsedFlag) != 0;
            double gapHere = ignored || !lineActive ? 0 : fx.MainGap;
            bool breakBefore = fx.Wrap && i > first && !ignored && (balanced ? _balBreak[i - s] : sum + lastTrim + gapHere + outer - tEnd > avail + 1e-6);
            if (breakBefore)
            {
                AddLine(lineStart + lines++, first, i - first, sum);
                maxLine = Math.Max(maxLine, sum);
                first = i;
                sum = 0;
                lastTrim = 0;
                lineActive = false;
                gapHere = 0;
            }

            if (i > first)
            {
                sum += lastTrim;
            }

            double tStart = i == first && fx.TrimMS ? it.MS : 0;
            sum += gapHere + outer - tStart - tEnd;
            lineActive |= !ignored;
            lastTrim = tEnd;
        }

        if (n > 0)
        {
            AddLine(lineStart + lines++, first, s + n - first, sum);
            maxLine = Math.Max(maxLine, sum);
        }

        fx.LineCount = lines;
        _lineTop = lineStart + lines;
        if (trim)
        {
            // CSS Box 4 section 3.3: the margins that adjoin the container's content edges are discarded before sizes are resolved.
            for (int l = 0; l < lines; l++)
            {
                FlexLine ln = _lines[lineStart + l];
                if (fx.TrimMS)
                {
                    _items[ln.First].MS = 0;
                }

                if (fx.TrimME)
                {
                    _items[ln.First + ln.Count - 1].ME = 0;
                }

                if ((fx.TrimCS && l == 0) || (fx.TrimCE && l == lines - 1))
                {
                    for (int j = ln.First; j < ln.First + ln.Count; j++)
                    {
                        if (fx.TrimCS && l == 0)
                        {
                            _items[j].CS = 0;
                        }

                        if (fx.TrimCE && l == lines - 1)
                        {
                            _items[j].CE = 0;
                        }
                    }
                }
            }
        }

        // §9.2 step 9: with no definite main size the container is as large as its content wants.
        if (double.IsNaN(fx.MainSize))
        {
            fx.MainSize = Clamp(maxLine, fx.MinH, fx.MaxH);
            if (!fx.Row && HasCalcSizeHeight(in _boxes.Make(fx.BoxIdx).Values))
            {
                // CSS Values 5 calc-size(): the lines were broken against an indefinite size, and the calculation then gives the main size the
                // items are flexed in (Flexbox section 9.2, step 3: available main space).
                double calc = fx.MainSize;
                CalcSizeHeights(in _frames[fx.FrameIdx], ref calc, maxLine, 0);
                fx.MainSize = calc;
            }
        }

        for (int l = 0; l < lines; l++)
        {
            ResolveFlexibleLengths(ref fx, lineStart + l);
        }

        if (!fx.Row)
        {
            // Flexbox §9.4 step 7 with CSS Sizing 4 §5.1: a column item with a preferred ratio and an auto width takes its width from the
            // main size flexing gave it, unless a stretch to a definite single-line cross size decides it.
            for (int i = s; i < s + n; i++)
            {
                ref FlexItem it = ref _items[i];
                ref readonly ComputedValues iv = ref _boxes.Make(it.Box).Values;
                double ratio = iv.AspectRatio;
                if (!(ratio > 0) || !double.IsNaN(it.CrossStyle) || (it.AutoMask & 12) != 0)
                {
                    continue;
                }

                if (it.Align == AlignKind.Stretch && !fx.Wrap)
                {
                    continue;
                }

                bool bb = iv.BoxSizing == BoxSizingKind.BorderBox && !iv.AspectRatioAuto;
                double cross = bb ? (it.Target + it.PBMain) * ratio - it.PBCross : it.Target * ratio;
                cross = Clamp(Math.Max(0, cross), it.MinC, it.MaxC);
                it.Cross = cross + it.PBCross;
                it.HypoCross = it.Cross;
            }
        }

        // Which items still need a layout to learn their cross size (row containers only; a column item's width is known).
        for (int i = s; i < s + n; i++)
        {
            ref FlexItem it = ref _items[i];
            it.Flags &= ~NeedCrossTrial;
            if (!fx.Row || (fx.Round2 && (it.Flags & CollapsedFlag) != 0))
            {
                continue;
            }

            bool baseline = (it.Flags & BaselineFlag) != 0;
            bool crossAuto = double.IsNaN(it.CrossStyle);
            bool stretches = it.Align == AlignKind.Stretch && crossAuto && (it.AutoMask & 12) == 0;
            bool lineIsContainer = !fx.Wrap && !double.IsNaN(fx.CrossSize);
            if (baseline || (crossAuto && !(stretches && lineIsContainer)))
            {
                it.Flags |= NeedCrossTrial;
            }
            else if (!crossAuto)
            {
                it.HypoCross = Clamp(it.CrossStyle, it.MinC, it.MaxC) + it.PBCross;
            }
        }
    }

    private bool[] _balBreak = [];
    private double[] _balCost = [];
    private double[] _balSize = [];

    // The most items times lines the balancing tables hold; a container past it breaks greedily like an unbalanced one.
    private const int MaxBalanceCells = 1 << 20;

    /// <summary>
    /// Flexbox 2 §9.3 and §9.7: the line breaks of a balancing multi-line container. The line count is what greedy filling gives with item sizes
    /// floored at zero, or the minimum line count if that is larger (and not more than the items); the items are then divided into that many
    /// contiguous lines, none over the inner main size unless it holds one item, minimizing the sum of squared differences from the inner main
    /// size, ties going to the most items on the first line, then the second, and so on. Sets <c>_balBreak[k]</c> when item k starts a line.
    /// Returns false when the tables would be too large, and the caller then fills greedily.
    /// </summary>
    private bool BalanceBreaks(in FlexFrame fx, int s, int n, double avail)
    {
        if (_balSize.Length < n + 1)
        {
            _balSize = new double[Math.Max(n + 1, _balSize.Length * 2)];
            _balBreak = new bool[_balSize.Length];
        }

        double[] size = _balSize;
        for (int k = 0; k < n; k++)
        {
            ref FlexItem it = ref _items[s + k];
            size[k] = Math.Max(0, it.Hypo + it.PBMain + it.MS + it.ME);
        }

        // The greedy line count with sizes floored at zero.
        int lines = 1;
        double run = size[0];
        for (int k = 1; k < n; k++)
        {
            if (run + fx.MainGap + size[k] > avail + 1e-6)
            {
                lines++;
                run = size[k];
            }
            else
            {
                run += fx.MainGap + size[k];
            }
        }

        lines = Math.Max(lines, Math.Min(fx.MinLines, n));
        return lines > 1 && BalanceCore(size, _balBreak, n, fx.MainGap, avail, lines);
    }

    /// <summary>
    /// Divides <paramref name="n"/> items of the given sizes into exactly <paramref name="lines"/> contiguous lines as Flexbox 2 §9.7 asks (see
    /// <see cref="BalanceBreaks"/>), setting <c>breaks[k]</c> when item k starts a line. An infinite <paramref name="avail"/> minimizes the
    /// sum of squared line sizes instead, which is the same order the differences from a very large size give. False when no division exists
    /// or the tables would be too large.
    /// </summary>
    private bool BalanceCore(ReadOnlySpan<double> size, bool[] breaks, int n, double gap, double avail, int lines)
    {
        if ((long)lines * (n + 1) > MaxBalanceCells)
        {
            return false;
        }

        int cells = (lines + 1) * (n + 1);
        if (_balCost.Length < cells)
        {
            _balCost = new double[cells];
        }

        // best[k * (n + 1) + i]: the least squared error dividing items i.. into k lines; infinity when it cannot be done.
        const double Inf = double.PositiveInfinity;
        bool open = double.IsInfinity(avail);
        int w = n + 1;
        double[] best = _balCost;
        for (int i = 0; i <= n; i++)
        {
            best[i] = i == n ? 0 : Inf;
        }

        for (int k = 1; k <= lines; k++)
        {
            for (int i = 0; i < n; i++)
            {
                double least = Inf;
                double len = 0;
                for (int j = i + 1; j <= n; j++)
                {
                    len += size[j - 1] + (j - 1 > i ? gap : 0);
                    if (j - i > 1 && len > avail + 1e-6)
                    {
                        break;
                    }

                    double rest = best[((k - 1) * w) + j];
                    if (rest == Inf)
                    {
                        continue;
                    }

                    double e = open ? len : avail - len;
                    double c = (e * e) + rest;
                    if (c < least)
                    {
                        least = c;
                    }
                }

                best[(k * w) + i] = least;
            }

            best[(k * w) + n] = Inf;
        }

        if (best[(lines * w) + 0] == Inf)
        {
            return false;
        }

        // Walk from the front, taking at every line the longest first segment that still reaches the least total (ties to the most items).
        Array.Clear(breaks, 0, n);
        int at = 0;
        for (int k = lines; k >= 1; k--)
        {
            double target = best[(k * w) + at];
            int chosen = -1;
            double len = 0;
            double limit = 1e-9 * Math.Max(1, Math.Abs(target));
            for (int j = at + 1; j <= n; j++)
            {
                len += size[j - 1] + (j - 1 > at ? gap : 0);
                if (j - at > 1 && len > avail + 1e-6)
                {
                    break;
                }

                double rest = best[((k - 1) * w) + j];
                if (rest == Inf)
                {
                    continue;
                }

                double e = open ? len : avail - len;
                if (Math.Abs((e * e) + rest - target) <= limit)
                {
                    chosen = j;
                }
            }

            if (chosen < 0)
            {
                return false;
            }

            if (at > 0)
            {
                breaks[at] = true;
            }

            at = chosen;
        }

        return true;
    }

    private void AddLine(int index, int first, int count, double used)
    {
        if (index >= _lines.Length)
        {
            Array.Resize(ref _lines, Math.Max(_lines.Length * 2, index + 1));
        }

        _lines[index] = new FlexLine { First = first, Count = count, MainUsed = used };
    }

    /// <summary>Flexbox §9.7: resolving flexible lengths for one line.</summary>
    private void ResolveFlexibleLengths(ref FlexFrame fx, int lineIdx)
    {
        ref FlexLine line = ref _lines[lineIdx];
        int a = line.First, b = line.First + line.Count;
        double gaps = fx.MainGap * Math.Max(0, ActiveCount(in fx, in line) - 1);
        bool grow = line.MainUsed < fx.MainSize;
        double initialFree = 0;
        int unfrozen = 0;
        for (int i = a; i < b; i++)
        {
            ref FlexItem it = ref _items[i];
            double factor = grow ? it.Grow : it.Shrink;
            bool frozen = factor == 0 || (grow ? it.Base > it.Hypo : it.Base < it.Hypo);
            if (frozen)
            {
                it.Flags |= FrozenFlag;
                it.Target = it.Hypo;
            }
            else
            {
                it.Flags &= ~FrozenFlag;
                it.Target = it.Base;
                unfrozen++;
            }
        }

        initialFree = FreeSpace(a, b, fx.MainSize, gaps);
        for (int round = 0; unfrozen > 0 && round < MaxResolveRounds; round++)
        {
            double remaining = FreeSpace(a, b, fx.MainSize, gaps);
            double sumFactor = 0, scaledSum = 0;
            for (int i = a; i < b; i++)
            {
                ref FlexItem it = ref _items[i];
                if ((it.Flags & FrozenFlag) == 0)
                {
                    double f = grow ? it.Grow : it.Shrink;
                    sumFactor += f;
                    scaledSum += it.Shrink * Math.Max(0, it.Base + it.MainGutter);
                }
            }

            if (sumFactor < 1)
            {
                double scaled = initialFree * sumFactor;
                if (Math.Abs(scaled) < Math.Abs(remaining))
                {
                    remaining = scaled;
                }
            }

            double total = 0;
            for (int i = a; i < b; i++)
            {
                ref FlexItem it = ref _items[i];
                if ((it.Flags & FrozenFlag) != 0)
                {
                    continue;
                }

                double t = it.Base;
                if (grow)
                {
                    if (sumFactor > 0)
                    {
                        t = it.Base + remaining * it.Grow / sumFactor;
                    }
                }
                else if (scaledSum > 0)
                {
                    t = it.Base + remaining * (it.Shrink * Math.Max(0, it.Base + it.MainGutter)) / scaledSum;
                }

                double clamped = Clamp(t, it.MinM, it.MaxM);
                // Below zero only as far as the minimum goes there (see ResolveWidthBesideGutter).
                double least = Math.Min(0, it.MinM);
                if (clamped < least)
                {
                    clamped = least;
                }

                total += clamped - t;
                it.Target = t;
                it.BaseAbove = clamped;
            }

            // §9.7 step 4e: freeze on the violations; with none, freeze everything.
            for (int i = a; i < b; i++)
            {
                ref FlexItem it = ref _items[i];
                if ((it.Flags & FrozenFlag) != 0)
                {
                    continue;
                }

                double clamped = it.BaseAbove;
                double unclamped = it.Target;
                it.Target = clamped;
                bool freeze = total == 0 || (total > 0 && clamped > unclamped) || (total < 0 && clamped < unclamped);
                if (freeze)
                {
                    it.Flags |= FrozenFlag;
                    unfrozen--;
                }
            }
        }

        // Rounds are capped (hostile min/max mixes); what is left keeps its clamped value.
        for (int i = a; i < b; i++)
        {
            ref FlexItem it = ref _items[i];
            it.Flags &= ~FrozenFlag;
            it.BaseAbove = 0;
        }
    }

    // Flexbox §9.4 step 11: in the second round collapsed items are ignored entirely, so they take no gap either.
    private int ActiveCount(in FlexFrame fx, in FlexLine line)
    {
        if (!fx.Round2)
        {
            return line.Count;
        }

        int n = 0;
        for (int i = line.First; i < line.First + line.Count; i++)
        {
            if ((_items[i].Flags & CollapsedFlag) == 0)
            {
                n++;
            }
        }

        return n;
    }

    private double FreeSpace(int a, int b, double mainSize, double gaps)
    {
        double used = gaps;
        for (int i = a; i < b; i++)
        {
            ref FlexItem it = ref _items[i];
            double size = (it.Flags & FrozenFlag) != 0 ? it.Target : it.Base;
            used += size + it.PBMain + it.MS + it.ME;
        }

        return mainSize - used;
    }
}
