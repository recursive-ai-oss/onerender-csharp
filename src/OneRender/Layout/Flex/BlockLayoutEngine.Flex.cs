using OneRender.Style;
using OneRender.Tree;

namespace OneRender.Layout;

// Flex layout (CSS Flexible Box Layout 1). A flex container is a frame on the same explicit stack as block boxes: its items are
// opened one at a time at the sizes the flex algorithm chose, so nesting depth never reaches the call stack. See docs/architecture.md.
public sealed partial class BlockLayoutEngine
{
    private const byte ModeIdle = 0;
    private const byte ModeTrial = 1;
    private const byte ModeFinal = 2;

    private const int PhaseInit = 0;
    private const int PhaseBase = 1;
    private const int PhaseCross = 2;
    private const int PhaseFinal = 3;
    private const int PhaseClose = 4;
    private const int PhaseTrialBaseline = 5;

    // Item flags.
    private const int FrozenFlag = 1;
    private const int MinViolationFlag = 2;
    private const int StretchFlag = 4;
    private const int BaselineFlag = 8;
    private const int LastBaselineFlag = 16;
    private const int NeedBaseTrial = 32;
    private const int BasisCalcFlag = 4096;
    private const int NeedMinTrial = 64;
    private const int NeedCrossTrial = 128;
    private const int ScrollFlag = 256;
    private const int ReplacedFlag = 512;
    private const int CollapsedFlag = 8192;
    private const int TableMinFlag = 16384;
    private const int TableCapFlag = 32768;
    private const int MinKeywordFlag = 65536;
    private const int BaselineEndFlag = 131072;     // the item's baseline-sharing group sits at the end of its line, not the start
    private const int CrossStretchFlag = 524288;      // a stretch cross size, resolved against the line
    private const int MeasureBaselineFlag = 262144; // a column item whose own lines give its baseline in the cross axis

    private const int MaxResolveRounds = 256;
    private const long FlexBudgetBase = 1_000_000;
    private const long FlexBudgetPerBox = 64;

    /// <summary>One flex container being laid out.</summary>
    private struct FlexFrame
    {
        public int FrameIdx;
        public int BoxIdx;
        public int Phase;
        public int ItemStart;
        public int ItemCount;
        public int LineStart;
        public int LineCount;
        public int Cursor;
        public int CurItem;
        public int AbsStart;
        public int AbsCount;
        public byte Mode;
        public bool Pending;
        public bool Trial;
        public bool Row;
        public bool MainRev;
        public bool CrossRev;
        public bool DirRev;
        public bool Wrap;
        public bool WrapRev;
        public bool Balance;

        // What the equal shares of free space left unshared once cut to the layout grid; the lines of a reversed cross axis keep it at the
        // far end, where a line of floats would leave it.
        public double LineSlack;

        // Flexbox §9.4 step 11: some item has visibility: collapse; the algorithm runs a second round without it (Round2) once the first has
        // measured the struts, with the container's own sizes as the style gave them restored.
        public bool Collapsing;
        public bool Round2;
        public bool Restart;
        public double MainSize0;
        public double CrossSize0;
        public int MinLines;
        public bool Rtl;

        // CSS Box 4 section 3.3 (margin-trim): which margins of the items at the container's edges are discarded, in flow coordinates:
        // the main-start margin of the first item of each line, the main-end margin of the last, the cross-start margins of the items of the
        // first line and the cross-end margins of those of the last line.
        public bool TrimMS;
        public bool TrimME;
        public bool TrimCS;
        public bool TrimCE;

        // Size the next item is opened at: border-box width and height; NaN leaves the style in charge, a negative height means content height.
        public double ForceW;
        public double ForceH;

        public double CW;
        public double SpecH;
        public double RatioCross; // the content height the preferred aspect ratio gives an auto-height container, else NaN
        public double PctH;
        public double MinH;
        public double MaxH;
        public double MainSize;
        public double CrossSize;
        public double MinCross;
        public double MaxCross;
        public double MainGap;
        public double CrossGap;
        public double AvailMain;
        public double Baseline;
        public FragmentMark Mark;
        public int AbsMark;
    }

    /// <summary>One flex item. Margins and sizes are in flow coordinates: "main" and "cross" run from the start edge of the axis.</summary>
    private struct FlexItem
    {
        public int Box;
        public int Order;
        public int Flags;
        public byte AutoMask;
        public AlignKind Align;
        public AlignOverflowKind AlignOv;
        public double MS, ME, CS, CE;

        // The margins as the style gave them, before margin-trim discarded any (see FlexResolve).
        public double OMS, OME, OCS, OCE;
        public double PBMain, PBCross;
        public double Grow, Shrink;
        public double MainSpec;
        public double RatioMaxMain; // the main size the ratio gives the maximum cross size, +infinity without
        public double RatioMain; // the main size a preferred aspect ratio and a definite cross size give, NaN without
        public double Base;
        public double Hypo;
        public double MinM, MaxM;
        public double MinExplicit;
        public double TableDef;
        public double TrialCaps;
        public double Target;
        public double CrossStyle;
        public double MinC, MaxC;

        // The part of PBMain that is a scrollbar's: the reference browser counts it in the content box the item shrinks by.
        public double MainGutter;
        public double HypoCross;
        public double Cross;
        public double TrialH;
        public double TrialBase;
        public double TrialBaseLast;
        public double FinalBase;
        public double FinalLastBase;
        public double PosMain, PosCross;
        public double X, Y;
        public double FinalW, FinalH;
        public double BaseAbove, BaseBelow;
        public double CrossBase; // a column item's measured baseline, from the low edge of the cross axis (NaN when it has none)
        public double Strut;
    }

    private struct FlexLine
    {
        public int First;
        public int Count;
        public double Cross;
        public double CrossPos;
        public double MaxAbove;
        public double MaxBelow;
        public double MaxAboveLast;
        public double MaxBelowLast;
        public double MainUsed;
    }

    private struct FlexMemo
    {
        public int Gen;
        public int Box;
        public double W, H, CW, CH;

        // Further inputs of a measurement made for a grid item (0 and NaN for a flex item's, which never has them).
        public double X, Y;
        public double ResH, ResBase;

        // The question this is the answer to (AskRec.Id), 0 when it was measured without one being noted.
        public long Ask;
    }

    private FlexFrame[] _fx = new FlexFrame[8];
    private int _fxCount;
    private FlexItem[] _items = new FlexItem[64];
    private FlexItem[] _itemScratch = [];
    private int _itemTop;
    private FlexLine[] _lines = new FlexLine[16];
    private int _lineTop;
    private int _trialNesting;
    // Set while opening a flex container measured for the last baseline it gives an item: it places its items although it is only
    // measured, as the baseline is read from where the items are.
    private bool _measureWithItems;
    private long _flexWork;

    /// <summary>The number of item measurements the last layout ran (memoized repeats are not counted); lets tests show the cost of nesting.</summary>
    internal long FlexMeasurements => _flexWork;

    /// <summary>How many measurements kept from earlier layouts were made again because their question was not on record (QuestionNoted), in all layouts; a diagnostic for tests.</summary>
    internal int MeasuredAgain { get; private set; }

    private long _flexBudget;
    private bool _budgetReported;
    private FlexMemo[] _memo = new FlexMemo[16];
    private int _memoGen;
    private int _memoBase;
    private int[] _memoKill = [];
    private FlexMemo[] _memoSpare = [];
    private int _memoUsed;
    private bool _keepMeasures;
    private bool _passRepeated;

    // Off only for the test that compares the two.
    internal static bool KeepMeasuresAcrossPasses { get => !t_keepMeasuresAcrossPassesOff; set => t_keepMeasuresAcrossPassesOff = !value; }

    [System.ThreadStatic]
    private static bool t_keepMeasuresAcrossPassesOff;

    private bool[] _pctBlock = [];
    private int[] _pctOrder = [];
    private bool _pctReady;
    private int[] _absBoxes = new int[16];
    private int _absTop;

    private void PrepareFlex(int boxCount, bool again = false)
    {
        _fxCount = 0;
        _itemTop = 0;
        _lineTop = 0;
        _absTop = 0;
        _trialNesting = 0;
        _flexWork = 0;
        _flexBudget = FlexBudgetBase + FlexBudgetPerBox * boxCount;
        _budgetReported = false;
        // Measurements are kept between layouts for boxes whose subtree did not change (see FlexMemoLive); anything else starts over.
        if (!again && ++_memoGen == int.MaxValue)
        {
            Array.Clear(_memo);
            Array.Clear(_memoKill);
            _memoGen = 2;
            _memoBase = 1;
            _memoUsed = 0;
        }

        if (!_reuse && !_keepMeasures)
        {
            _memoBase = _memoGen;
        }
        else
        {
            // A box changed in this layout takes its earlier measurements with it for good: once it is clean again they must not come back.
            GrowMemoKill(boxCount);
            for (int i = 0; i < _boxes.DirtyCount; i++)
            {
                if (!_aloneRun || IsAtOrBelow(_boxes, _boxes.DirtyAt(i), _aloneRoot))
                {
                    _memoKill[_boxes.DirtyAt(i)] = _memoGen - 1;
                }
            }
        }

        _pctReady = false;
    }

    /// <summary>Turns the frame just pushed for a flex container into a flex frame; <see cref="FlexStep"/> drives it from then on.</summary>
    private void FlexOpen(int frameIdx, Box c)
    {
        if (_fxCount == _fx.Length)
        {
            Array.Resize(ref _fx, _fx.Length * 2);
        }

        int fi = _fxCount++;
        ref Frame fr = ref _frames[frameIdx];
        fr.Flags |= FrameFlags.Flex;
        fr.FlexIndex = fi;
        fr.NextChild = -1;
        _fx[fi] = new FlexFrame
        {
            FrameIdx = frameIdx,
            BoxIdx = c.Index,
            Phase = PhaseInit,
            ForceW = double.NaN,
            ForceH = double.NaN,
            Trial = _trialNesting > 0 && !_measureWithItems,
            Baseline = double.NaN,
        };
        _measureWithItems = false;
    }

    private void FlexStep(int top)
    {
        int fi = _frames[top].FlexIndex;
        while (true)
        {
            switch (_fx[fi].Phase)
            {
                case PhaseInit:
                    FlexInit(fi);
                    continue;
                case PhaseBase:
                    if (!FlexRunTrials(top, fi, baseKind: true))
                    {
                        return;
                    }

                    FlexResolve(fi);
                    _fx[fi].Phase = PhaseCross;
                    _fx[fi].Cursor = 0;
                    continue;
                case PhaseCross:
                    if (!FlexRunTrials(top, fi, baseKind: false))
                    {
                        return;
                    }

                    FlexCrossAndPlace(fi);
                    if (_fx[fi].Restart)
                    {
                        _fx[fi].Restart = false;
                        _fx[fi].Phase = PhaseBase;
                        _fx[fi].Cursor = 0;
                        continue;
                    }

                    _fx[fi].Phase = _fx[fi].Trial ? PhaseTrialBaseline : PhaseFinal;
                    _fx[fi].Cursor = 0;
                    continue;
                case PhaseTrialBaseline:
                    if (!FlexRunBaselineTrial(top, fi))
                    {
                        return;
                    }

                    _fx[fi].Phase = PhaseClose;
                    continue;
                case PhaseFinal:
                    if (!FlexRunFinals(top, fi))
                    {
                        return;
                    }

                    _fx[fi].Phase = PhaseClose;
                    continue;
                default:
                    FlexClose(top, fi);
                    return;
            }
        }
    }

    /// <summary>
    /// Runs the item layouts of one phase that need a layout: the content height of column items (flex base size and automatic minimum
    /// size) or the hypothetical cross size of row items. Returns false when an item's frames are on the stack and the container must wait.
    /// </summary>
    private bool FlexRunTrials(int top, int fi, bool baseKind)
    {
        while (_fx[fi].Cursor < _fx[fi].ItemCount)
        {
            int idx = _fx[fi].ItemStart + _fx[fi].Cursor++;
            ref FlexItem it = ref _items[idx];
            if (baseKind)
            {
                if ((it.Flags & (NeedBaseTrial | NeedMinTrial)) == 0)
                {
                    continue;
                }

                // Flexbox §9.2 step 3: the content height at the item's cross size; its own height, min-height and max-height do not apply.
                if (!FlexLayoutItem(top, fi, idx, true, it.Cross, -1))
                {
                    return false;
                }
            }
            else
            {
                if ((it.Flags & NeedCrossTrial) == 0)
                {
                    continue;
                }

                if (!FlexLayoutItem(top, fi, idx, true, it.Target + it.PBMain, double.NaN))
                {
                    return false;
                }
            }
        }

        return true;
    }

    // A container that is itself only being measured places no items, but its baseline still comes from one (Flexbox §8.5): when that item
    // needed no layout for its size, it is laid out once, at the size it gets, to find its baseline.
    private bool FlexRunBaselineTrial(int top, int fi)
    {
        if (_fx[fi].Cursor++ > 0 || _fx[fi].ItemCount == 0 || _fx[fi].LineCount == 0)
        {
            return true;
        }

        int pick = FlexBaselineItem(fi);
        ref FlexItem it = ref _items[pick];
        return (it.Flags & (NeedBaseTrial | NeedMinTrial | NeedCrossTrial | CollapsedFlag)) != 0 || _boxes.Make(it.Box).FirstChild.IsNull
            || FlexLayoutItem(top, fi, pick, true, it.FinalW, it.FinalH);
    }

    private bool FlexRunFinals(int top, int fi)
    {
        while (_fx[fi].Cursor < _fx[fi].ItemCount)
        {
            int idx = _fx[fi].ItemStart + _fx[fi].Cursor++;
            ref FlexItem it = ref _items[idx];
            if ((it.Flags & CollapsedFlag) != 0)
            {
                // Flexbox §4.4: a collapsed item is removed from rendering; only its strut remains.
                continue;
            }

            if (!FlexLayoutItem(top, fi, idx, false, it.FinalW, it.FinalH))
            {
                return false;
            }
        }

        return true;
    }

    private bool FlexLayoutItem(int top, int fi, int idx, bool trial, double forceW, double forceH)
    {
        Box box = _boxes.Make(_items[idx].Box);
        if (trial)
        {
            ref FlexFrame f0 = ref _fx[fi];
            // The memo keeps first baselines only, so an item that aligns on its last baseline is always measured.
            if ((_items[idx].Flags & (LastBaselineFlag | TableCapFlag)) == 0 && MemoLookup(box.Index, forceW, forceH, f0.CW, f0.SpecH, out double rh, out double rb))
            {
                _items[idx].TrialH = rh;
                _items[idx].TrialBase = rb;
                _items[idx].TrialBaseLast = rb;
                return true;
            }

            if (++_flexWork > _flexBudget)
            {
                // A tree built to make trial layouts multiply: stop measuring, size from the style alone, and say so once.
                if (!_budgetReported)
                {
                    _budgetReported = true;
                    _boxes.Styled.Diagnostics.Add(DiagnosticKind.LimitExceeded, "flex layout measured too many items; the remaining items are sized from their styles");
                }

                _items[idx].TrialH = 0;
                _items[idx].TrialBase = double.NaN;
                _items[idx].TrialBaseLast = double.NaN;
                return true;
            }
        }

        ref FlexFrame fx = ref _fx[fi];
        fx.ForceW = forceW;
        fx.ForceH = forceH;
        fx.CurItem = idx;
        fx.Mode = trial ? ModeTrial : ModeFinal;
        fx.Pending = true;
        if (trial)
        {
            fx.Mark = _out.Mark(new Fragment(_out, _frames[top].Frag));
            fx.AbsMark = _absCount;
            _trialNesting++;
        }

        int sp = _sp;
        _measureWithItems = trial && (_items[idx].Flags & LastBaselineFlag) != 0 && box.Context == FormattingContext.Flex;
        OpenChild(top, box);
        _measureWithItems = false;
        fx = ref _fx[fi];
        if (!fx.Pending)
        {
            return true;
        }

        if (_sp > sp)
        {
            return false;
        }

        // Nothing was laid out for the item (a depth limit): it counts as empty.
        FlexItemDone(top, 0, 0, double.NaN, 0, 0, 0, 0, false, false, 0, 0);
        return true;
    }

    /// <summary>An item finished (called from <c>Attach</c>): a measurement is memoized and undone, a real layout is placed.</summary>
    private void FlexItemDone(int pi, double w, double h, double baseline, double ovL, double ovT, double ovR, double ovB, bool clipX, bool clipY, double dx, double dy)
    {
        int fi = _frames[pi].FlexIndex;
        ref FlexFrame fx = ref _fx[fi];
        if (!fx.Pending)
        {
            return;
        }

        fx.Pending = false;
        ref FlexItem it = ref _items[fx.CurItem];
        if (!double.IsNaN(baseline) && (it.Flags & BaselineFlag) != 0 && fx.Row
            && (_boxes.Make(_frames[pi].Box).Values.OwnFrame == FlowFrame.HorizontalTb) != (_boxes.Make(it.Box).Values.OwnFrame == FlowFrame.HorizontalTb))
        {
            // Flexbox 1 §8.5: an item whose inline axis is orthogonal to the container's has no baseline in the cross axis; one is
            // synthesized from its border box instead.
            baseline = double.NaN;
        }

        baseline = WithinScroller(_boxes.Make(it.Box), baseline, h);
        if (fx.Mode == ModeTrial)
        {
            it.TrialH = h;
            it.TrialBase = baseline;
            it.TrialBaseLast = baseline;
            if ((it.Flags & LastBaselineFlag) != 0 && !double.IsNaN(baseline))
            {
                // Flexbox §8.5: items aligned on their last baseline share the baseline of their last line, which is not the first one for a wrapped item.
                Fragment measured = _out.FragmentOf(_boxes.Make(it.Box));
                it.TrialBaseLast = measured.IsNull ? double.NaN : WithinScroller(_boxes.Make(it.Box), LastBaselineOfItem(measured, h), h);
            }

            if ((it.Flags & TableCapFlag) != 0)
            {
                // A table's length sizes its grid; the captions sit outside it, in the wrapper the flex item is (CSS Tables 3 section 3).
                Fragment tf = _out.FragmentOf(_boxes.Make(it.Box));
                double caps = 0;
                if (!tf.IsNull)
                {
                    for (Fragment ch = tf.FirstChild; !ch.IsNull; ch = ch.NextSibling)
                    {
                        if (ch.Kind == FragmentKind.Box && ch.Box.Context == FormattingContext.TableCaption)
                        {
                            caps += ch.BorderBox.Height;
                        }
                    }
                }

                it.TrialCaps = caps;
            }
            else
            {
                MemoStore(it.Box, fx.ForceW, fx.ForceH, fx.CW, fx.SpecH, h, baseline);
            }
            _out.Truncate(fx.Mark);
            MemoTruncate(fx.Mark.Count);
            _frag.DropPlansFrom(fx.Mark.Count);
            _absCount = fx.AbsMark;
            _trialNesting--;
        }
        else
        {
            it.FinalBase = baseline;
            Fragment frag = _out.FragmentOf(_boxes.Make(it.Box));
            if (!frag.IsNull)
            {
                ref Frame p = ref _frames[pi];
                double px = p.ContentLeft + it.X, py = p.ContentTop + it.Y;
                _out.SetBorderBox(frag, new Rect(px + dx, py + dy, w, h));
                if (clipX)
                {
                    ovL = 0;
                    ovR = w;
                }

                if (clipY)
                {
                    ovT = 0;
                    ovB = h;
                }

                // Overflow 3 §2.2: the scrollable overflow of a scroll container holds the margin areas of its flex items too, so its end padding
                // follows an item's far margin edge rather than its border edge.
                ref readonly ComputedValues mv = ref _boxes.Make(it.Box).Values;
                if ((p.Flags & FrameFlags.ScrollContainer) != 0)
                {
                    ovL = Math.Min(ovL, -Math.Max(0, MarginPx(mv.MarginLeft, fx.CW)));
                    ovT = Math.Min(ovT, -Math.Max(0, BlockMargin(mv.MarginTop, fx.CW)));
                    ovR = Math.Max(ovR, w + Math.Max(0, MarginPx(mv.MarginRight, fx.CW)));
                    ovB = Math.Max(ovB, h + Math.Max(0, BlockMargin(mv.MarginBottom, fx.CW)));
                }

                p.OvL = Math.Min(p.OvL, px + dx + ovL);
                p.OvT = Math.Min(p.OvT, py + dy + ovT);
                p.OvR = Math.Max(p.OvR, px + dx + ovR);
                p.OvB = Math.Max(p.OvB, py + dy + ovB);
                // The item's bottom margin edge, where it sat before any relative offset: the in-flow content ends there.
                double inflow = py + h + MarginPx(_boxes.Make(it.Box).Values.MarginBottom, fx.CW);
                p.InflowEnd = double.IsNaN(p.InflowEnd) ? inflow : Math.Max(p.InflowEnd, inflow);
                p.InflowEndX = Math.Max(p.InflowEndX, px + w + MarginPx(_boxes.Make(it.Box).Values.MarginRight, fx.CW));
                p.InflowStartX = Math.Min(p.InflowStartX, px - Math.Max(0, MarginPx(mv.MarginLeft, fx.CW)));
                p.InflowStartY = Math.Min(p.InflowStartY, py);
                if ((it.Flags & LastBaselineFlag) != 0)
                {
                    // Walking down the last children costs the item's depth, so it is only done for items that align on it.
                    it.FinalLastBase = WithinScroller(_boxes.Make(it.Box), LastBaselineOfItem(frag, h), h);
                }
            }
        }

        fx.Mode = ModeIdle;
    }

    // A flex item's content is already turned to the page's axes when its blocks stack against its container's, so its lines are read across.
    private double LastBaselineOfItem(Fragment frag, double height)
    {
        ref readonly ComputedValues v = ref frag.Box.Values;
        return LastBaselineFromFragment(frag, height, false, OppositeBlockFlow(v.Frame, v.OwnFrame));
    }

    /// <summary>
    /// The last baseline of a laid-out box: the baseline of the last line box in flow order, which skips trailing boxes that have no line
    /// (CSS Box Alignment 3 section 9.1: the last in-flow child that has a baseline), and in a multi-column container is the last
    /// column's that has one. NaN when the box has no line. The walk is iterative and bounded, so tree depth cannot overflow the stack.
    /// </summary>
    private static bool IsApartFromContent(Box b) =>
        !b.IsNull && (b.Values.Control == OneRender.Forms.ControlKind.Legend || b.Context == FormattingContext.TableCaption);

    // Box Alignment 3 section 9.1: a scroll container's baseline comes from its content but is kept within its border box.
    private static double WithinScroller(Box b, double baseline, double height) =>
        b.Values.IsScrollContainer && !double.IsNaN(baseline) ? Math.Clamp(baseline, 0, Math.Max(0, height)) : baseline;

    private double LastBaselineFromFragment(Fragment frag, double height) => LastBaselineFromFragment(frag, height, false);

    /// <summary>As above; with <paramref name="ownFrame"/> the lines are read in the writing mode of the box that holds them, not of the box that contains that one (a flow root laid out inside an orthogonal grid).</summary>
    private static FlowFrame LinesFrame(Box b, bool ownFrame)
    {
        ref readonly ComputedValues v = ref b.Values;
        // The content of a box lies in the frame of the box that lays it out when their axes are the same (a box turned over inside it), and
        // in its own frame when the axes cross.
        return ownFrame && (v.Frame == FlowFrame.HorizontalTb) != (v.OwnFrame == FlowFrame.HorizontalTb) ? v.OwnFrame : v.Frame;
    }

    private double LastBaselineFromFragment(Fragment frag, double height, bool ownFrame, bool opposite = false, int depth = 0)
    {
        int plan = _frag.PlanOf(frag.Index);
        if (plan >= 0)
        {
            // Multicol 1 with Box Alignment 3 section 9.1: a multi-column container is still one tall strip here; its last baseline is the
            // columns', in the container's content box.
            PlanRecord pr = _frag.PlanAt(plan);
            double cb = _frag.LastBaseline(_out, in pr);
            return double.IsNaN(cb) ? double.NaN : pr.ContentTop + cb;
        }

        int boxIndex = _out.BoxOf(frag.Index);
        if (boxIndex >= 0 && !opposite)
        {
            Box lanes = _boxes.Make(boxIndex);
            if (!lanes.IsNull && lanes.Values.IsGridLanes && lanes.Values.OwnFrame == FlowFrame.HorizontalTb && LaysOutAsLanes(in lanes.Values) && LanesGridAxis(in lanes.Values) == 0)
            {
                double lastSet = LanesLastBaseline(frag);
                if (!double.IsNaN(lastSet))
                {
                    return lastSet;
                }
            }
        }

        if (!opposite)
        {
            double rows = TableLastBaseline(frag);
            if (!double.IsNaN(rows))
            {
                return rows;
            }

            double items = ItemsLastBaseline(frag, depth);
            if (!double.IsNaN(items))
            {
                return items;
            }
        }

        double best = double.NaN, off = 0;
        Fragment cur = frag.FirstChild;
        for (int guard = 0; guard < 1_000_000 && !cur.IsNull; guard++)
        {
            FragmentKind kind = cur.Kind;
            if (kind == FragmentKind.Line)
            {
                // Lines of vertical-lr text have their over side at the block-end side, so the baseline is measured from the block-start side:
                // the line's thickness less the distance from the over side (Writing Modes 4 section 7.5), as the first baseline is.
                Fragment lineParent = cur.Parent;
                bool underAtStart = !lineParent.IsNull && lineParent.Kind == FragmentKind.Box && LinesFrame(_boxes.Make(_out.BoxOf(lineParent.Index)), ownFrame) == FlowFrame.VerticalLr;
                if (opposite)
                {
                    // A box whose blocks stack against its container's lays its lines out across the container's frame, so a line's place is its
                    // physical offset along the block axis. Sideways text has its baseline at the line's thickness less the distance from the
                    // over side whichever way the blocks flow (Writing Modes 4 section 7.5), measured here from the container's block start.
                    double fromLeft = off + cur.BorderBox.X + cur.BorderBox.Width - cur.Baseline;
                    best = underAtStart ? fromLeft : height - fromLeft;
                }
                else
                {
                    best = off + cur.BorderBox.Y + (underAtStart ? cur.BorderBox.Height - cur.Baseline : cur.Baseline);
                }
            }
            else if (kind == FragmentKind.Box && IsApartFromContent(cur.Box))
            {
                // A rendered legend (HTML section 15.3.13) and a table's captions are no part of the content that has the baseline.
            }
            else if (kind == FragmentKind.Box && !opposite && TableLastBaseline(cur) is var inTable && !double.IsNaN(inTable))
            {
                best = off + cur.BorderBox.Y + inTable;
            }
            else if (kind == FragmentKind.Box && !opposite && ItemsLastBaseline(cur, depth) is var inContainer && !double.IsNaN(inContainer))
            {
                best = off + cur.BorderBox.Y + inContainer;
            }
            else if ((kind == FragmentKind.Box || kind == FragmentKind.Column) && !cur.FirstChild.IsNull)
            {
                off += cur.BorderBox.Y;
                cur = cur.FirstChild;
                continue;
            }

            while (!cur.IsNull && cur.NextSibling.IsNull)
            {
                cur = cur.Parent;
                if (cur.IsNull || cur.Index == frag.Index)
                {
                    return best;
                }

                off -= cur.BorderBox.Y;
            }

            if (cur.IsNull)
            {
                break;
            }

            cur = cur.NextSibling;
        }

        return best;
    }

    /// <summary>The most items of a column grid lanes container whose last baseline set is searched; larger ones fall back to the last line.</summary>
    private const int MaxLanesBaselineItems = 2048;

    /// <summary>
    /// Grid 3 §6.5: the last baseline set of a column grid lanes container (stacking axis vertical) is its lowest alignment baseline among
    /// the items placed last in each track. An item is last in a track when no item below it shares a track, which is when their inline
    /// extents overlap, because tracks never overlap. Measured from the container's border box top; NaN with no such item.
    /// </summary>
    private double LanesLastBaseline(Fragment frag)
    {
        int count = 0;
        for (Fragment c = frag.FirstChild; !c.IsNull; c = c.NextSibling)
        {
            if (c.Kind == FragmentKind.Box && ++count > MaxLanesBaselineItems)
            {
                return double.NaN;
            }
        }

        double best = double.NaN;
        for (Fragment a = frag.FirstChild; !a.IsNull; a = a.NextSibling)
        {
            if (a.Kind != FragmentKind.Box)
            {
                continue;
            }

            Rect ra = a.BorderBox;
            bool last = true;
            for (Fragment b = frag.FirstChild; !b.IsNull && last; b = b.NextSibling)
            {
                // An item with nothing in it has no baseline, so it does not take the last place from the one above it.
                if (b.Kind != FragmentKind.Box || b.Index == a.Index || b.FirstChild.IsNull)
                {
                    continue;
                }

                Rect rb = b.BorderBox;
                bool shares = Math.Min(ra.Right, rb.Right) - Math.Max(ra.X, rb.X) > 1e-6;
                if (shares && (rb.Y > ra.Y + 1e-6 || (Math.Abs(rb.Y - ra.Y) <= 1e-6 && b.Index > a.Index)))
                {
                    last = false;
                }
            }

            if (!last)
            {
                continue;
            }

            double bl = LastBaselineFromFragment(a, ra.Height);
            if (double.IsNaN(bl))
            {
                // An item with no baseline of its own adds none to the set; with none at all the container synthesizes one from its border box.
                continue;
            }

            double v = ra.Y + bl;
            if (double.IsNaN(best) || v > best)
            {
                best = v;
            }
        }

        return best;
    }

    private void FlexClose(int top, int fi)
    {
        ref FlexFrame fx = ref _fx[fi];
        FlexComputeBaseline(fi);
        FlexPatchAbsolute(fi);
        FlexOrderAbsolute(top, fi);
        RecordFlexGaps(top, fi);
        double contentH = fx.Row ? fx.CrossSize : fx.MainSize;
        if (double.IsNaN(contentH))
        {
            contentH = 0;
        }

        if (fx.ItemCount == 0 && IsEditingHostBox(fx.BoxIdx))
        {
            // Flexbox §3 / HTML §6.8: an editing host with no in-flow content still has a line, so its block size is one line's height
            // along the flow's block axis (this runs in flow coordinates, so a vertical container gets the line's width).
            contentH = Math.Max(contentH, Forms.FormMetrics.UsedLineHeight(_fonts, in _boxes.Make(fx.BoxIdx).Values));
        }

        double baseline = fx.Baseline;
        ref Frame t = ref _frames[top];
        if (fx.Row && HasCalcSizeHeight(in _boxes.Make(t.Box).Values) && double.IsNaN(fx.SpecH))
        {
            CalcSizeHeights(in t, ref contentH, contentH, 0);
        }

        if (!double.IsNaN(t.RatioH))
        {
            // CSS Sizing 4 §5: an auto block size with a definite inline size follows the preferred aspect ratio; unless the box scrolls or
            // has an explicit min-height, its content size is the automatic minimum.
            bool contentMinimum = (t.Flags & FrameFlags.ScrollContainer) == 0 && _boxes.Make(t.Box).Values.MinHeight.Kind == LengthKind.Auto;
            contentH = Math.Max(t.MinH, Math.Min(t.MaxH, contentMinimum ? Math.Max(t.RatioH, contentH) : t.RatioH));
        }

        if (double.IsNaN(t.InflowEnd))
        {
            t.InflowEnd = t.ContentTop;
        }

        t.SpecH = contentH;
        t.MinH = 0;
        t.MaxH = double.PositiveInfinity;
        t.RatioH = double.NaN;
        t.FirstBaseline = double.IsNaN(baseline) ? double.NaN : t.ContentTop + baseline;
        t.Flags &= ~FrameFlags.Flex;
        t.Flags |= FrameFlags.HasContent | FrameFlags.AnyChild;
        _itemTop = fx.ItemStart;
        _lineTop = fx.LineStart;
        _absTop = fx.AbsStart;
        _fxCount = fi;
        CloseTop();
    }

    private bool IsEditingHostBox(int boxIdx)
    {
        StyledNode sn = _boxes.Make(boxIdx).Node;
        if (sn.IsNull || sn.SourceIndex < 0 || _boxes.Styled.SourceDocument is not { } doc)
        {
            return false;
        }

        RecursiveAI.OneHtml.Node el = doc.GetNode(sn.SourceIndex);
        return !el.IsNull && el.IsElement && Interaction.FocusRules.IsEditingHost(el);
    }

    // ---- memo of measurements ----

    private static long Bits(double d) => double.IsNaN(d) ? 0x7FF8000000000000L : BitConverter.DoubleToInt64Bits(d);

    private static int MemoHash(int box, double w, double h, double cw, double ch)
    {
        unchecked
        {
            ulong x = (ulong)box * 0x9E3779B97F4A7C15UL;
            x ^= (ulong)Bits(w) * 0xC2B2AE3D27D4EB4FUL;
            x = (x << 29) | (x >> 35);
            x ^= (ulong)Bits(h) * 0x165667B19E3779F9UL;
            x = (x << 31) | (x >> 33);
            x ^= (ulong)Bits(cw) * 0x27D4EB2F165667C5UL;
            x ^= (ulong)Bits(ch) * 0x9E3779B185EBCA87UL;
            x ^= x >> 32;
            return (int)x;
        }
    }

    /// <summary>
    /// Whether anything in the box's subtree sizes itself from a percentage of a containing block's height. Only then does the height
    /// of the item's container belong to the key of a memoized measurement; otherwise the same item measured under a container whose
    /// height differs would be measured again for nothing, which is what makes deep nests of stretched containers quadratic.
    /// </summary>
    private double PctKey(int box, double ch)
    {
        if (!_pctReady)
        {
            ComputePctBlock();
        }

        return _pctBlock[box] ? ch : double.NaN;
    }

    private static bool ReadsBlockPercent(in ComputedValues v) =>
        v.Height.IsPercentage || v.MinHeight.IsPercentage || v.MaxHeight.IsPercentage || v.Height.Kind == LengthKind.Stretch
        || v.Top.IsPercentage || v.Bottom.IsPercentage || v.FlexBasis.IsPercentage || v.RowGap.IsPercentage;

    private void ComputePctBlock()
    {
        int n = _boxes.Count;
        if (_pctBlock.Length < n)
        {
            _pctBlock = new bool[Math.Max(n, _pctBlock.Length * 2)];
        }

        Array.Clear(_pctBlock, 0, n);
        if (n == 0)
        {
            _pctReady = true;
            return;
        }

        // Parents are visited before their children, whatever the box numbers are (boxes added by an edit reuse freed numbers), and the
        // flag then travels up from the last visited box to the first.
        if (_pctOrder.Length < n)
        {
            _pctOrder = new int[Math.Max(n, _pctOrder.Length * 2)];
        }

        int count = 0;
        _pctOrder[count++] = 0;
        int top = 0;
        while (top < count)
        {
            int p = _pctOrder[top++];
            for (int c = _boxes.FirstChildOf(p); c >= 0; c = _boxes.NextSiblingOf(c))
            {
                _pctOrder[count++] = c;
            }
        }

        for (int k = count - 1; k >= 0; k--)
        {
            int i = _pctOrder[k];
            Box b = _boxes.Make(i);
            if (b.Kind is BoxKind.Container or BoxKind.Replaced)
            {
                if (ReadsBlockPercent(in b.Values))
                {
                    _pctBlock[i] = true;
                }
            }

            if (_pctBlock[i])
            {
                int p = _boxes.ParentOf(i);
                if (p >= 0)
                {
                    _pctBlock[p] = true;
                }
            }
        }

        _pctReady = true;
    }

    private void GrowMemoKill(int boxCount)
    {
        if (_memoKill.Length < boxCount)
        {
            Array.Resize(ref _memoKill, boxCount + (boxCount / 2) + 1);
        }
    }

    // Before another scrollbar pass over the same boxes: the measurements of the pass before stay, except those of the boxes whose bars
    // changed in it and of the boxes that contain them.
    private void KeepMeasures(BoxTree boxes)
    {
        _keepMeasures = true;
        GrowMemoKill(boxes.Count);
        for (int i = 0; i < _sbTouchedCount; i++)
        {
            for (int b = _sbTouched[i]; b >= 0 && _memoKill[b] != _memoGen; b = boxes.ParentOf(b))
            {
                _memoKill[b] = _memoGen;
            }
        }
    }

    // An entry is live when it was written by this layout, or by an earlier one for a box that has not changed since: a measurement
    // depends on the box's subtree and on the inputs in its key, nothing else.
    private bool FlexMemoLive(in FlexMemo m) => m.Gen == _memoGen || (m.Gen >= _memoBase && !_boxes.IsDirty(m.Box) && (uint)m.Box < (uint)_memoKill.Length && m.Gen > _memoKill[m.Box]);

    private bool MemoLookup(int box, double w, double h, double cw, double ch, out double resH, out double resBase, double x = 0, double y = double.NaN)
    {
        ch = PctKey(box, ch);
        resH = 0;
        resBase = double.NaN;
        int mask = _memo.Length - 1;
        int i = MemoHash(box, w, h, cw, ch) & mask;
        while (true)
        {
            ref FlexMemo m = ref _memo[i];
            if (m.Gen == 0)
            {
                return false;
            }

            if (m.Box == box && Bits(m.W) == Bits(w) && Bits(m.H) == Bits(h) && Bits(m.CW) == Bits(cw) && Bits(m.CH) == Bits(ch) && Bits(m.X) == Bits(x) && Bits(m.Y) == Bits(y) && FlexMemoLive(in m))
            {
                if (m.Gen == _memoGen || QuestionNoted(in m))
                {
                    resH = m.ResH;
                    resBase = m.ResBase;
                    return true;
                }

                // Measured again, so that the question is noted with its answer. This entry is dead from here on: it would be found before the one that takes its place.
                m.Gen = -1;
                MeasuredAgain++;
            }

            i = (i + 1) & mask;
        }
    }

    private void MemoStore(int box, double w, double h, double cw, double ch, double resH, double resBase, double x = 0, double y = double.NaN)
    {
        if (_shallowRoot >= 0)
        {
            // An item that stands in for itself may not have known its answer (_shallowMiss); nothing said there is a measurement.
            return;
        }

        long ask = 0;
        if (_lastAsk >= 0 && _lastAskBox == box && _asks[_lastAsk].Height == resH)
        {
            ref AskRec q = ref _asks[_lastAsk];
            ask = q.Id;
            q.Kept = Bits(q.Baseline) == Bits(resBase);
            (q.KeepW, q.KeepH, q.KeepCW, q.KeepCH, q.KeepX, q.KeepY) = (w, h, cw, ch, x, y);
        }

        _lastAsk = -1;
        ch = PctKey(box, ch);
        if ((_memoUsed + 1) * 2 > _memo.Length)
        {
            MemoGrow();
        }

        int mask = _memo.Length - 1;
        int i = MemoHash(box, w, h, cw, ch) & mask;
        while (_memo[i].Gen != 0 && FlexMemoLive(in _memo[i]))
        {
            i = (i + 1) & mask;
        }

        if (_memo[i].Gen == 0)
        {
            _memoUsed++;
        }

        _memo[i] = new FlexMemo { Gen = _memoGen, Box = box, W = w, H = h, CW = cw, CH = ch, X = x, Y = y, ResH = resH, ResBase = resBase, Ask = ask };
    }

    // Rebuilds the table from its live entries, larger when they fill more than a quarter of it.
    private void MemoGrow()
    {
        FlexMemo[] old = _memo;
        int live = 0;
        foreach (FlexMemo m in old)
        {
            if (m.Gen != 0 && FlexMemoLive(in m))
            {
                live++;
            }
        }

        int size = old.Length;
        while (live * 4 > size)
        {
            size *= 2;
        }

        // The table already in the spare slot is reused when it has the size; growing is the only allocation.
        FlexMemo[] fresh = _memoSpare.Length == size ? _memoSpare : new FlexMemo[size];
        Array.Clear(fresh);
        _memoSpare = old;
        _memo = fresh;
        _memoUsed = live;
        int mask = size - 1;
        foreach (FlexMemo m in old)
        {
            if (m.Gen == 0 || !FlexMemoLive(in m))
            {
                continue;
            }

            int i = MemoHash(m.Box, m.W, m.H, m.CW, m.CH) & mask;
            while (_memo[i].Gen != 0)
            {
                i = (i + 1) & mask;
            }

            _memo[i] = m;
        }
    }

    /// <summary>The border-box size of a replaced item that the flex algorithm has resized (the ratio carries the other side).</summary>
    private static void ForceReplaced(double forceW, double forceH, double ph, double pv, ref double w, ref double h, bool heightFollowsWidth = true, bool widthFollowsHeight = true)
    {
        if (!double.IsNaN(forceW))
        {
            double nw = Math.Max(0, forceW - ph);
            if (!double.IsNaN(forceH) && forceH >= 0)
            {
                h = Math.Max(0, forceH - pv);
            }
            else if (heightFollowsWidth && w > 0 && nw != w)
            {
                h = h * nw / w;
            }

            w = nw;
        }
        else if (!double.IsNaN(forceH) && forceH >= 0)
        {
            double nh = Math.Max(0, forceH - pv);
            if (widthFollowsHeight && h > 0 && nh != h)
            {
                w = w * nh / h;
            }

            h = nh;
        }
    }
}
