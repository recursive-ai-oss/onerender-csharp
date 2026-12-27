using System.Threading;
using OneRender.Style;
using OneRender.Tree;

namespace OneRender.Layout;

/// <summary>
/// Block layout: the block formatting context of CSS2 §9.4.1, with the widths, heights and margin collapsing of CSS2 §8.3.1,
/// §10.3, §10.4, §10.5, §10.6 and §10.7, and the intrinsic sizes of CSS Sizing 3 §5.
/// </summary>
/// <remarks>
/// <para>
/// Every box is laid out as a block-level box in normal flow, or as a float (CSS2 §9.5, see <see cref="IExclusionSpace"/>).
/// Inline content goes through <see cref="IInlineLayout"/>. Absolutely positioned boxes get no fragment yet, and flex, grid and
/// table containers are laid out as plain block containers; those arrive with their own layout.
/// </para>
/// <para>
/// The engine keeps its working storage between runs, so laying out an unchanged tree again allocates nothing. An
/// instance is not thread-safe; use one per thread.
/// </para>
/// </remarks>
public sealed partial class BlockLayoutEngine : ILayoutEngine, IExclusionSpace, IAtomicInlineHost, IColumnBaselines
{
    private const int MaxDepth = 1 << 18;
    private const int MaxReentrancy = 32;

    private readonly IInlineLayout _inline;
    private Frame[] _frames = new Frame[64];
    private int _sp;
    private double _pos;
    private double _neg;
    private FragmentTree _out = null!;
    private BoxTree _boxes = null!;
    private IFontProvider _fonts = null!;
    private CancellationToken _token;
    private int _counter;
    private int _depth;
    private bool _depthReported;
    private readonly StackRelay _relay = new();

    /// <summary>For tests: the threads this engine's nested work moves to when the stack runs low.</summary>
    internal StackRelay Relay => _relay;
    private bool _shrinkNext;
    private BoxTree? _laidOut;

    /// <summary>Creates a block layout that uses <see cref="InlineLayoutEngine"/> for inline content.</summary>
    public BlockLayoutEngine()
        : this(new InlineLayoutEngine())
    {
    }

    /// <summary>Creates a block layout.</summary>
    /// <param name="inlineLayout">Lays out the inline-level children of block containers.</param>
    public BlockLayoutEngine(IInlineLayout inlineLayout)
    {
        ArgumentNullException.ThrowIfNull(inlineLayout);
        _inline = inlineLayout;
        if (inlineLayout is IAtomicInlineHostAware aware)
        {
            aware.SetHost(this);
        }
    }

    [Flags]
    private enum FrameFlags : ushort
    {
        None = 0,
        TopPending = 1,
        Bfc = 2,
        HasContent = 4,
        Rtl = 8,
        AnyChild = 16,
        ScrollContainer = 32,
        Marker = 64,
        Float = 128,
        Cleared = 256,
        ClipX = 512,
        ClipY = 1024,
        Flex = 2048,
        Multicol = 4096,

        // A block whose clear property names a side that has floats in its formatting context, whether or not clearance was needed.
        ClearsFloats = 8192,

        // A flex item whose flexed height is not definite for its children's percentages (Flexbox §9.8: the container's main size is indefinite).
        PercentHeightIndefinite = 16384,

        // The scrollable overflow already holds the end padding after the box's tracks (a grid container), so layout adds none.
        EndPaddingInOverflow = 32768,
    }

    private struct Frame
    {
        // A line-clamp container with a limit (LineClamp.cs): the lines it may still show before its clamp point.
        public bool Clamp;
        public bool ClampAuto;
        public bool ClampNotImmediate;
        public int ClampAfterBox;
        public bool ClampAfterOpened;
        public int ClampLeft;

        // -webkit-line-clamp: content after the clamp point is laid out, and Done says the point has been passed. Cut is set on the
        // frames that hold the point: their height ends at CutCursor although Cursor goes on.
        public bool ClampKeeps;
        public bool ClampDone;
        public bool Cut;
        public double CutCursor;
        public int CutLast; // the last child fragment before the clamp point, -1 when there is none
        // Lines still to be balanced when the clamp point was chosen before balancing (0: as many as the clamp keeps).
        public int BalanceLeft;

        public int Box;
        public int Frag;
        public int NextChild;
        public FrameFlags Flags;

        // A table cell one of whose children resolved a percentage height against the cell's specified height.
        public bool PercentChild;

        // A table that a flex container sized: the height it was given is that of the table wrapper box, captions included.
        public bool WrapperHeight;

        // Border-box geometry relative to the parent fragment's border box. Y is final once TopPending is clear.
        public double X;
        public double Y;
        public double W;

        public double ContentLeft;
        public double ContentTop;
        public double BottomEdge;
        public double ContentWidth;
        public double MarginBottom;
        public double MarginTop;

        // CSS Box 4 section 3.3 (margin-trim): TrimTop - margins that adjoin the start of this box's content are discarded (the box's own
        // margin-trim, or the trimming of an ancestor that its top margin still collapses with); TrimmedStart - this box's own top margin was
        // discarded because it adjoins such an edge; TrimBottom - the margins that adjoin the end of its content are discarded; TrimLast is the
        // last in-flow child that is not an empty box its margins collapse through (-1 when all are), TrimTail turns on once that child
        // has been opened, and TrimAll marks a box inside the trailing run, every margin of which adjoins the end edge.
        public bool TrimTop;
        public bool TrimmedStart;
        public bool TrimBottom;
        public bool TrimTail;
        public bool TrimAll;
        public int TrimLast;
        public double MarginLeft;
        public double MarginRight;

        // Content-box heights: specified (NaN when auto), minimum, maximum, and the height an aspect ratio asks for (NaN when none).
        public double SpecH;
        public double MinH;
        public double MaxH;
        public double RatioH;

        // Quirks mode (Quirks §3.5): whether percentage heights of children skip this box (a block container with an auto height) and the
        // basis they resolve against instead.
        public bool QuirkPass;
        public double QuirkH;
        // For a body that fills the root: the height its border box, less its margins, may not be under. NaN for every other box.
        public double QuirkFill;

        // Offset of the end of the last in-flow child's border box from the content-box top.
        public double Cursor;
        public double FirstBaseline;

        // Content-box origin in the block formatting context root's content box.
        public double BfcLeft;
        public double BfcTop;

        // Where the in-flow content ends: the bottom margin edge of the last in-flow child (flex and grid containers set it as
        // they place items), in this box's border-box coordinates; NaN until a flex or grid container sets it, when the block
        // flow's cursor says. A scroll container adds its end padding after this edge (Overflow 3 §2.2).
        public double InflowEnd;

        // The far inline edge of the last in-flow block children's margin boxes, in this box's border-box coordinates (-infinity when none): a
        // scroll container's end padding follows it, not a child's overflow (Overflow 3 §2.2).
        public double InflowEndX;

        // The nearest start edges of a flex container's items (border-box coordinates; +infinity when none).
        public double InflowStartX;
        public double InflowStartY;

        // Scrollable overflow so far, in this box's border-box coordinates.
        public double OvL;
        public double OvT;
        public double OvR;
        public double OvB;

        // Positioning: the fragment of the nearest positioned ancestor (-1: the initial containing block) and the
        // relative-positioning shift applied when the box closes (CSS2 §9.4.3).
        public int CbFrag;
        public int CbInlinePlus1; // a positioned inline box a block split moves this frame out of, when it is the nearest positioned ancestor (box + 1)
        // The nearest ancestor with a transform or perspective, which is also the containing block of fixed boxes (Transforms 1 §2); -1 for none.
        public int TfFrag;
        public double RelDx;
        public double RelDy;
        // For a box whose top margin is still pending: the nearest ancestor with a settled top.
        public int Settled;

        // For a float: the margin run of the flow it sits in, set aside while its own content is laid out.
        public double SavedPos;
        public double SavedFirmPos;
        public double SavedFirmNeg;
        public bool SavedClearedRun;
        public double SavedNeg;

        // For a box with clearance whose top is still pending: the bottom edge of the floats it clears, in block-formatting-context coordinates.
        public double ClearBfc;

        // For a flex container: its index in the flex stack (see BlockLayoutEngine.Flex.cs).
        public int FlexIndex;

        // For a multi-column container (Layout/Multicol): the content width the columns share, the column width, the gap and the column count.
        // The gutters of a scroll container (CSS Overflow 3 §3): the room its scrollbars and scrollbar-gutter take inside the border.
        public double GutL;
        public double GutR;
        public double GutB;

        public double McFullW;
        public double McColW;
        public double McGap;
        public int McCount;

        // Whether the result of this block formatting context root is recorded when it closes, and the inputs it was laid out with.
        public bool MemoRec;
        public bool MemoHit; // the children were copied from the earlier layout, already in their final places
        public MemoKey MemoKey;

        // The layout from the change (BlockLayoutEngine.Relayout.cs): the inputs of an independent box are noted when it opens, and its answer when it closes.
        public bool Asked;
        public double AskW;
        public double AskH;
        public MemoKey AskKey;
    }

    /// <inheritdoc />
    public void Layout(BoxTree boxes, in LayoutInput input, FragmentTree output, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(boxes);
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(input.Fonts);
        if (!ReferenceEquals(output.Boxes, boxes))
        {
            throw new ArgumentException("The fragment tree belongs to another box tree.", nameof(output));
        }

        _layoutSerial++;
        // Scrollbars take space that decides how content wraps, and whether a box needs one depends on that content, so a layout that
        // finds a scroll container whose bars changed is run again from scratch with the new bars (at most a few times: each pass only
        // adds or removes bars on boxes whose content moved).
        ScrollbarsBegin(boxes, in input);
        _keepMeasures = false;
        // Only the first layout of a box tree keeps paragraphs: a later one allocates nothing.
        var paragraphs = ReferenceEquals(_laidOut, boxes) ? null : _inline as InlineLayoutEngine;
        _laidOut = boxes;
        paragraphs?.BeginLayout();
        bool guessed = GuessViewportBar(boxes, in input), retried = false;
        try
        {
            for (int pass = 0; ; pass++)
            {
                // What a later pass would measure again with the same result is kept: everything but the boxes whose bars changed and those
                // around them. A pass that was repeated with hints for columns or anchors measured under different ones.
                if ((pass > 0 || retried) && KeepMeasuresAcrossPasses && !_passRepeated)
                {
                    KeepMeasures(boxes);
                }

                // A later scrollbar pass copies what the pass before it laid out, except the boxes whose bars changed and those around them.
                // A pass repeated with hints laid out under others, so nothing is taken from it; it still records what the next change
                // reuses: without that, the first change of any page that has a scrollbar lays the whole page out again.
                _passGen = 0;
                if (pass > 0)
                {
                    if (ReuseAcrossPasses && !_passRepeated && _memoValid)
                    {
                        DropRecordsAroundChangedBars(boxes);
                    }
                    else
                    {
                        _memoValid = false;
                    }
                }

                _passRepeated = false;
                ScrollbarsBeginPass(boxes, pass);
                LayoutInput run = pass == 0 ? input : new LayoutInput(input.AvailableWidth, input.AvailableHeight, input.Fonts) { Reuse = input.Reuse, Scrollbars = input.Scrollbars, LockedIcb = input.LockedIcb };
                LayoutPass(boxes, in run, output, cancellationToken);
                if (guessed)
                {
                    guessed = false;
                    if (!GuessHeld(boxes, in input, output))
                    {
                        // Start over as if nothing had been guessed. What was measured stands, as between any two scrollbar passes.
                        pass = -1;
                        retried = true;
                        _memoValid = false;
                        continue;
                    }
                }

                if (!ScrollbarsEndPass(boxes, in input, output) || pass + 1 >= MaxScrollbarPasses)
                {
                    // A later pass wrote over an earlier pass of this same layout, so what it says it changed is not the change since the
                    // layout before: nothing may be patched from it.
                    if (pass > 0 || retried)
                    {
                        Delta.Reset(false);
                    }

                    break;
                }
            }
        }
        finally
        {
            paragraphs?.EndLayout();
        }

        _keepMeasures = false;
        _passGen = 0;
    }

    private void LayoutPass(BoxTree boxes, in LayoutInput input, FragmentTree output, CancellationToken cancellationToken)
    {
        // Boxes in vertical writing modes are laid out through their flow frame's view of their style (see BoxTree.EnterFrameViews).
        boxes.EnterFrameViews();
        try
        {
            _anWantN = 0;
            _frag.ResetHints();
            LayoutPassCore(boxes, in input, output, cancellationToken);
            // What only the cut columns tell is learned from a finished pass, and everything is laid out again with it: the bounds of
            // anchors inside columns that boxes outside them refer to, and where positioned content ends in a balanced container.
            // Each repeat starts from scratch, so it is not an incremental result; it is bounded.
            bool measured = false;
            for (int again = 0; again < 3; again++)
            {
                bool hints = _frag.AdvanceHints();
                bool anchors = _anWantN > 0 && (!measured || hints);
                if (!hints && !anchors)
                {
                    break;
                }

                if (anchors)
                {
                    MeasureWantedAnchors();
                    measured = true;
                }

                _passRepeated = true;
                _keepMeasures = false;
                var repeat = new LayoutInput(input.AvailableWidth, input.AvailableHeight, input.Fonts) { Scrollbars = input.Scrollbars, LockedIcb = input.LockedIcb };
                _anFinalPass = _anWantN > 0;
                try
                {
                    LayoutPassCore(boxes, in repeat, output, cancellationToken);
                }
                finally
                {
                    _anFinalPass = false;
                }
            }
        }
        finally
        {
            boxes.ExitFrameViews();
        }
    }

    private void LayoutPassCore(BoxTree boxes, in LayoutInput input, FragmentTree output, CancellationToken cancellationToken)
    {
        _out = output;
        _inMiniRun = false;
        _aloneRun = false;
        _seedX = _seedY = 0;
        _outerCb = -1;
        _measureNesting = 0;
        _recording = false;
        _boxes = boxes;
        _fonts = input.Fonts;
        _token = cancellationToken;
        _counter = 0;
        _depth = 0;
        _depthReported = false;
        _sp = 0;
        StrutClear();
        _bsp = 0;
        _floatCount = 0;
        _shapeCount = 0;
        _shapeRows = 0;
        _liveCount = 0;
        _defCount = 0;
        bool reuseRun = input.Reuse && !boxes.Root.IsNull;
        if (reuseRun)
        {
            BeginReuse(boxes, in input, output);
        }
        else
        {
            _memoValid = false;
            Delta.Reset(false);
        }

        PrepareFlex(boxes.Count);
        if (reuseRun)
        {
            PrepareIntrinsicCacheForReuse(boxes.Count);
        }
        else
        {
            PrepareIntrinsicCache(boxes.Count);
        }

        _out.Clear();
        _out.Reserve(boxes.Count);
        _frag.ClearPlans();
        if (boxes.Root.IsNull)
        {
            return;
        }

        _shrinkNext = false;
        _gridDepth = 0;
        _gridIntrinsicMode = 0;
        _tableDepth = 0;
        _tableDepthReported = false;
        _tcActive = false;
        // A scrollbar of the viewport narrows the initial containing block (and fixed boxes with it), as the gutter of any scroll container does.
        LayoutInput icb = ViewportAdjusted(boxes, in input);
        if (input.LockedIcb is { } locked)
        {
            // The viewport may have grown to the content; scrollbars still follow the viewport, sizes the block as it was.
            icb = new LayoutInput(locked.Width, locked.Height, input.Fonts) { Reuse = input.Reuse, Scrollbars = input.Scrollbars };
        }

        BeginPositioning(boxes, in icb);
        if (boxes.Root.Values.Position is PositionKind.Absolute or PositionKind.Fixed)
        {
            // The root element can itself be positioned; its containing block is the initial containing block (CSS2 §10.1).
            EnqueueRoot(boxes.Root);
        }
        else
        {
            Fragment rootFrag = RunIndependent(boxes.Root, default, icb.AvailableWidth, icb.AvailableHeight, out _);
            if (boxes.ViewportGutterLeft > 0 && !rootFrag.IsNull)
            {
                // scrollbar-gutter: both-edges keeps the start edge's gutter free as well (CSS Overflow 4 §3).
                Rect rb = _out.BorderBoxOf(rootFrag.Index);
                _out.SetBorderBox(rootFrag, new Rect(rb.X + boxes.ViewportGutterLeft, rb.Y, rb.Width, rb.Height));
            }
        }

        ResolveAbsolutes();
        ResolveForeignObjects();
        if (boxes.ViewportGutterLeft > 0 && boxes.Root.Values.Position is PositionKind.Absolute or PositionKind.Fixed && _out.Count > 0)
        {
            // A positioned root sits in the viewport less its gutters, so the start gutter is free for it too (CSS Overflow 4 §3, CSS Position 3 §3.1).
            Rect rb = _out.BorderBoxOf(0);
            _out.SetBorderBox(new Fragment(_out, 0), new Rect(rb.X + boxes.ViewportGutterLeft, rb.Y, rb.Width, rb.Height));
        }

        ApplyColumns();
        ApplyMovedOverflow();
        if (reuseRun)
        {
            EndReuse(boxes, in input, output);
        }
    }

    /// <summary>
    /// Lays out one box and its subtree as the root of its own block formatting context and returns its fragment. Inline layout
    /// uses this for inline-block and other atomic inline-level boxes. The fragment is added under <paramref name="parent"/> at
    /// the position its margins give (x = left margin, y = top margin); the caller moves it with
    /// <see cref="FragmentTree.SetBorderBox"/>. May be called while a layout is running (it nests).
    /// </summary>
    /// <param name="box">A container or replaced box.</param>
    /// <param name="parent">The fragment to add to; the null fragment for the root.</param>
    /// <param name="containingWidth">The width in px percentages and <c>auto</c> resolve against.</param>
    /// <param name="containingHeight">The containing block's height in px for percentage heights, or NaN when it depends on content.</param>
    /// <param name="shrinkToFit">When true an <c>auto</c> width is shrink-to-fit (CSS2 §10.3.5) instead of filling the containing block.</param>
    /// <param name="margins">Receives the used margins (top, right, bottom, left) in px.</param>
    /// <returns>The box's fragment, or the null fragment when nothing was laid out (depth limit).</returns>
    public Fragment LayoutIndependent(Box box, Fragment parent, double containingWidth, double containingHeight, bool shrinkToFit, out Insets margins)
    {
        if (box.IsNull || !ReferenceEquals(box.Tree, _boxes))
        {
            throw new ArgumentException("The box does not belong to the box tree being laid out.", nameof(box));
        }

        _shrinkNext = shrinkToFit;
        return RunIndependent(box, parent, containingWidth, containingHeight, out margins);
    }

    private int _cbOverride = -1;
    private int _tfOverride = -1;

    private Fragment RunIndependent(Box box, Fragment parent, double containingWidth, double containingHeight, out Insets margins)
    {
        margins = default;
        if (_depth >= MaxReentrancy)
        {
            return default;
        }

        _relay.Enter();
        try
        {
            return StackRelay.HasRoom
                ? RunIndependentHere(box, parent, containingWidth, containingHeight, out margins)
                : RunIndependentFurther(box, parent, containingWidth, containingHeight, out margins);
        }
        finally
        {
            _relay.Leave();
        }
    }

    // The methods ending in "Further" hold the closure, so that the usual path allocates nothing.
    private Fragment RunIndependentFurther(Box box, Fragment parent, double containingWidth, double containingHeight, out Insets margins)
    {
        Fragment result = default;
        Insets m = default;
        if (!_relay.TryRun(() => result = RunIndependentHere(box, parent, containingWidth, containingHeight, out m)))
        {
            ReportStackLimit();
        }

        margins = m;
        return result;
    }

    private void ReportStackLimit()
    {
        if (!_depthReported)
        {
            _depthReported = true;
            _boxes.Styled.Diagnostics.Add(DiagnosticKind.LimitExceeded, "content nested too deeply for the thread's stack is not laid out");
        }
    }

    private Fragment RunIndependentHere(Box box, Fragment parent, double containingWidth, double containingHeight, out Insets margins)
    {
        margins = default;
        _depth++;
        double savedPos = _pos, savedNeg = _neg, savedFirmPos = _firmPos, savedFirmNeg = _firmNeg;
        bool savedClearedRun = _clearedRun;
        StrutClear();
        int baseSp = _sp;
        // A relatively positioned table row or row group is the containing block of the absolute boxes in its cells (CSS2 §10.1).
        int inheritedCb = _cbOverride >= 0 ? _cbOverride : _sp > 0 ? _frames[_sp - 1].CbFrag : -1;
        _cbOverride = -1;
        // A positioned box is laid out after the flow, so what was around it is handed in.
        int inheritedTf = _tfOverride >= 0 ? _tfOverride : _sp > 0 ? _frames[_sp - 1].TfFrag : -1;
        _tfOverride = -1;
        int savedBsp = _bsp, savedFloats = _floatCount, savedLive = _liveCount, savedDef = _defCount;
        int savedFlex = _fxCount, savedItems = _itemTop, savedLines = _lineTop;
        PushFrame(new Frame
        {
            CbFrag = inheritedCb,
            TfFrag = inheritedTf,
            Box = -1,
            Frag = parent.IsNull ? -1 : parent.Index,
            NextChild = -1,
            // The initial containing block takes the root's direction (CSS Writing Modes 4 §8.1), so an over-wide root overflows to the left of an
            // rtl viewport.
            Flags = parent.IsNull && box.Index == 0 && box.Values.Direction == DirectionKind.Rtl && box.Values.OwnFrame == FlowFrame.HorizontalTb ? FrameFlags.Bfc | FrameFlags.Rtl : FrameFlags.Bfc,
            ContentWidth = containingWidth,
            SpecH = containingHeight,
            MinH = 0,
            MaxH = double.PositiveInfinity,
            RatioH = double.NaN,
            // The frame stands for the box whose content this is, so percentage heights see what that box's children would (Quirks §3.5).
            QuirkPass = _quirks && _sp > 0 && _frames[_sp - 1].QuirkPass,
            QuirkH = _quirks && _sp > 0 ? _frames[_sp - 1].QuirkH : double.NaN,
            QuirkFill = double.NaN,
            FirstBaseline = double.NaN,
        });
        _rootParent = parent;
        _lastFragment = default;
        _lastMargins = default;
        OpenChild(baseSp, box);
        while (_sp > baseSp + 1)
        {
            int top = _sp - 1;
            ref Frame f = ref _frames[top];
            if ((f.Flags & FrameFlags.Flex) != 0)
            {
                // A flex container drives its own items (Layout/Flex): it opens them one at a time on this same stack.
                if ((++_counter & 255) == 0)
                {
                    _token.ThrowIfCancellationRequested();
                }

                FlexStep(top);
                continue;
            }

            int c = f.NextChild;
            if (c < 0)
            {
                CloseTop();
                continue;
            }

            if ((++_counter & 255) == 0)
            {
                _token.ThrowIfCancellationRequested();
            }

            Box child = _boxes.Make(c);
            f.NextChild = child.NextSibling.IsNull ? -1 : child.NextSibling.Index;
            OpenChild(top, child);
        }

        Fragment result = _lastFragment;
        margins = _lastMargins;
        _sp = baseSp;
        _bsp = savedBsp;
        _floatCount = savedFloats;
        _liveCount = savedLive;
        _defCount = savedDef;
        _fxCount = savedFlex;
        _itemTop = savedItems;
        _lineTop = savedLines;
        _pos = savedPos;
        _neg = savedNeg;
        _firmPos = savedFirmPos;
        _firmNeg = savedFirmNeg;
        _clearedRun = savedClearedRun;
        _depth--;
        return result;
    }

    private Fragment _rootParent;
    private Fragment _lastFragment;
    private Insets _lastMargins;

    private void PushFrame(in Frame frame)
    {
        if (_sp == _frames.Length)
        {
            Array.Resize(ref _frames, _frames.Length * 2);
        }

        _frames[_sp++] = frame;
    }

    /// <summary>
    /// CSS2 §8.3.1: ends the run of adjoining margins and returns the offset it adds before the next border edge. When the
    /// current frame (and the frames above its first non-pending ancestor) were still waiting for their top margin to be settled,
    /// the margin moves them instead and the returned offset is 0: the margin of a box and of its first in-flow child are one margin.
    /// </summary>
    private double ResolveStrut()
    {
        double s = _pos + _neg;
        StrutClear();
        int i = _sp - 1;
        if ((_frames[i].Flags & FrameFlags.TopPending) == 0)
        {
            return s;
        }

        while (i > 0 && (_frames[i].Flags & FrameFlags.TopPending) != 0)
        {
            _frames[i].Flags &= ~FrameFlags.TopPending;
            i--;
        }

        // Frame i is the nearest ancestor with a settled top; its child i + 1 starts the pending chain.
        for (int j = i + 1; j < _sp; j++)
        {
            ref Frame q = ref _frames[j];
            ref Frame pp = ref _frames[j - 1];
            q.Y = j == i + 1 ? pp.ContentTop + pp.Cursor + s : pp.ContentTop + pp.Cursor;
            if ((q.Flags & FrameFlags.Cleared) != 0)
            {
                // CSS2 §9.5.2: with clearance the border edge sits at the bottom edge of the floats, whatever margins pile up above it.
                q.Y = Math.Max(pp.ContentTop + pp.Cursor, pp.ContentTop + (q.ClearBfc - pp.BfcTop));
            }

            if ((q.Flags & FrameFlags.Bfc) == 0)
            {
                q.BfcTop = pp.BfcTop + (q.Y - pp.ContentTop) + q.ContentTop;
                q.BfcLeft = pp.BfcLeft + (q.X - pp.ContentLeft) + q.ContentLeft;
            }
        }

        ref Frame outer = ref _frames[i + 1];
        _out.SetBorderBox(new Fragment(_out, outer.Frag), new Rect(outer.X, outer.Y, outer.W, 0));
        if (HasDeferred)
        {
            // Floats that waited for this position: they sit at the top of the chain that has just been settled (CSS2 §9.5.1 rule 4).
            FlushDeferred(_frames[i].BfcTop + (outer.Y - _frames[i].ContentTop));
        }

        return 0;
    }
}
