using OneRender.Style;
using OneRender.Tree;

namespace OneRender.Layout;

public sealed partial class BlockLayoutEngine
{
    private void OpenChild(int pi, Box c)
    {
        // Items of a flex container are opened like the root of a block formatting context of their own, at the size flex layout chose.
        bool parentIsFlex = (_frames[pi].Flags & FrameFlags.Flex) != 0;
        bool parentIsRoot = _frames[pi].Box < 0 || parentIsFlex;
        bool shrink = _shrinkNext && parentIsRoot;
        _shrinkNext = false;
        int preFragment = _absPre;
        _absPre = -1;
        bool forced = _absForce;
        _absForce = false;
        bool outOfFlow = !parentIsRoot && (c.Flags & BoxTraits.OutOfFlow) != 0;
        if (outOfFlow && c.Values.Floating == FloatKind.None)
        {
            // Absolutely positioned boxes wait until their containing block is final (CSS2 §10.1); until then they only hold a place.
            if (c.Values.Position is PositionKind.Absolute or PositionKind.Fixed)
            {
                QueueAbsolute(pi, c);
            }

            return;
        }

        if (c.Kind == BoxKind.Marker)
        {
            if ((c.Flags & BoxTraits.OutsideMarker) != 0)
            {
                GiveEmptyItemALine(pi);
                PlaceOutsideMarker(pi, c); // after the line exists, so floats beside the item have been placed
            }

            return;
        }

        if (c.Kind is not (BoxKind.Container or BoxKind.Replaced))
        {
            return;
        }

        if (_sp >= MaxDepth)
        {
            if (!_depthReported)
            {
                _depthReported = true;
                _boxes.Styled.Diagnostics.Add(DiagnosticKind.LimitExceeded, "block nesting deeper than " + MaxDepth.ToString(System.Globalization.CultureInfo.InvariantCulture) + " levels is not laid out");
            }

            return;
        }

        if (!parentIsRoot && (c.Flags & BoxTraits.OutOfFlow) == 0)
        {
            // Auto clamp: with the lines that fit all placed, the clamp point is before the first block that has lines of its own.
            int autoClamp = ClampFrameOf(pi);
            bool afterBoxKnown = autoClamp >= 0 && _frames[autoClamp].ClampAuto && _frames[autoClamp].ClampNotImmediate && _frames[autoClamp].ClampAfterBox >= 0;
            bool afterBoxClosed = afterBoxKnown && ClampAfterBoxClosed(autoClamp, pi, c.Index);
            // CSS Overflow 4 section 5.1: a clamp point between two in-flow blocks lets everything up to the end of the first one stay.
            if (autoClamp >= 0 && _frames[autoClamp].ClampAuto && _frames[autoClamp].ClampLeft <= 0 && (!_frames[autoClamp].ClampNotImmediate || (afterBoxKnown ? afterBoxClosed : BlockHasLines(c))))
            {
                ClampReached(autoClamp, pi);
                return;
            }
        }

        ref readonly ComputedValues v = ref c.Values;
        ref Frame f = ref _frames[pi];
        // Multicol 1 §6: a column-span: all box is as wide as the whole container, not one column.
        double w = f.ContentWidth;
        if (_out.PageWidthDeltas is { } widthDeltas && !outOfFlow && (uint)c.Index < (uint)widthDeltas.Length && !double.IsNaN(widthDeltas[c.Index]))
        {
            // Paged Media 3 §7: a box that starts on a page of another width is laid out against that page's width. The parent's own
            // adjustment is already in its width, so only the difference between the two pages' widths is added.
            int parentBox = f.Box;
            double parentDelta = parentBox >= 0 && (uint)parentBox < (uint)widthDeltas.Length && !double.IsNaN(widthDeltas[parentBox]) ? widthDeltas[parentBox] : 0;
            w = Math.Max(0, w + widthDeltas[c.Index] - parentDelta);
        }

        double spanShift = 0;
        ClearKind clearK = v.Clear;
        if (v.ColumnSpan == ColumnSpanKind.All && !outOfFlow)
        {
            if ((f.Flags & FrameFlags.Multicol) != 0)
            {
                w = f.McFullW;
                clearK = ClearKind.Both;
            }
            else if (SpannerContainer(pi, out int mcIndex))
            {
                clearK = ClearKind.Both;
                // Multicol 1 section 6.1: a spanner deeper in the container's flow is as wide as the container's content box and starts at
                // its edge, however the blocks around it are inset.
                w = _frames[mcIndex].McFullW;
                spanShift = f.BfcLeft;
            }
        }
        // CSS Overflow 4 section 5.3.1: a line-clamp container shows the lines up to its clamp point (BlockLayoutEngine.LineClamp.cs).
        bool clampBox = IsLineClamp(c, in v);
        int clampLimit = -1;
        bool clampFromFit = false;
        bool clampNotImmediate = false;
        bool clampDiscard = false;
        int clampKeep = 0;
        if (clampBox)
        {
            _probeNotImmediate = false;
            clampLimit = ClampLimit(c, FragmentAt(in f), shrink || outOfFlow, w, PercentBasisFor(in f, in v), out clampFromFit);
            clampNotImmediate = clampFromFit && _probeNotImmediate;
            clampKeep = _lastKeep;
            _lastKeep = 0;
            f = ref _frames[pi];
        }
        else if (v.IsMulticol && v.Ext.Continue == 1 && v.Ext.BlockEllipsisKind != 0 && _probeBox != c.Index && c.Kind == BoxKind.Container)
        {
            // CSS Overflow 4 section 5.3.3: a multicol container that discards its overflow ends at the last line of its last kept
            // column, which takes the block ellipsis. A first pass finds that line; the real pass stops there.
            clampDiscard = true;
            clampLimit = ProbeFittingLines(c, FragmentAt(in f), shrink || outOfFlow, w, PercentBasisFor(in f, in v), true);
            f = ref _frames[pi];
        }
        bool rtl = (f.Flags & FrameFlags.Rtl) != 0;
        bool isFloat = outOfFlow;
        // A box whose writing mode runs along other axes than its parent's is sized like a replaced box and lays its content out in its own frame.
        bool island = c.Kind == BoxKind.Container && v.IsFlowRoot && IsFlowRootContext(c.Context);

        // CSS2 §10.3.5 and §10.3.9: a float or a shrink-to-fit box (inline-block) never has auto margins; they compute to 0.
        if (isFloat)
        {
            shrink = true;
        }

        // Percentages on a flow root's margins and padding resolve against its containing block's inline size, which is not the line
        // length its content runs along (CSS Writing Modes 4 §7.2).
        double pw = w;
        if (!double.IsNaN(_pctBasis))
        {
            pw = _pctBasis;
            _pctBasis = double.NaN;
        }

        double pl = Pad(v.PaddingLeft, pw), pr = Pad(v.PaddingRight, pw), pt = BlockPad(v.PaddingTop, pw), pb = BlockPad(v.PaddingBottom, pw);
        double bl = v.BorderLeftWidth, br = v.BorderRightWidth, bt = v.BorderTopWidth, bb = v.BorderBottomWidth;
        TableLevel? tableLevel = null;
        bool tableCell = false;
        if (c.Kind == BoxKind.Container && c.Context == FormattingContext.Table && !island)
        {
            // CSS2 §17.6.2: a collapsing table's border is half the collapsed border at its edge, and it has no padding.
            tableLevel = TablePrepare(c, w);
            if (tableLevel is not null)
            {
                bl = tableLevel.Bl;
                br = tableLevel.Br;
                bt = tableLevel.Bt;
                bb = tableLevel.Bb;
                pl = tableLevel.Pl;
                pr = tableLevel.Pr;
                pt = tableLevel.Pt;
                pb = tableLevel.Pb;
            }
        }
        else if (_tcActive && c.Context == FormattingContext.TableCell)
        {
            // The cell's borders come from the table's border model, and cells have no margins (CSS2 §17.5).
            _tcActive = false;
            tableCell = true;
            bl = _tcL;
            br = _tcR;
            bt = _tcT;
            bb = _tcB;
        }

        double ph = pl + pr + bl + br, pv = pt + pb + bt + bb;
        // CSS Overflow 3 §3: the scrollbars of a scroll container take room from its content box, inside the border box.
        double gutL = 0, gutR = 0, gutB = 0;
        if (_sbOn && tableLevel is null && !tableCell && c.Kind == BoxKind.Container && !island && c.Index != _vpSource && ScrollbarBits.Applies(in v))
        {
            ScrollbarBits.GuttersOf(_boxes, c.Index, in v, out gutL, out gutR, out gutB);
        }

        double forceW = double.NaN, forceH = double.NaN;
        if (parentIsFlex)
        {
            forceW = _fx[f.FlexIndex].ForceW;
            forceH = _fx[f.FlexIndex].ForceH;
        }
        double mt = BlockMargin(v.MarginTop, pw), mb = BlockMargin(v.MarginBottom, pw);
        double mlv = MarginPx(v.MarginLeft, pw), mrv = MarginPx(v.MarginRight, pw);
        // CSS Box 4 section 3.3.1: the block-start margin of the first in-flow block-level child of a container that trims it is discarded,
        // and so is any margin collapsed with it (the next siblings' while earlier children have collapsed through, a first child's own first child).
        bool trimmedStart = !isFloat && !parentIsRoot && f.TrimTop && (f.Flags & (FrameFlags.AnyChild | FrameFlags.HasContent)) == 0;
        if (trimmedStart)
        {
            mt = 0;
        }

        // The same at the end edge: the last in-flow child's block-end margin, and every margin of the empty boxes that follow the last box
        // with content, which collapse through to it.
        bool trimAll = !isFloat && !parentIsRoot && f.TrimBottom && (f.TrimAll || f.TrimLast < 0 || f.TrimTail);
        bool trimmedEnd = !trimAll && !isFloat && !parentIsRoot && f.TrimBottom && f.TrimLast == c.Index;
        if (trimAll)
        {
            mt = mb = 0;
        }
        else if (trimmedEnd)
        {
            mb = 0;
            _frames[pi].TrimTail = true;
            f = ref _frames[pi];
        }

        if (tableCell)
        {
            mt = mb = mlv = mrv = 0;
        }

        bool mlAuto = v.MarginLeft.IsAuto && !shrink && !tableCell, mrAuto = v.MarginRight.IsAuto && !shrink && !tableCell;
        double mlFixed = mlAuto ? 0 : mlv, mrFixed = mrAuto ? 0 : mrv;
        double availContent = Math.Max(0, w - mlFixed - mrFixed - ph);

        bool replaced = c.Kind == BoxKind.Replaced || island;
        bool topAdjoinsParent = (f.Flags & (FrameFlags.AnyChild | FrameFlags.TopPending)) == FrameFlags.TopPending;
        double replacedH = double.NaN, replacedW = 0;
        bool bfc;
        if (replaced)
        {
            bfc = true;
            if (island)
            {
                MeasureFlowRoot(c, preFragment >= 0 ? new Fragment(_out, preFragment) : FragmentAt(in f), in v, w, !c.Parent.IsNull && c.Parent.Context == FormattingContext.Grid && v.Height.Kind == LengthKind.Auto ? GridAreaBasis(c) : f.Box >= 0 && SizeContainedAuto(f.Box) ? double.NaN : PercentBasisFor(in f, in v), ph, pv, availContent, forced && !isFloat ? _absW - ph : double.NaN, out replacedW, out replacedH, FlowCap(pi, in f), blockLevel: !shrink && !isFloat && !forced && !parentIsFlex && c.Values.Display.Outside == OuterDisplay.Block);
                if (forced && !isFloat && !double.IsNaN(_absH))
                {
                    // The size a grid or positioned box settled on is the root's physical height; its own size rules gave only a first guess.
                    replacedH = _absH;
                }

                f = ref _frames[pi];
            }
            else
            {
                // CSS Sizing 4 §4.2: a stretched block size fills the containing block's definite height less the box's margins; with no
                // definite height it behaves as auto.
                double stretchH = double.NaN;
                if (v.Height.Kind == LengthKind.Stretch || v.MinHeight.Kind == LengthKind.Stretch || v.MaxHeight.Kind == LengthKind.Stretch)
                {
                    // The block an anonymous box wraps content for is the one whose height is meant.
                    int sk = pi;
                    while (sk > 0 && _frames[sk].Box >= 0 && _boxes.Make(_frames[sk].Box).IsAnonymous)
                    {
                        sk--;
                    }

                    double basisH = sk == pi ? PercentBasisFor(in f, in v) : PercentBasisH(in _frames[sk]);
                    if (double.IsNaN(basisH) && _frames[pi].Box < 0)
                    {
                        basisH = _atomicStretchBasis;
                    }

                    // A box on a line keeps both margins: it is laid out as a root of its own, where no margin adjoins anything.
                    bool onLine = _frames[pi].Box < 0;
                    stretchH = double.IsNaN(basisH) ? double.NaN : Math.Max(0, basisH - (topAdjoinsParent && !onLine ? 0 : mt) - (!onLine && f.BottomEdge == 0 && IsLastInFlow(c) ? 0 : mb) - pv);
                }

                ReplacedContentSize(c, in v, w, PercentBasisFor(in f, in v), ph, pv, availContent, out replacedW, out replacedH, stretchH);
            }

            if (_gridReplacedForce)
            {
                // A grid item's used size was settled by the grid algorithm.
                _gridReplacedForce = false;
                replacedW = _absRepW;
                replacedH = _absRepH;
            }
            else if (parentIsFlex)
            {
                // The other axis follows the ratio only when it is auto and the content has a ratio; a size the style gives stays.
                bool hasRatio = v.AspectRatio > 0 || NaturalRatioOf(c) > 0;
                bool hFixed = v.Height.Kind is LengthKind.Px or LengthKind.Percent or LengthKind.Calc or LengthKind.Stretch;
                bool wFixed = v.Width.Kind is LengthKind.Px or LengthKind.Percent or LengthKind.Calc or LengthKind.Stretch;
                ForceReplaced(forceW, forceH, ph, pv, ref replacedW, ref replacedH, hasRatio && !hFixed, hasRatio && !wFixed);
            }
        }
        else
        {
            bfc = EstablishesBfc(c, in v, parentIsRoot);
        }

        double borderW, ml, mr, contentW;
        bool gutterInWidth = false;
        if (!double.IsNaN(forceW))
        {
            // Flexbox §9.7: the flex algorithm has fixed the item's main or cross size; margins were resolved by the container.
            borderW = forceW;
            contentW = Math.Max(0, forceW - ph);
            ml = mlAuto ? 0 : mlv;
            mr = mrAuto ? 0 : mrv;
        }
        else
        {
            // A shrink-to-fit box is as wide as its content plus its gutters; any other box keeps the width it was given.
            gutterInWidth = shrink && v.Width.IsAuto && gutL + gutR > 0 && !forced;
            double ratioW = double.NaN, tMinW = 0, tMaxW = double.PositiveInfinity;
            if (!replaced)
            {
                RatioTransfer(in v, PercentBasisFor(in f, in v), mt, mb, ph, pv, out ratioW, out tMinW, out tMaxW);
            }

            // CSS Align 3 §6.2: on a block-level box justify-self other than normal, auto or stretch sizes an auto width as fit-content and
            // positions the box within the line; auto margins take the free space first.
            bool selfAligned = !shrink && !isFloat && !forced && !tableCell && tableLevel is null && f.Box >= 0 && (f.Flags & FrameFlags.Flex) == 0
                && v.JustifySelf is not (AlignKind.Auto or AlignKind.Normal or AlignKind.Stretch)
                && _boxes.Make(f.Box).Context is FormattingContext.Block or FormattingContext.FlowRoot;
            if (selfAligned)
            {
                ResolveBoxWidth(c, in v, replaced, replacedW, w, w, ph, 0, true, rtl, false, false, MarginPx(v.MarginLeft, w), MarginPx(v.MarginRight, w), ratioW, tMinW, tMaxW, out borderW, out ml, out mr, out contentW);
                double freeW = w - borderW - ml - mr;
                bool autoL = v.MarginLeft.IsAuto, autoR = v.MarginRight.IsAuto;
                if (autoL || autoR)
                {
                    double share = Math.Max(0, freeW);
                    if (autoL && autoR)
                    {
                        ml += share / 2;
                        mr += share / 2;
                    }
                    else if (autoL)
                    {
                        ml += share;
                    }
                    else
                    {
                        mr += share;
                    }
                }
                else
                {
                    double frac = SelfFraction(v.JustifySelf, in v, v.Frame, rtl, inlineAxis: true);
                    if (freeW < 0 && v.JustifySelfOverflow == AlignOverflowKind.Safe)
                    {
                        frac = rtl ? 1 : 0;
                    }

                    ml += freeW * frac;
                    mr += freeW * (1 - frac);
                }
            }
            else
            {
                // CSS Align 3 §6.1: stretch asks an orthogonal box with an automatic width to fill the line, which normal does not do.
                if (c.Kind != BoxKind.Replaced && replaced && !shrink && !isFloat && !forced && !parentIsFlex && !tableCell
                    && v.JustifySelf == AlignKind.Stretch && v.Width.IsAuto)
                {
                    replacedW = availContent;
                }

                ResolveBoxWidth(c, in v, replaced, replacedW, w, w, gutterInWidth ? ph + gutL + gutR : ph, gutterInWidth ? gutL + gutR : 0, shrink, rtl, mlAuto, mrAuto, mlv, mrv, ratioW, tMinW, tMaxW, out borderW, out ml, out mr, out contentW);
            }
        }

        if (forced && !isFloat)
        {
            // An absolutely positioned box whose size CSS2 §10.3.7 / §10.6.4 already solved.
            if (!replaced)
            {
                borderW = _absW;
                ml = _absMl;
                mr = _absMr;
                contentW = Math.Max(0, borderW - ph);
            }
        }

        if (gutL + gutR > 0 && !gutterInWidth)
        {
            contentW = Math.Max(0, contentW - gutL - gutR);
        }

        // HTML rendering: the align attribute, center and text-align: -webkit-* place a block-level child that has no auto margin, taking
        // the space its margin box leaves in the containing block.
        if (!shrink && !isFloat && !forced && !tableCell && !parentIsFlex && double.IsNaN(forceW) && f.Box >= 0
            && !v.MarginLeft.IsAuto && !v.MarginRight.IsAuto && v.JustifySelf is AlignKind.Auto or AlignKind.Normal or AlignKind.Stretch
            && _boxes.Make(f.Box).Values is { TextAlignBlocks: true } around && w - borderW - mlv - mrv is > 0 and var spare)
        {
            ml = mlv + (around.TextAlign == TextAlignKind.Center ? spare / 2 : around.TextAlign == TextAlignKind.Right ? spare : 0);
            mr = w - borderW - ml;
        }

        double x = 0, y = 0;
        bool pending = false;
        bool clearedPending = false;
        bool clearsFloats = false;
        double clearedEdge = double.NegativeInfinity;
        if (!isFloat)
        {
            // CSS2 §9.5.2: a box that clears floats. When its hypothetical position (with its top margin collapsed into the run of
            // adjoining margins) is above the bottom of the floats, or a float is adjoining it so that margin collapsing would pull the
            // float down with it, clearance is introduced: the margins before the box end there, and its border edge goes to the
            // bottom outer edge of the floats whatever its own margin is.
            bool clearing = false;
            double clearEdge = double.NegativeInfinity;
            if (clearK != ClearKind.None && !parentIsRoot && _bsp > 0)
            {
                bool certain = false;
                if (HasDeferred && DeferredClearedBy(clearK))
                {
                    certain = true;
                    clearsFloats = true;
                }
                else if (ClearEdge(in _bfcs[_bsp - 1], clearK) > double.NegativeInfinity)
                {
                    clearsFloats = true;
                    int j = SettledOf(pi);
                    certain = _frames[j].BfcTop + _frames[j].Cursor + CollapsedTopMargin(c, w, mt) < ClearEdge(in _bfcs[_bsp - 1], clearK);
                }

                if (certain)
                {
                    double before = ResolveStrut();
                    f = ref _frames[pi];
                    f.Cursor += before;
                    clearEdge = ClearEdge(in _bfcs[_bsp - 1], clearK);
                    clearing = true;
                }
            }

            bool separated = false;
            if (!clearing && bfc && HasDeferred && !FitsBesideDeferred(c, in v, replaced, w, ph, borderW, rtl) && CollapsedTopMargin(c, w, mt) >= _pos + _neg)
            {
                // A box that starts a formatting context and does not fit beside the floats that adjoin it is separated from them: a margin
                // above it that would pull them down does not; they are positioned first. A margin that pulls them up still counts. One that
                // fits beside them stays adjoining, so its margin moves the floats with it (CSS2 section 9.5.1 rule 4).
                separated = mt > 0;
                double before = ResolveStrut();
                f = ref _frames[pi];
                f.Cursor += before;
            }

            double strutBefore = separated ? _pos + _neg : 0;
            StrutAdd(mt, QuirkyStart(in v));
            pending = !bfc && bt == 0 && pt == 0;
            clearedPending = clearing && pending;
            clearedEdge = clearEdge;
            x = f.ContentLeft + ml - spanShift;
            if (!pending)
            {
                double off = ResolveStrut();
                f = ref _frames[pi];
                y = f.ContentTop + f.Cursor + off;
                if (clearing)
                {
                    y = Math.Max(f.ContentTop + f.Cursor, f.ContentTop + (clearEdge - f.BfcTop));
                }

                if (bfc && !parentIsRoot && _bsp > 0 && _floatCount > _bfcs[_bsp - 1].FloatBase)
                {
                    // A box separated from the floats this way takes its place beside or below them as if its top margin were not there: where
                    // the floats push it down, that position stands, as with clearance.
                    bool placed = false;
                    if (separated)
                    {
                        double top = y - off + strutBefore, freeY = top, freeX = x, freeW = borderW, freeMl = ml, freeMr = mr, freeContent = contentW;
                        AvoidFloats(pi, c, in v, replaced, replacedW, ph, pv, PercentBasisFor(in _frames[pi], in v), rtl, mlAuto, mrAuto, mlv, mrv, ref freeY, ref freeX, ref freeW, ref freeMl, ref freeMr, ref freeContent);
                        if (freeY > top)
                        {
                            (y, x, borderW, ml, mr, contentW, placed) = (freeY, freeX, freeW, freeMl, freeMr, freeContent, true);
                        }
                    }

                    if (!placed)
                    {
                        AvoidFloats(pi, c, in v, replaced, replacedW, ph, pv, PercentBasisFor(in f, in v), rtl, mlAuto, mrAuto, mlv, mrv, ref y, ref x, ref borderW, ref ml, ref mr, ref contentW);
                    }

                    f = ref _frames[pi];
                    // The width was solved again for the room beside the floats; the scrollbars take theirs out of it as before.
                    contentW = Math.Max(0, contentW - gutL - gutR);
                    if (replaced && (v.Width.Kind == LengthKind.Stretch || v.MinWidth.Kind == LengthKind.Stretch || v.MaxWidth.Kind == LengthKind.Stretch) && double.IsNaN(forceW) && !_gridReplacedForce)
                    {
                        replacedW = contentW;
                        ReplacedContentSize(c, in v, w, PercentBasisFor(in f, in v), ph, pv, contentW, out replacedW, out replacedH);
                    }
                }
            }
        }

        double specH, minH, maxH, ratioH = double.NaN, ownSpecH = double.NaN, quirkFill = double.NaN;
        bool ratioHeightDefinite = false;
        if (replaced)
        {
            specH = replacedH;
            minH = 0;
            maxH = double.PositiveInfinity;
        }
        else
        {
            // CSS Sizing 4 §4.2 (stretch-fit): a margin that adjoins the containing block's edge, the top one of a first child whose parent's
            // top margin is still collapsing and the bottom one of a last child with nothing below it, is treated as 0 for the size.
            double smt = mt, smb = mb;
            if (v.Height.Kind == LengthKind.Stretch || v.MinHeight.Kind == LengthKind.Stretch || v.MaxHeight.Kind == LengthKind.Stretch)
            {
                if (topAdjoinsParent && _frames[pi].Box >= 0)
                {
                    smt = 0;
                }

                if (_frames[pi].Box >= 0 && f.BottomEdge == 0 && IsLastInFlow(c))
                {
                    smb = 0;
                }
            }

            if (v.Height.Kind == LengthKind.Percent && !double.IsNaN(f.SpecH))
            {
                f.PercentChild = true;
            }

            ResolveHeights(in v, PercentBasisFor(in f, in v), pv, smt, smb, borderW, gutterInWidth ? contentW : contentW + gutL + gutR, out specH, out minH, out maxH, out ratioH, cell: tableCell, quirks: _quirks);
            if (c.Index == _contentBlockRoot)
            {
                // Sizing the root by its lines alone: the specified block size is not part of the content size.
                specH = double.NaN;
                ratioH = double.NaN;
            }
            if (forced && _absLimits)
            {
                minH = _absMinH;
                maxH = _absMaxH;
            }

            if (double.IsNaN(specH) && double.IsNaN(ratioH) && v.HasSizeContainment && c.Kind == BoxKind.Container)
            {
                // CSS Sizing 4 §6: an auto height under size containment is contain-intrinsic-height (0 for none), within min and max; a preferred
                // aspect ratio with a known width gives the height first (CSS Sizing 4 §5.1), so contain only keeps the children out of it.
                double ch = ContainIntrinsic(c, in v, width: false);
                if (double.IsNaN(ch) && v.Frame == FlowFrame.HorizontalTb)
                {
                    ch = ContainedGridExtent(c, columns: false);
                }

                // A horizontal scrollbar still takes its height on top of that empty content (CSS Overflow 3 §3); it is taken back off below.
                specH = Math.Max(minH, Math.Min(maxH, (double.IsNaN(ch) ? 0 : ch) + gutB));
                ratioH = double.NaN;
            }

            if (_quirks && QuirkFillsViewport(in f, c, in v))
            {
                // Quirks sections 3.6 and 3.7: the root and body boxes fill what holds them, less their margins. A formatting context
                // root takes that as a minimum height now; a block body does when it closes, where its collapsed margins are known.
                double fill = QuirkFillHeight(in f);
                // A column flex body is filled when it closes too: Chrome 156 does not justify its items in the height it is given.
                bool atClose = c.Index != 0 && (c.Context == FormattingContext.Block && !v.IsMulticol && v.AlignContent == AlignKind.Normal
                    || c.Context == FormattingContext.Flex && v.FlexDirection is FlexDirectionKind.Column or FlexDirectionKind.ColumnReverse);
                if (!atClose)
                {
                    double least = fill - mt - mb - pv;
                    if (least > minH)
                    {
                        minH = Math.Max(minH, Math.Min(least, maxH));
                    }
                }
                else
                {
                    quirkFill = fill;
                }
            }

            ownSpecH = specH;
            ratioHeightDefinite = !double.IsNaN(ratioH) && v.FlexGrow == 0;
            if (parentIsFlex && !double.IsNaN(forceH))
            {
                // A negative forced height asks for the content height: height, min-height and max-height are ignored (Flexbox §4.5 content size suggestion).
                if (forceH < 0)
                {
                    // The preferred aspect ratio still gives the content size of a box whose width is known (CSS Sizing 4 §5.1).
                    specH = double.NaN;
                    minH = 0;
                    maxH = double.PositiveInfinity;
                    if (!double.IsNaN(ratioH) && v.AspectRatio > 0)
                    {
                        // Flexbox §9.2 step 3 E: the base size ignores min and max main sizes, so the ratio's height is not held to min-height.
                        double cw0 = gutterInWidth ? contentW : contentW + gutL + gutR;
                        double raw = v.BoxSizing == BoxSizingKind.BorderBox && !v.AspectRatioAuto ? borderW / v.AspectRatio - pv : cw0 / v.AspectRatio;
                        ratioH = Math.Max(0, raw);
                    }
                }
                else
                {
                    specH = Math.Max(0, forceH - pv);
                    minH = 0;
                    maxH = double.PositiveInfinity;
                    ratioH = double.NaN;
                }
            }

            if (forced && !double.IsNaN(_absH))
            {
                specH = _absH;
                if (!(v.Height.Kind == LengthKind.Auto && _boxes.IsFlowRootBox(c.Index)))
                {
                    // An orthogonal root forced to the size its lines settled on still bounds what is inside it by its own limits
                    // (CSS Writing Modes 4 §7.3.1), so those stay in the frame.
                    minH = 0;
                    maxH = double.PositiveInfinity;
                }

                ratioH = double.NaN;
            }
        }

        if (gutB > 0 && !replaced)
        {
            // The horizontal scrollbar takes its height from the content box too, so a specified height is the border box's all the same.
            if (!double.IsNaN(specH))
            {
                specH = Math.Max(0, specH - gutB);
            }

            minH = Math.Max(0, minH - gutB);
            if (!double.IsPositiveInfinity(maxH))
            {
                maxH = Math.Max(0, maxH - gutB);
            }

            if (!double.IsNaN(ratioH))
            {
                ratioH = Math.Max(0, ratioH - gutB);
            }
        }

        RelativeOffset(in v, w, PercentBasisH(in f), rtl, out double relDx, out double relDy, borderW);
        // CSS2 §9.4.3: a relatively positioned inline box that a block split moves the block with the rest of its content.
        int cbInline = f.CbInlinePlus1;
        for (int io = _boxes.SplitOriginOf(c.Index); io >= 0 && (BoxKind)_boxes.Make(io).Kind == BoxKind.Inline; io = _boxes.ParentOf(io))
        {
            // CSS Position 3 section 2.1: the nearest positioned ancestor contains, and that can be an inline box a block split.
            if (cbInline == f.CbInlinePlus1 && _boxes.Make(io).Values.Position != PositionKind.Static)
            {
                cbInline = io + 1;
            }

            RelativeOffset(in _boxes.Make(io).Values, w, PercentBasisH(in f), rtl, out double idx, out double idy);
            relDx += idx;
            relDy += idy;
        }
        if (replaced)
        {
            double bh = replacedH + pv;
            if (v.Ext.BlockStepSize > 0 && v.Display.IsBlockLevel && !isFloat && !parentIsFlex && v.Position is not (PositionKind.Absolute or PositionKind.Fixed)
                && v.Ext.BlockStepInsert == 0 && BlockStepExtra(in v, bh, mt, mb, out double stepExtra, out double stepBefore))
            {
                // CSS Rhythm 1 section 2: the replaced box's outer height is rounded to the step; the extra goes into its margins.
                y += stepBefore;
                mb += stepExtra - stepBefore;
            }

            Fragment rf;
            if (island)
            {
                // A box positioned out of flow already has its (empty) fragment; the content lays out under it and moves up.
                Fragment under = preFragment >= 0 ? new Fragment(_out, preFragment) : FragmentAt(in f);
                rf = PlaceFlowRoot(c, under, in v, w, borderW, bh, replacedW, replacedH);
                if (preFragment >= 0 && !rf.IsNull)
                {
                    _out.MergeInto(rf, under);
                    rf = under;
                }

                f = ref _frames[pi];
                if (c.Index == 0 && v.OwnFrame == FlowFrame.VerticalRl)
                {
                    // CSS Writing Modes 4 §8.1: the root of a right-to-left block flow starts at the right edge of the initial containing block.
                    // The root's own right margin is its block-start margin there, so it keeps its distance from that edge (CSS Box 3 §4).
                    x = _icbW - borderW - MarginPx(v.MarginRight, w);
                }

                _out.SetBorderBox(rf, new Rect(x, y, borderW, bh));
            }
            else
            {
                rf = NewFragment(preFragment, in f, c, new Rect(x, y, borderW, bh));
            }

            double ovL0 = 0, ovT0 = 0, ovR0 = borderW, ovB0 = bh;
            if (island && !rf.IsNull)
            {
                // The content's overflow was found in its own frame; the parent counts it in the parent's.
                Rect own = _out.BorderBoxOf(rf.Index);
                // The border box is in the parent's frame; the overflow rect is turned from the root's own frame, whose axes swap with orthogonal flow.
                bool orth = (v.Frame == FlowFrame.HorizontalTb) != (v.OwnFrame == FlowFrame.HorizontalTb);
                Rect ov = FragmentTree.ConvertRect(rf.ScrollableOverflow, orth ? own.Height : own.Width, orth ? own.Width : own.Height, v.OwnFrame, v.Frame);
                _out.SetScrollableOverflow(rf, ov);
                if (v.OverflowX == OverflowKind.Visible && v.OverflowY == OverflowKind.Visible && !v.ContainsOverflow)
                {
                    ovL0 = Math.Min(0, ov.X);
                    ovT0 = Math.Min(0, ov.Y);
                    ovR0 = Math.Max(borderW, ov.Right);
                    ovB0 = Math.Max(bh, ov.Bottom);
                }
            }

            if (island && c.Context == FormattingContext.Table && v.BorderCollapse == BorderCollapseKind.Collapse)
            {
                // The collapsing table recorded its half outer borders in its own frame.
                _out.ConvertRootEdges(rf, v.OwnFrame, v.Frame);
            }
            else
            {
                _out.SetEdges(rf, new Insets(bt, br, bb, bl), new Insets(pt, pr, pb, pl));
            }

            // A flow root that only turns the block direction over keeps its first baseline (PlaceFlowRoot put it in the parent's terms); one
            // whose lines run across the parent's has none along the parent's block axis.
            if (!(island && (v.Frame == FlowFrame.HorizontalTb) == (v.OwnFrame == FlowFrame.HorizontalTb)))
            {
                _out.SetBaseline(rf, double.NaN);
            }

            if (isFloat)
            {
                FinishFloat(pi, rf.Index, borderW, bh, mt, mr, mb, ml, in v, relDx, relDy);
                return;
            }

            if (relDx != 0 || relDy != 0)
            {
                _out.SetBorderBox(rf, new Rect(x + relDx, y + relDy, borderW, bh));
            }

            double lOvL = ovL0, lOvT = ovT0, lOvR = ovR0, lOvB = ovB0;
            TransformOverflow(in v, borderW, bh, ref lOvL, ref lOvT, ref lOvR, ref lOvB);
            // A flex item whose blocks only stack the other way still has a baseline to share with its line (Flexbox 1 section 8.3).
            double shared = island && (_frames[pi].Flags & FrameFlags.Flex) != 0 ? _out.BaselineOf(rf.Index) : double.NaN;
            Attach(pi, x, y, borderW, bh, mb, QuirkyEnd(in v, false), shared, lOvL, lOvT, lOvR, lOvB, false, false, relDx, relDy);
            RecordTop(pi, rf, mt, mr, mb, ml);
            return;
        }

        f = ref _frames[pi];
        Fragment frag = NewFragment(preFragment, in f, c, new Rect(x, y, borderW, 0));
        _out.SetEdges(frag, new Insets(bt, br, bb, bl), new Insets(pt, pr, pb, pl));
        FrameFlags flags = FrameFlags.None;
        if (parentIsFlex && !double.IsNaN(forceH) && forceH >= 0 && !_fx[f.FlexIndex].Row && double.IsNaN(_fx[f.FlexIndex].SpecH) && (double.IsNaN(ownSpecH) || v.FlexGrow > 0) && !ratioHeightDefinite
            && !(v.FlexGrow == 0 && v.FlexShrink == 0 && !v.FlexBasisContent && v.FlexBasis.IsPx))
        {
            // Flexbox §9.8: a flexed main size is definite only when the container's main size is; an auto-height column's items stay indefinite for
            // percentages, except a fully inflexible item, whose main size is its definite flex basis.
            flags |= FrameFlags.PercentHeightIndefinite;
        }

        if (forced && !double.IsNaN(_absH) && v.Height.Kind == LengthKind.Auto && _boxes.IsFlowRootBox(c.Index)
            && !(!c.Parent.IsNull && c.Parent.Context is FormattingContext.Flex or FormattingContext.Grid))
        {
            // The block size an orthogonal root settled on from its content is not one its style gave it, so percentages of what is inside
            // it still resolve as they did while it was measured (CSS Writing Modes 4 §7.3.1).
            flags |= FrameFlags.PercentHeightIndefinite;
        }

        if (pending)
        {
            flags |= FrameFlags.TopPending;
        }

        if (bfc)
        {
            flags |= FrameFlags.Bfc;
        }

        if (isFloat)
        {
            flags |= FrameFlags.Float;
        }

        if (clearedPending)
        {
            flags |= FrameFlags.Cleared;
        }

        if (clearsFloats)
        {
            flags |= FrameFlags.ClearsFloats;
        }

        if (v.Direction == DirectionKind.Rtl)
        {
            flags |= FrameFlags.Rtl;
        }

        bool scrollC = v.IsScrollContainer && c.Index != _vpSource;
        if (scrollC)
        {
            flags |= FrameFlags.ScrollContainer;
        }

        // CSS Overflow 3 §3: each axis that is not visible clips, and a clipped box adds only its own border box to its parent's overflow.
        if (c.Index != _vpSource)
        {
            // Containment 2 §3.3: paint containment clips like overflow: clip, so what overflows is not scrollable overflow of the ancestors.
            if (v.OverflowX != OverflowKind.Visible || v.HasPaintContainment)
            {
                flags |= FrameFlags.ClipX;
            }

            if (v.OverflowY != OverflowKind.Visible || v.HasPaintContainment)
            {
                flags |= FrameFlags.ClipY;
            }
        }

        // The horizontal origin is known as soon as the box is opened; the vertical one only once its top margin is settled.
        double bfcLeft = 0, bfcTop = 0;
        if (!bfc)
        {
            bfcLeft = f.BfcLeft + (x - f.ContentLeft) + bl + pl + gutL;
            if (!pending)
            {
                bfcTop = f.BfcTop + (y - f.ContentTop) + bt + pt;
            }
        }

        int settled = pending ? SettledOf(pi) : 0;

        // A float lays out its content in a block formatting context of its own, away from the margin run of the flow it sits in.
        double savedPos = 0, savedNeg = 0, savedFirmPos = 0, savedFirmNeg = 0;
        bool savedClearedRun = false;
        if (isFloat)
        {
            savedClearedRun = _clearedRun;
            savedPos = _pos;
            savedNeg = _neg;
            savedFirmPos = _firmPos;
            savedFirmNeg = _firmNeg;
            StrutClear();
        }

        if (_probeBox == c.Index)
        {
            // The block size the box would have if its automatic block size were unbounded (CSS Overflow 4 section 5.2, max-lines: auto).
            _probeH = Math.Max(minH, Math.Min(double.IsNaN(specH) ? double.PositiveInfinity : specH, maxH));
        }

        // Percentage heights of children resolve against this box's height when it is specified (CSS2 §10.5).
        var nf = new Frame
        {
            Clamp = (clampBox || clampDiscard) && _probeBox != c.Index && clampLimit >= 0,
            ClampKeeps = clampBox && v.Ext.Continue == 3 && !clampFromFit,
            ClampLeft = clampLimit,
            ClampAuto = clampFromFit,
            ClampNotImmediate = clampNotImmediate,
            ClampAfterBox = clampNotImmediate ? _probeAfterBox : -1,
            BalanceLeft = clampKeep,
            Box = c.Index,
            Frag = frag.Index,
            WrapperHeight = parentIsFlex && !double.IsNaN(forceH) && forceH >= 0 && c.Context == FormattingContext.Table,
            NextChild = c.FirstChild.IsNull ? -1 : c.FirstChild.Index,
            Flags = flags,
            X = x,
            Y = y,
            W = borderW,
            ContentLeft = bl + pl + gutL,
            ContentTop = bt + pt,
            BottomEdge = bb + pb + gutB,
            GutL = gutL,
            GutR = gutR,
            GutB = gutB,
            ContentWidth = contentW,
            MarginTop = mt,
            MarginBottom = mb,
            MarginLeft = ml,
            MarginRight = mr,
            SpecH = specH,
            MinH = minH,
            MaxH = maxH,
            RatioH = ratioH,
            QuirkPass = _quirks && v.Height.Kind == LengthKind.Auto && (c.Context is FormattingContext.Block or FormattingContext.FlowRoot) && v.Position is not (PositionKind.Absolute or PositionKind.Fixed) && !KeepsPercentagesInside(in v),
            QuirkH = _quirks ? QuirkBasisBelow(in f, c, mt + mb + bt + bb + pt + pb) : double.NaN,
            QuirkFill = quirkFill,
            Cursor = 0,
            FirstBaseline = double.NaN,
            BfcLeft = bfcLeft,
            BfcTop = bfcTop,
            InflowEnd = double.NaN,
            InflowEndX = double.NegativeInfinity,
            InflowStartX = double.PositiveInfinity,
            InflowStartY = double.PositiveInfinity,
            OvL = scrollC ? bl + gutL : 0,
            OvT = scrollC ? bt : 0,
            // A contained box adds its end padding to the content's far edge as a scroller does (Containment 2 section 3.2), so the border box
            // must not seed that edge; it is put back after the padding is added.
            OvR = scrollC || v.HasLayoutOrPaintContainment ? double.NegativeInfinity : borderW,
            OvB = scrollC ? double.NegativeInfinity : 0,
            CbFrag = v.Position != PositionKind.Static || v.WillChangePosition || v.CreatesTransformContext || (v.CreatesFilterContainingBlock && (frag.Index != 0 || _aloneRun)) ? frag.Index : f.CbFrag,
            CbInlinePlus1 = v.Position != PositionKind.Static || v.WillChangePosition || v.CreatesTransformContext || v.CreatesFilterContainingBlock ? 0 : cbInline,
            TfFrag = v.CreatesTransformContext || (v.CreatesFilterContainingBlock && (frag.Index != 0 || _aloneRun)) ? frag.Index : f.TfFrag,
            RelDx = relDx,
            RelDy = relDy,
            Settled = settled,
            SavedPos = savedPos,
            SavedNeg = savedNeg,
            SavedClearedRun = savedClearedRun,
            SavedFirmPos = savedFirmPos,
            SavedFirmNeg = savedFirmNeg,
            ClearBfc = clearedEdge,
            TrimTop = MarginTrimApplies(c, in v) && ((v.Ext.MarginTrim & 1) != 0 || (trimmedStart && pending)),
            TrimmedStart = trimmedStart,
            TrimBottom = (MarginTrimApplies(c, in v) && (v.Ext.MarginTrim & 2) != 0) || (trimmedEnd && !bfc && bb + pb == 0 && double.IsNaN(specH)),
            TrimAll = trimAll,
            TrimLast = -1,
        };
        if (nf.TrimBottom && !nf.TrimAll)
        {
            nf.TrimLast = LastBoxWithContent(c);
        }

        if (v.IsMulticol && c.Context is FormattingContext.Block or FormattingContext.FlowRoot)
        {
            MulticolOpen(ref nf, in v, contentW);
            _mcOpen++;
        }

        double askW = w, askH = double.NaN;
        if (bfc)
        {
            askH = PercentBasisFor(in f, in v);
            if (_replaying)
            {
                TakeReplayedInputs(ref nf);
            }
        }

        PushFrame(in nf);
        int ni = _sp - 1;
        if (_shallowRoot >= 0 && bfc && c.Index != _shallowRoot && !c.Parent.IsNull && c.Parent.Index == _shallowRoot)
        {
            StandIn(ni, c, askW, askH);
            return;
        }

        if (nf.Clamp && nf.ClampLeft == 0 && c.ChildLayout != ChildLayout.Inline)
        {
            // The clamp point is the start of the container: all its content is visually suppressed.
            _frames[ni].NextChild = -1;
        }

        if (bfc)
        {
            PushBfc();
            NoteAsked(ni, c, askW, askH);
            if (MemoOpen(ni, c))
            {
                return;
            }
        }
        else
        {
            NoteNotAlone(c.Index);
        }

        EnterItem(c.Index);

        if (tableLevel is not null)
        {
            TableOpen(ni, c, tableLevel, w);
            return;
        }

        if (c.Context == FormattingContext.Flex)
        {
            FlexOpen(ni, c);
            return;
        }

        if (c.Context == FormattingContext.Grid && !replaced && GridOpen(ni, c))
        {
            return;
        }

        if (c.ChildLayout == ChildLayout.Inline && StartsWithInlineContent(c) && HasOnlyPhantomLines(c))
        {
            // CSS Inline 3 §2.2 (phantom line boxes): a line with no text, no atomic inline and no inline box whose margins, borders or
            // padding take up inline-axis room is treated as if it were not there, so the container is empty and its margins collapse through.
            // The inline boxes still exist, as boxes of no size at the start of the content box.
            ref Frame pf = ref _frames[ni];
            var parent = new Fragment(_out, pf.Frag);
            var empty = new Rect(pf.ContentLeft, pf.ContentTop, 0, 0);
            for (Box d = c.FirstChild; !d.IsNull; d = NextInSubtree(d, c))
            {
                if (d.Kind == BoxKind.Inline)
                {
                    // Inline boxes inside an absolutely positioned box are laid out with that box, not here.
                    Box up = d.Parent;
                    while (up.Index != c.Index && up.Kind == BoxKind.Inline)
                    {
                        up = up.Parent;
                    }

                    if (up.Index == c.Index)
                    {
                        _out.AddBox(parent, d, empty);
                    }
                }
            }

            _frames[ni].NextChild = -1;
            QueueInlineAbsolutes(ni);
            return;
        }

        bool leafTried = false;
        if (c.ChildLayout == ChildLayout.Inline && c.FirstChild.Kind == BoxKind.Marker && (c.FirstChild.Flags & BoxTraits.OutsideMarker) != 0)
        {
            // The block loop never visits the children of a container with inline content, so the marker is placed here.
            ResolveStrut(); // the item has a line, so its margins stop collapsing through it, and floats beside it are placed
            // An item whose layout is copied from the one before gets its marker with the rest: the record holds the marker's fragment.
            leafTried = true;
            if (MemoLeafOpen(ni, c))
            {
                return;
            }

            PlaceOutsideMarker(ni, c.FirstChild);
        }

        if (c.ChildLayout == ChildLayout.Inline)
        {
            // The container has line boxes, so it has content: its margins stop collapsing through it.
            ResolveStrut();
            if (!leafTried && MemoLeafOpen(ni, c))
            {
                return;
            }

            ref Frame t = ref _frames[ni];
            int floatsBefore = _floatCount + _defCount;
            var req = new InlineLayoutRequest(c, t.ContentWidth, t.ContentLeft, t.ContentTop, t.BfcLeft, t.BfcTop, _fonts, this);
            int clampFrame = ClampFrameOf(ni);
            if (clampFrame >= 0 && _frames[clampFrame].ClampKeeps && _frames[clampFrame].ClampDone)
            {
                req = req with { PastClampPoint = true };
            }
            else if (clampFrame >= 0 && !(_frames[clampFrame].ClampKeeps && _frames[clampFrame].ClampLeft <= 0))
            {
                req = req with { KeepsClampedLines = _frames[clampFrame].ClampKeeps, HasLineLimit = true, LineLimit = Math.Max(0, _frames[clampFrame].ClampLeft), InFlowFollows = _frames[clampFrame].ClampAuto ? !_frames[clampFrame].ClampNotImmediate : InFlowFollows(c, _frames[clampFrame].Box), ClampAtNextLine = _frames[clampFrame].ClampAuto, BalanceLines = _frames[clampFrame].BalanceLeft };
            }

            HardLineMemo? hardLines = HardLinesFor(ni, c, clampFrame, ref req);
            if (_bsp > 0 && _floatCount == _bfcs[_bsp - 1].FloatBase && _defCount == _bfcs[_bsp - 1].DefBase)
            {
                req = req with { NoFloats = true };
            }

            bool inProbe = _probeBox >= 0 && ProbeFrameOf(ni);
            if (inProbe)
            {
                // CSS Overflow 4 section 5.3: the clamp point is chosen with ordinary breaking first; later passes balance only the lines that are kept.
                _probeSawBalance |= c.Values.Ext.TextWrapStyle == 1;
                req = _probeKeep < 0 ? req with { NoBalance = true } : _probeKeep > 0 ? req with { BalanceLines = _probeKeep } : req with { NoBalance = true };
            }

            // CSS2 §10.5: the percentage height of an inline-block resolves against the height of the block container it sits in.
            double savedAtomicCb = _atomicCbHeight, savedAtomicStretch = _atomicStretchBasis;
            _atomicCbHeight = double.IsNaN(t.SpecH) && t.Box >= 0 && _boxes.Make(t.Box).IsAnonymous ? PercentBasisThroughAnonymous(in t) : t.SpecH;
            // CSS Sizing 4 section 4.2: a stretch block size looks through the anonymous block that wraps inline content to the block it belongs to.
            int stretchFrame = ni;
            while (stretchFrame > 0 && _frames[stretchFrame].Box >= 0 && _boxes.Make(_frames[stretchFrame].Box).IsAnonymous)
            {
                stretchFrame--;
            }

            _atomicStretchBasis = PercentBasisH(in _frames[stretchFrame]);
            InlineLayoutResult r;
            try
            {
                r = _inline.Layout(in req, _out, new Fragment(_out, t.Frag), _token);
            }
            finally
            {
                _atomicCbHeight = savedAtomicCb;
                _atomicStretchBasis = savedAtomicStretch;
            }

            t = ref _frames[ni];
            if (hardLines is not null)
            {
                hardLines.Gen = _gen;
                if (_floatCount + _defCount != floatsBefore)
                {
                    hardLines.Valid = false;
                }
            }

            if (t.MemoRec && _floatCount + _defCount != floatsBefore)
            {
                // Something in the lines floated out into the formatting context: the record would not describe it.
                t.MemoRec = false;
                _m[c.Index].Valid = false;
            }

            if (inProbe && _probeKeep > 0 && _probeKeep != int.MaxValue)
            {
                _probeKeep = Math.Max(0, _probeKeep - r.LineCount);
            }

            t.Cursor = r.Height;
            if (clampFrame >= 0)
            {
                _frames[clampFrame].ClampLeft -= r.LineCount;
                _frames[clampFrame].BalanceLeft = Math.Max(0, _frames[clampFrame].BalanceLeft - r.LineCount);
                if (r.ClampReached && _frames[clampFrame].ClampKeeps)
                {
                    _frames[clampFrame].ClampDone = true;
                    (t.Cut, t.CutCursor, t.Cursor, t.CutLast) = (true, r.Height, r.FullHeight, r.ClampLastFragment);
                }
                else if (r.ClampReached)
                {
                    ClampReached(clampFrame, ni);
                }
            }

            if (r.LineCount > 0)
            {
                t.Flags |= FrameFlags.HasContent;
                t.FirstBaseline = t.ContentTop + r.FirstBaseline;
            }

            t.NextChild = -1;
            t.Flags |= FrameFlags.AnyChild;
            if (!r.QueuedAbsolutes)
            {
                QueueInlineAbsolutes(ni);
            }

            if (r.HasOverflow)
            {
                t = ref _frames[ni];
                t.OvL = Math.Min(t.OvL, r.OverflowLeft);
                t.OvT = Math.Min(t.OvT, r.OverflowTop);
                t.OvR = Math.Max(t.OvR, r.OverflowRight);
                t.OvB = Math.Max(t.OvB, r.OverflowBottom);
            }
        }
    }

    // Whether the first thing in the container, absolutely positioned boxes aside, is an inline box or text.
    private static bool StartsWithInlineContent(Box c)
    {
        Box first = c.FirstChild;
        for (int i = 0; i < 256 && !first.IsNull && first.Values.Position is PositionKind.Absolute or PositionKind.Fixed; i++)
        {
            first = first.NextSibling;
        }

        return !first.IsNull && first.Kind is BoxKind.Inline or BoxKind.Text;
    }

    // True when everything inline in the container is a chain of empty inline boxes with no inline-axis margin, border or padding, beside
    // any absolutely positioned boxes.
    private static bool HasOnlyPhantomLines(Box c)
    {
        Box cur = c.FirstChild;
        int visited = 0;
        while (true)
        {
            // An absolutely positioned box takes no room on a line, so it leaves the line a phantom; a float does not. One inside an
            // inline box may have that box as its containing block, which only line layout can tell, so only a direct child counts here.
            bool positioned = (cur.Flags & BoxTraits.OutOfFlow) != 0;
            if (++visited > 256 || (positioned && (cur.Parent.Index != c.Index || cur.Values.Position is not (PositionKind.Absolute or PositionKind.Fixed))))
            {
                return false;
            }

            if (positioned)
            {
                // Its own content is laid out with it.
            }
            else if (cur.Kind == BoxKind.Text)
            {
                // White space that collapses away leaves no text on the line (CSS Text 3 §4.1.1 step 1).
                if (!IsCollapsibleSpace(cur))
                {
                    return false;
                }
            }
            else if (cur.Kind != BoxKind.Inline || (cur.Flags & BoxTraits.Wbr) != 0 || !ZeroInlineAxisEdges(in cur.Values))
            {
                return false;
            }

            Box child = cur.FirstChild;
            if (!child.IsNull && !positioned)
            {
                cur = child;
                continue;
            }

            while (cur.NextSibling.IsNull)
            {
                cur = cur.Parent;
                if (cur.Index == c.Index)
                {
                    return true;
                }
            }

            cur = cur.NextSibling;
        }
    }

    private static bool IsCollapsibleSpace(Box text)
    {
        if (text.Values.WhiteSpaceCollapse != WhiteSpaceCollapseKind.Collapse)
        {
            return false;
        }

        foreach (char ch in text.Text)
        {
            if (ch is not (' ' or '\t' or '\n' or '\r' or '\f'))
            {
                return false;
            }
        }

        return true;
    }

    // The next box in document order below <paramref name="root"/> after <paramref name="d"/>, or the null box at the end.
    private static Box NextInSubtree(Box d, Box root)
    {
        if (!d.FirstChild.IsNull)
        {
            return d.FirstChild;
        }

        while (d.NextSibling.IsNull)
        {
            d = d.Parent;
            if (d.IsNull || d.Index == root.Index)
            {
                return default;
            }
        }

        return d.NextSibling;
    }

    /// <summary>
    /// CSS Sizing 4 §5.1 and §5.2: what a preferred aspect ratio makes of the block-size properties for the inline axis of a
    /// non-replaced box with <c>width: auto</c>. <paramref name="ratioW"/> is the content width a definite specified height gives;
    /// <paramref name="tMin"/> and <paramref name="tMax"/> are the min-height and max-height transferred to widths. NaN or 0 and
    /// infinity mean nothing transfers.
    /// </summary>
    private static void RatioTransfer(in ComputedValues v, double basisH, double mt, double mb, double ph, double pv, out double ratioW, out double tMin, out double tMax)
    {
        ratioW = double.NaN;
        tMin = 0;
        tMax = double.PositiveInfinity;
        double ratio = v.AspectRatio;
        bool keywordWidth = v.Width.IsIntrinsicKeyword && v.Width.Kind != LengthKind.Stretch;
        if (ratio <= 0 || (v.Width.Kind is not (LengthKind.Auto or LengthKind.CalcSize) && !keywordWidth))
        {
            return;
        }

        ResolveHeights(in v, basisH, pv, mt, mb, 0, 0, out double specH, out double minH, out double maxH, out _);
        // CSS Sizing 4 §4.1: with `auto` the size calculations work with the content box dimensions always; a plain <ratio> uses the box-sizing box.
        bool box = v.BoxSizing == BoxSizingKind.BorderBox && !v.AspectRatioAuto;
        double ToW(double h) => box ? Math.Max(0, (h + pv) * ratio - ph) : h * ratio;
        if (!double.IsNaN(specH) && !keywordWidth)
        {
            ratioW = ToW(specH);
        }

        if (minH > 0)
        {
            tMin = ToW(minH);
        }

        if (!double.IsPositiveInfinity(maxH))
        {
            tMax = ToW(maxH);
        }
    }

    private static bool ZeroInlineAxisEdges(in ComputedValues v) =>
        v.MarginLeft.Kind == LengthKind.Px && v.MarginLeft.Value == 0 && v.MarginRight.Kind == LengthKind.Px && v.MarginRight.Value == 0
        && v.PaddingLeft.Kind == LengthKind.Px && v.PaddingLeft.Value == 0 && v.PaddingRight.Kind == LengthKind.Px && v.PaddingRight.Value == 0
        && v.BorderLeftWidth == 0 && v.BorderRightWidth == 0;

    /// <summary>
    /// CSS2 §10.3.3 (block-level, normal flow), §10.3.4 (replaced), §10.3.5 and §10.3.6 (floats, shrink-to-fit): the used border-box
    /// width and horizontal margins of a box. <paramref name="containing"/> is the containing block's width, the basis for
    /// percentages; <paramref name="fill"/> is the room an <c>auto</c> width fills, which is narrower than the containing block
    /// beside floats (CSS2 §9.5).
    /// </summary>
    private void ResolveBoxWidth(Box c, in ComputedValues v, bool replaced, double replacedWidth, double containing, double fill, double ph, double gut, bool shrink, bool rtl, bool mlAuto, bool mrAuto, double mlv, double mrv, double ratioW, double tMinW, double tMaxW, out double borderW, out double ml, out double mr, out double contentW)
    {
        if (replaced)
        {
            contentW = replacedWidth;
            SolveInline(fill, ph, contentW, mlAuto, mrAuto, mlv, mrv, rtl, shrink, out borderW, out ml, out mr);
            return;
        }

        // HTML §15.5 (the button element): an auto inline size is the fit-content size even for a block, whose auto margins still centre it.
        bool fitsContent = v.Control is Forms.ControlKind.Button or Forms.ControlKind.ButtonInput;
        double mlFixed = mlAuto ? 0 : mlv, mrFixed = mrAuto ? 0 : mrv;
        double availContent = Math.Max(0, fill - mlFixed - mrFixed - ph);
        double cw, minW, maxW;
        if (v.Width.Kind == LengthKind.CalcSize || v.MinWidth.Kind == LengthKind.CalcSize || v.MaxWidth.Kind == LengthKind.CalcSize)
        {
            // CSS Values 5: calc-size(auto, ...) works on the size auto gives this box: the ratio's width, the shrink-to-fit width or what is left;
            // for min-width, the automatic minimum (CSS Sizing 4 §5.2: a ratio box's min-content size, otherwise 0).
            double autoW;
            if (!double.IsNaN(ratioW))
            {
                autoW = ratioW;
            }
            else if (shrink || fitsContent || c.Context == FormattingContext.Table)
            {
                GetIntrinsic(c, out double imin, out double imax);
                autoW = Math.Min(imax, Math.Max(imin, availContent));
            }
            else
            {
                autoW = availContent;
            }

            double autoMin = 0;
            if (!double.IsNaN(ratioW) && !v.IsScrollContainer)
            {
                GetIntrinsic(c, out autoMin, out _);
            }

            _calcSizeAuto = autoW;
            cw = ResolveWidthLength(c, v.Width, containing, ph, v.BoxSizing, availContent, isMin: false, gutterInPadding: gut > 0);
            _calcSizeAuto = autoMin;
            minW = ResolveWidthLength(c, v.MinWidth, containing, ph, v.BoxSizing, availContent, isMin: true, gutterInPadding: gut > 0);
            _calcSizeAuto = double.NaN;
            maxW = ResolveWidthLength(c, v.MaxWidth, containing, ph, v.BoxSizing, availContent, isMin: false, gutterInPadding: gut > 0);
        }
        else
        {
            cw = ResolveWidthLength(c, v.Width, containing, ph, v.BoxSizing, availContent, isMin: false, gutterInPadding: gut > 0);
            minW = ResolveWidthLength(c, v.MinWidth, containing, ph, v.BoxSizing, availContent, isMin: true, gutterInPadding: gut > 0);
            maxW = ResolveWidthLength(c, v.MaxWidth, containing, ph, v.BoxSizing, availContent, isMin: false, gutterInPadding: gut > 0);
        }

        if (gut > 0 && v.BoxSizing != BoxSizingKind.BorderBox)
        {
            // CSS Overflow 3 §3: the scrollbar sits inside the content box, so a content-box min or max length already holds the gutter that
            // ph adds for a shrink-to-fit width.
            if (v.MinWidth.Kind == LengthKind.Px && !double.IsNaN(minW))
            {
                minW = Math.Max(0, minW - gut);
            }

            if (v.MaxWidth.Kind == LengthKind.Px && !double.IsNaN(maxW))
            {
                maxW = Math.Max(0, maxW - gut);
            }
        }

        if (v.MinWidth.Kind == LengthKind.MinContent && double.IsNaN(cw) && !double.IsNaN(ratioW) && v.Width.Kind == LengthKind.Auto)
        {
            // CSS Sizing 4 §5.1: the min-content inline size of a box with a preferred ratio and a definite block size is the size the
            // ratio gives, not its content's.
            minW = ratioW;
        }

        if (double.IsNaN(minW))
        {
            minW = 0;
        }

        if (double.IsNaN(maxW))
        {
            maxW = double.PositiveInfinity;
        }

        // CSS Sizing 4 §5.2: transferred minimum and maximum sizes yield to the explicit ones.
        double explicitMin = minW, explicitMax = maxW;
        minW = Math.Max(minW, Math.Min(tMinW, explicitMax));
        maxW = Math.Min(maxW, Math.Max(tMaxW, explicitMin));
        if (double.IsNaN(cw) && !double.IsNaN(ratioW) && v.Width.Kind is LengthKind.Auto && c.Context != FormattingContext.Table)
        {
            // CSS Sizing 4 §5.1: an auto inline size follows from a definite block size through the preferred aspect ratio.
            cw = ratioW;
            if (v.MinWidth.Kind == LengthKind.Auto && !v.IsScrollContainer)
            {
                // CSS Sizing 4 §5.2: the automatic minimum size of a box with a preferred ratio is its min-content size.
                GetIntrinsic(c, out double rmin, out _);
                cw = Math.Max(cw, rmin);
                // A maximum transferred through the ratio does not clamp that automatic minimum; an explicit max-width still does.
                maxW = Math.Min(explicitMax, Math.Max(maxW, rmin));
            }
        }
        else if (double.IsNaN(cw) && (shrink || fitsContent || c.Context == FormattingContext.Table) && v.Width.Kind is LengthKind.Auto)
        {
            // CSS2 §10.3.5: shrink-to-fit is min(max(preferred minimum, available), preferred). An auto-width table always does this (CSS2 §17.5.2.2).
            GetIntrinsic(c, out double imin, out double imax);
            if (c.Context == FormattingContext.Table && InsideTableCell(c))
            {
                // Its own width does follow its percentage columns, unlike what it contributes to the outer table.
                imax = Math.Max(imax, TableOwnMaxContent(c));
            }

            cw = Math.Min(imax, Math.Max(imin, availContent));
        }
        else if (!double.IsNaN(cw) && c.Context == FormattingContext.Table)
        {
            // A table is never narrower than its columns can be (CSS2 §17.5.2: the used width is the greater of the specified width and the minimum).
            GetIntrinsic(c, out double tmin, out _);
            cw = Math.Max(cw, tmin);
        }

        if (c.Context == FormattingContext.Table && !double.IsPositiveInfinity(maxW))
        {
            // A maximum width does not shrink a table below its columns' minimum either (CSS Tables 3 §3.4, table width).
            GetIntrinsic(c, out double tmin2, out _);
            maxW = Math.Max(maxW, tmin2);
        }

        SolveInline(fill, ph, cw, mlAuto, mrAuto, mlv, mrv, rtl, shrink, out borderW, out ml, out mr);
        if (borderW - ph > maxW)
        {
            SolveInline(fill, ph, maxW, mlAuto, mrAuto, mlv, mrv, rtl, shrink, out borderW, out ml, out mr);
        }

        if (borderW - ph < minW)
        {
            SolveInline(fill, ph, minW, mlAuto, mrAuto, mlv, mrv, rtl, shrink, out borderW, out ml, out mr);
        }

        contentW = Math.Max(0, borderW - ph);
    }

    /// <summary>
    /// CSS2 §9.5: the border box of a block-level replaced box or of a box that establishes a block formatting context must not
    /// overlap the margin box of a float in the same block formatting context. The box goes beside the floats when it fits there
    /// (an <c>auto</c> width shrinks to the room between them; a table's not below its min-content width) and otherwise moves down to
    /// the next float edge. The room is measured at the box's top edge.
    /// </summary>
    private void AvoidFloats(int pi, Box c, in ComputedValues v, bool replaced, double replacedWidth, double ph, double pv, double basisH, bool rtl, bool mlAuto, bool mrAuto, double mlv, double mrv, ref double y, ref double x, ref double borderW, ref double ml, ref double mr, ref double contentW)
    {
        ref Frame fr = ref _frames[pi];
        double containing = fr.ContentWidth;
        double cbL = fr.BfcLeft, cbR = cbL + containing;
        double mlFixed = mlAuto ? 0 : mlv, mrFixed = mrAuto ? 0 : mrv;
        double bandLeft = cbL;
        // CSS2 §9.5: the border box may not overlap a float anywhere along its height, so a definite height widens the band that is checked.
        double bandH = 0;
        if (v.Height.Kind == LengthKind.Px && v.Height.Value > 0)
        {
            bandH = v.Height.Value + (v.BoxSizing == BoxSizingKind.BorderBox ? 0 : v.BorderTopWidth + v.BorderBottomWidth + BlockPad(v.PaddingTop, containing) + BlockPad(v.PaddingBottom, containing));
        }

        // CSS2 section 9.5: the border box may not overlap a float anywhere along its height, also when the height comes from the content. It is
        // learned by laying the box out once at the width it would get, and only when a float sits lower than the box's top, so only then
        // can the height change where the box fits.
        bool measureHeight = !replaced && v.Height.Kind == LengthKind.Auto && c.Kind == BoxKind.Container && bandH == 0 && v.AspectRatio <= 0;
        double measuredWidth = double.NaN;
        int limit = _floatCount + 6;
        for (int guard = 0; guard < limit; guard++)
        {
            ref BfcState s = ref _bfcs[_bsp - 1];
            double by = fr.BfcTop + (y - fr.ContentTop);
            BandAll(ref s, by, bandH, cbL, cbR, out bandLeft, out double bandRight, out double next);
            bool intrudes = bandLeft != cbL || bandRight != cbR;
            double fill = intrudes ? Math.Max(0, bandRight - bandLeft) : containing;
            // CSS2 §9.5: only the border box of a box that establishes a block formatting context must stay clear of a float's margin
            // box; its own margin may overlap the float, so just the part of a margin reaching beyond the float counts.
            double mlE = mlv, mrE = mrv;
            if (bandLeft > cbL && !mlAuto)
            {
                mlE = Math.Max(0, mlv - (bandLeft - cbL));
            }

            if (bandRight < cbR && !mrAuto)
            {
                mrE = Math.Max(0, mrv - (cbR - bandRight));
            }

            mlFixed = mlAuto ? 0 : mlE;
            mrFixed = mrAuto ? 0 : mrE;
            if (replaced && (v.Width.Kind == LengthKind.Stretch || v.MinWidth.Kind == LengthKind.Stretch || v.MaxWidth.Kind == LengthKind.Stretch))
            {
                // CSS Sizing 4 §4: a stretched replaced box fills the room beside the floats, and a stretch minimum or maximum is that room too.
                double room = Math.Max(0, fill - mlFixed - mrFixed - ph);
                if (v.Width.Kind == LengthKind.Stretch)
                {
                    replacedWidth = room;
                }
                else
                {
                    ReplacedContentSize(c, in v, containing, basisH, ph, pv, room, out replacedWidth, out _);
                }
            }

            ResolveBoxWidth(c, in v, replaced, replacedWidth, containing, fill, ph, 0, false, rtl, mlAuto, mrAuto, mlE, mrE, double.NaN, 0, double.PositiveInfinity, out borderW, out ml, out mr, out contentW);
            if (!intrudes || s.Capped)
            {
                break;
            }

            bool fits;
            if (replaced || v.Width.Kind != LengthKind.Auto)
            {
                // CSS2 §10.3.3: when the width is over-constrained the margin at the end of the line is dropped, so it does not count.
                fits = borderW + (rtl ? mrFixed + Math.Min(0, mlFixed) : mlFixed + Math.Min(0, mrFixed)) <= fill + FitEpsilon;
            }
            else if (c.Context == FormattingContext.Table)
            {
                GetIntrinsic(c, out double imin, out _);
                // A table is never narrower than its cells need, so a room that is too small shows as a table wider than it.
                fits = fill > 0 && contentW + FitEpsilon >= imin && borderW + Math.Max(0, mlFixed) <= fill + FitEpsilon;
            }
            else
            {
                // An auto width takes whatever room there is, however wide the content, which then overflows; only a minimum width, or
                // borders, padding and the start margin wider than the room, move the box down (CSS2 §9.5 leaves this to the user agent).
                fits = fill > 0 && borderW + (rtl ? mrFixed + Math.Min(0, mlFixed) : mlFixed + Math.Min(0, mrFixed)) <= fill + FitEpsilon;
            }

            if (fits && !replaced && v.AspectRatio > 0 && v.Width.Kind == LengthKind.Auto && v.Height.Kind == LengthKind.Auto && !double.IsPositiveInfinity(next))
            {
                // A box whose height follows from its width through an aspect ratio must also fit the room beside the floats vertically,
                // as Chrome places it; otherwise it goes on down to where the floats end (CSS2 §9.5: it may not overlap them).
                double pvr = v.BorderTopWidth + v.BorderBottomWidth + BlockPad(v.PaddingTop, containing) + BlockPad(v.PaddingBottom, containing);
                bool boxRatio = v.BoxSizing == BoxSizingKind.BorderBox && !v.AspectRatioAuto;
                double hr = boxRatio ? borderW / v.AspectRatio : contentW / v.AspectRatio + pvr;
                fits = hr <= next - by + FitEpsilon;
            }

            if (bandRight < bandLeft)
            {
                // Floats from both sides cross somewhere along the box's height: there is no room at all, not even for a box of no width.
                fits = false;
            }

            if (fits && measureHeight && measuredWidth != borderW && _floatCount > s.FloatBase && _floats[_floatCount - 1].Top > by)
            {
                measuredWidth = borderW;
                double trial = TrialBorderHeight(pi, c, containing, borderW, ml, mr);
                fr = ref _frames[pi];
                if (trial > 0)
                {
                    bandH = trial;
                    continue;
                }
            }

            if (fits || double.IsPositiveInfinity(next))
            {
                break;
            }

            y += next - by;
        }

        // CSS2 section 9.5: only the border box keeps off a float's margin box, so a left margin may lie under a float on the start side; the border
        // box starts at the float's edge or at the margin's own end, whichever is further.
        // A table wrapper box (CSS2 section 17.4) and a box whose start margin is auto (centred in the room left, section 10.3.3) keep their whole
        // margin box clear of the floats, so their margin is laid out inside the room beside them.
        bool marginBoxClear = mlAuto || c.Context == FormattingContext.Table;
        x = fr.ContentLeft + (!rtl && bandLeft > cbL && !marginBoxClear ? Math.Max(bandLeft - cbL, mlv) : (bandLeft - cbL) + ml);
    }

    // The border-box height a box that starts a formatting context gets at the given width, from a layout that is thrown away again.
    private double TrialBorderHeight(int pi, Box c, double containing, double borderW, double ml, double mr)
    {
        Fragment parent = FragmentAt(in _frames[pi]);
        FragmentMark mark = parent.IsNull ? _out.MarkRoot() : _out.Mark(parent);
        int savedAbs = _absCount;
        double savedAbsW = _absW, savedAbsH = _absH, savedAbsMl = _absMl, savedAbsMr = _absMr;
        Fragment savedParent = _rootParent, savedLast = _lastFragment;
        Insets savedMargins = _lastMargins;
        _shrinkNext = false;
        _absForce = true;
        _absW = borderW;
        _absMl = ml;
        _absMr = mr;
        _absH = double.NaN;
        Fragment f = RunIndependent(c, parent, containing, double.NaN, out _);
        _absForce = false;
        double h = f.IsNull ? 0 : _out.BorderBoxOf(f.Index).Height;
        _out.Truncate(mark);
        MemoTruncate(mark.Count);
        _frag.DropPlansFrom(mark.Count);
        _absCount = savedAbs;
        _absW = savedAbsW;
        _absH = savedAbsH;
        _absMl = savedAbsMl;
        _absMr = savedAbsMr;
        _rootParent = savedParent;
        _lastFragment = savedLast;
        _lastMargins = savedMargins;
        return h;
    }

    // Whether a box that starts a formatting context has room beside the floats still waiting for their position, taken side by side on one row.
    private bool FitsBesideDeferred(Box c, in ComputedValues v, bool replaced, double containing, double ph, double borderW, bool rtl)
    {
        double used = 0;
        for (int i = _bfcs[_bsp - 1].DefBase; i < _defCount; i++)
        {
            used += _deferred[i].Bw + _deferred[i].Ml + _deferred[i].Mr;
        }

        // The margins as written: an over-constrained width stretches the end margin (CSS2 section 10.3.3), which does not count against the room.
        double mlw = v.MarginLeft.IsAuto ? 0 : MarginPx(v.MarginLeft, containing), mrw = v.MarginRight.IsAuto ? 0 : MarginPx(v.MarginRight, containing);
        double margins = rtl ? mrw + Math.Min(0, mlw) : mlw + Math.Min(0, mrw);
        double room = containing - used;
        if (!replaced && v.Width.Kind == LengthKind.Auto)
        {
            GetIntrinsic(c, out double imin, out _);
            return imin + ph + (rtl ? mrw + mlw : mlw + mrw) <= room + FitEpsilon;
        }

        return borderW + margins <= room + FitEpsilon;
    }

    private int SettledOf(int i) => (_frames[i].Flags & FrameFlags.TopPending) != 0 ? _frames[i].Settled : i;

    /// <summary>
    /// The sum of the run of adjoining margins if the top margin of <paramref name="c"/> joined it, together with the top margins
    /// of the chain of first children that adjoin it (CSS2 §8.3.1: no top border or padding, no formatting context). The chain
    /// is followed at most <see cref="MaxMarginChain"/> boxes deep.
    /// </summary>
    private double CollapsedTopMargin(Box c, double basis, double margin)
    {
        double p = _pos, n = _neg;
        bool atStart = _quirks && AtQuirkyStart();
        for (int depth = 0; ; depth++)
        {
            ref readonly ComputedValues v = ref c.Values;
            if (atStart && QuirkyStart(in v))
            {
                margin = 0;
            }

            if (margin > p)
            {
                p = margin;
            }
            else if (margin < n)
            {
                n = margin;
            }

            if (depth >= MaxMarginChain || c.ChildLayout != ChildLayout.Block || EstablishesBfc(c, in v, false) || v.BorderTopWidth != 0 || BlockPad(v.PaddingTop, basis) != 0)
            {
                break;
            }

            Box k = c.FirstChild;
            while (!k.IsNull && (k.Kind != BoxKind.Container && k.Kind != BoxKind.Replaced || (k.Flags & (BoxTraits.OutOfFlow | BoxTraits.OutsideMarker)) != 0))
            {
                k = k.NextSibling;
            }

            if (k.IsNull || k.Kind != BoxKind.Container || EstablishesBfc(k, in k.Values, false))
            {
                break;
            }

            c = k;
            margin = BlockMargin(k.Values.MarginTop, basis);
        }

        return p + n;
    }

    private const int MaxMarginChain = 64;

    /// <summary>The height children's percentages resolve against (CSS2 §10.5): the specified height, or NaN when the box's height is indefinite.</summary>
    private static bool IsLastInFlow(Box c)
    {
        for (Box n = c.NextSibling; !n.IsNull; n = n.NextSibling)
        {
            if ((n.Flags & BoxTraits.OutOfFlow) == 0)
            {
                return false;
            }
        }

        return true;
    }

    // CSS Sizing 4 00a75.1: a block size that follows from a preferred aspect ratio and a definite inline size is definite for percentages.
    private double FlowCap(int pi, in Frame f)
    {
        // CSS Writing Modes 4 §7.3.1: the containing block's inner max size, floored by its inner min size.
        double cap = double.IsPositiveInfinity(f.MaxH) ? double.NaN : Math.Max(f.MaxH, f.MinH);
        double anc = AncestorScrollportHeight(pi);
        return double.IsNaN(cap) ? anc : double.IsNaN(anc) ? cap : Math.Min(cap, anc);
    }

    private bool _quirks;

    /// <summary>
    /// The height percentages of the children of <paramref name="c"/> resolve against under the quirk: what its parent offers, less
    /// the margins, borders and padding of the root and body elements it passes through (the viewport height those leave).
    /// </summary>
    private double QuirkBasisBelow(in Frame parent, Box c, double verticalEdges)
    {
        double basis = parent.QuirkPass ? parent.QuirkH : (parent.Box >= 0 && _boxes.Make(parent.Box).Context == FormattingContext.TableCell ? double.NaN : PercentBasisH(in parent));
        if (double.IsNaN(basis) || c.Values.Height.Kind != LengthKind.Auto)
        {
            return basis;
        }

        bool rootOrBody = c.Index == 0 || (c.Parent.Index == 0 && !c.Node.IsNull && c.Node.TagName.Equals("body", StringComparison.OrdinalIgnoreCase));
        if (!rootOrBody)
        {
            return basis;
        }

        // The body's own minimum height counts where it is the greater (measured from Chrome 156).
        Length least = c.Values.MinHeight;
        return Math.Max(c.Index != 0 && least.Kind == LengthKind.Px ? least.Value : 0, Math.Max(0, basis - verticalEdges));
    }

    /// <summary>
    /// Quirks §3.5, the percentage height calculation: in quirks mode a percentage height on an in-flow box resolves against the nearest
    /// ancestor block container whose height is not <c>auto</c> (or that is positioned absolutely or is not a block container), the
    /// initial containing block at the top, skipping the auto-height ones in between.
    /// </summary>
    private double PercentBasisFor(in Frame f, in ComputedValues childValues) =>
        _quirks && f.QuirkPass && childValues.Height.Kind is LengthKind.Percent or LengthKind.Stretch && (childValues.Position is PositionKind.Static or PositionKind.Relative or PositionKind.Sticky)
            ? f.QuirkH
            : PercentBasisThroughAnonymous(in f);

    // CSS2 §10.5 leaves anonymous block boxes out of the percentage chain in practice: the box around inline-level siblings of a block child
    // passes its parent's definite height on, so `height: stretch` or a percentage resolves as if the wrapper were not there.
    private double PercentBasisThroughAnonymous(in Frame f)
    {
        double basis = PercentBasisH(in f);
        if (!double.IsNaN(basis) || f.Box < 0 || !_boxes.Make(f.Box).IsAnonymous)
        {
            return basis;
        }

        for (int i = _sp - 1; i > 0; i--)
        {
            if (_frames[i].Box != f.Box)
            {
                continue;
            }

            ref Frame up = ref _frames[i - 1];
            return up.Box >= 0 && _boxes.Make(up.Box).IsAnonymous ? PercentBasisThroughAnonymous(in up) : PercentBasisH(in up);
        }

        return basis;
    }

    /// <summary>The height children's percentages resolve against (CSS2 §10.5): the specified height, or the one a preferred aspect ratio gives (CSS Sizing 4 §5.1), or NaN when the box's height is indefinite.</summary>
    private static double PercentBasisH(in Frame f) => (f.Flags & FrameFlags.PercentHeightIndefinite) != 0 ? double.NaN : double.IsNaN(f.SpecH) ? f.RatioH : f.SpecH;

    // Grid 2 §6.2: a percentage on a grid item resolves against its grid area, which is unknown (cyclic) while the rows are being
    // sized, not against the grid container's own height.
    private double GridAreaBasis(Box item) => item.Index < _gridRowLength.Length ? _gridRowLength[item.Index] : double.NaN;
}
