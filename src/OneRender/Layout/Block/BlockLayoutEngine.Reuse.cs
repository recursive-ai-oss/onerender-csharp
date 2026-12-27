using OneRender.Style;
using OneRender.Tree;

namespace OneRender.Layout;

public sealed partial class BlockLayoutEngine
{
    // ---------------------------------------------------------------------------------------------------------------------
    // Reuse of an earlier layout (the engine side of incremental layout).
    //
    // A block formatting context root whose subtree did not change, laid out with the same inputs as last time, produces the same
    // fragments again: its children depend on nothing but the root's own frame (widths, heights, flags) and on the box subtree.
    // When the root is opened, the engine compares its frame with what it recorded when it last laid the box out. On a match it
    // copies the earlier children fragments, restores the few frame values the children would have left behind, and goes on to
    // close the box as usual. A table cell is such a root too, and a whole table is copied with the box around it. Subtrees that reach
    // outside themselves (floats, out-of-flow positioning, columns) are never reused, nor are table rows and row groups on their own;
    // see BoxTree hazards.
    //
    // One record per box describes the box's fragments in the published tree. A layout that lays the box out again replaces the
    // record; a layout that copies it (or an ancestor) leaves it, because the copy is the same. Records written during a layout
    // describe the tree being built, so that layout does not read them (Gen), and records of boxes that changed are dropped first.
    // ---------------------------------------------------------------------------------------------------------------------

    private readonly record struct MemoKey(
        double W,
        double ContentLeft,
        double ContentTop,
        double BottomEdge,
        double ContentWidth,
        double SpecH,
        double MinH,
        double MaxH,
        double RatioH,
        ushort Flags,
        int GridDepth,
        int TableDepth,
        int Depth);

    private struct MemoEntry
    {
        public bool Valid;
        public int Gen;
        public int Frag;
        public MemoKey Key;
        public double Cursor;
        public double SpecH;
        public double MinH;
        public double MaxH;
        public double RatioH;
        public double FirstBaseline;
        public double InflowEnd;
        public double InflowEndX;
        public double InflowStartX;
        public double InflowStartY;
        public double OvL;
        public double OvT;
        public double OvR;
        public double OvB;
        public double Pos;
        public double Neg;
        public bool ClearedRun;
        public ushort FlagsAdded;
        public bool PercentChild;

        // For a box that starts a formatting context: how far its floats reach, which closing it takes into its height and overflow.
        public double FloatBottom;
        public double FloatL;
        public double FloatT;
        public double FloatR;
        public double FloatB;
        public int Alone; // the layout from a change (BlockLayoutEngine.Relayout.cs) that wrote the record, 0 when a layout of the page did
    }

    private const FrameFlags MemoFlagMask = ~(FrameFlags.TopPending | FrameFlags.Cleared | FrameFlags.ClearsFloats | FrameFlags.HasContent | FrameFlags.AnyChild);

    private PagedArray<MemoEntry, Blocks128> _m = new(0);
    private int[] _log = new int[64];
    private int _logCount;
    private int _gen;
    private int _base;
    private bool _reuse;
    // Multi-column containers currently open. Their columns are cut after the whole layout, so fragments inside one are rewritten
    // by the cut and can neither be copied from an earlier layout nor recorded for one.
    private int _mcOpen;
    private bool _recording;
    private bool _memoValid;
    private double _memoIcbWidth, _memoIcbHeight;
    private BoxTree? _memoBoxes;
    private FragmentTree? _memoOut;
    private IFontProvider? _memoFonts;
    private int _memoFontVersion;
    private bool _fontsChanged;

    // The faces changed from one version of the catalog to another and the caller marks every box that can show it, so the layout before
    // stays good for the rest. The next layout has to reach every marked box: it is not one of a single subtree.
    internal void AcceptFontVersion(int before, int now)
    {
        if (_memoFontVersion == before && before != now)
        {
            _memoFontVersion = now;
            _fontsChanged = true;
        }
    }
    private int _memoEpoch;
    private FragmentTree? _scratch;
    private FragmentTree? _prevTree;
    private int _hits;
    private int _stores;

    /// <summary>How many subtrees the last layout took from the layout before it (a diagnostic for tests and tooling).</summary>
    public int ReusedSubtrees => _hits;

    private void BeginReuse(BoxTree boxes, in LayoutInput input, FragmentTree output)
    {
        bool same = _memoValid && ReferenceEquals(_memoBoxes, boxes) && _memoEpoch == boxes.Epoch && ReferenceEquals(_memoFonts, input.Fonts)
            && ReferenceEquals(_memoOut, output) && _memoFontVersion == input.Fonts.Catalog.Version;
        _memoValid = false;
        // Boxes in a vertical writing mode take their line length from the initial containing block where nothing nearer gives one (CSS Writing
        // Modes 4 section 7.3.1), which neither a record nor a kept content size says: a scroll bar of the viewport that came or went changes it.
        LayoutInput icb = ViewportAdjusted(boxes, in input);
        if (boxes.Styled.Styles.HasVertical && (icb.AvailableWidth != _memoIcbWidth || icb.AvailableHeight != _memoIcbHeight))
        {
            same = false;
        }

        _memoIcbWidth = icb.AvailableWidth;
        _memoIcbHeight = icb.AvailableHeight;
        if (_scratch is null || !ReferenceEquals(_scratch.Boxes, boxes))
        {
            _scratch = new FragmentTree(boxes);
            same = false;
        }

        // Box indices hold within an epoch, so the records of the boxes there were stay as more are added. Not where a box inside the page
        // has a scroll bar: what was measured around one is not all dropped when it goes, and starting over is what clears it.
        if (_m.Length < boxes.Count)
        {
            _m.Grow(boxes.Count + (boxes.Count / 8) + 16);
            same &= !boxes.HasBoxBars;
        }

        if (++_gen == int.MaxValue)
        {
            _m.Clear();
            _gen = 1;
            same = false;
        }

        _logCount = 0;
        _copiedOverflowCount = 0;
        BeginAsked(boxes, same);
        if (same)
        {
            // What the boxes that changed laid out to is no longer described by their records.
            for (int i = 0; i < boxes.DirtyCount; i++)
            {
                ref MemoEntry dirty = ref _m[boxes.DirtyAt(i)];
                if (_passGen == 0 || dirty.Gen != _passGen)
                {
                    dirty.Valid = false;
                }
            }
        }
        else
        {
            // Nothing from before is usable.
            _base = _gen;
            _positionedRecords.Clear();
        }

        _reuse = same;
        _recording = true;
        _mcOpen = 0;
        _prevTree = same ? output : null;
        _hits = 0;
        _stores = 0;
        _out = _scratch;
    }

    /// <summary>How the last reusing layout differs from the one before it; paint uses it to rewrite only what changed.</summary>
    internal LayoutDelta Delta { get; } = new();

    /// <summary>The tree the last layout replaced (its contents are valid until the next layout writes into it), for tests that compare the two.</summary>
    internal FragmentTree? ReplacedTree => _scratch;

    /// <summary>
    /// Drops what a later layout would reuse: the records of the layout that ran, the spare tree it writes the next one into and the inline workers' tables. The next layout
    /// is a full one and builds them again. Between layouts only.
    /// </summary>
    internal void ReleaseReuseState()
    {
        // The shaped runs of every text the page has laid out stay in the shaper's cache for the next layout; a big page keeps about a
        // kilobyte of glyph arrays per label there, on top of the copies the fragments and the display list hold.
        ((_memoFonts ?? _fonts) as Text.TextFontProvider)?.Shaper.ClearCache();
        _m.Release();
        _positionedRecords.Clear();
        _positionedRecords.TrimExcess();
        _log = new int[64];
        _logCount = 0;
        _scratch = null;
        ReleaseRelayoutState();
        _prevTree = null;
        _memoValid = false;
        _memoBoxes = null;
        _memoOut = null;
        _laidOut = null;
        _hardLines = null;
        (_inline as InlineLayoutEngine)?.ReleaseWorkers();
        _frag.ReleaseTree();
        _lastFragment = default;
    }

    private void EndReuse(BoxTree boxes, in LayoutInput input, FragmentTree output)
    {
        if (_prevTree is not null)
        {
            _scratch!.DiffAgainst(output, Delta);
        }
        else
        {
            // Nothing was taken from the layout before (boxes were added, say), but the two trees can still be paired by what they hold.
            Delta.Reset(false);
            if (output.Count > 0 && ReferenceEquals(_scratch!.Boxes, output.Boxes))
            {
                _scratch.TryMapAgainst(output, Delta);
            }
        }

        output.SwapContents(_scratch!);
        _memoBoxes = boxes;
        _memoOut = output;
        _memoFonts = input.Fonts;
        _memoFontVersion = input.Fonts.Catalog.Version;
        _memoEpoch = boxes.Epoch;
        _memoValid = true;
        _fontsChanged = false;
        _reuse = false;
        _recording = false;
        _prevTree = null;
        _out = output;
    }

    // The intrinsic sizes of a box depend on its subtree only, so those of clean boxes stay valid between layouts.
    private void PrepareIntrinsicCacheForReuse(int boxCount)
    {
        if (!_reuse)
        {
            PrepareIntrinsicCache(boxCount);
            return;
        }

        GrowIntrinsicCache(boxCount);

        // A later scrollbar pass takes a box from the pass before with what changed in it (IsStale), so the changed boxes in it are not measured again:
        // what that pass measured of them is of the boxes as they are and stays, as it does for the boxes that did not change. Dropping it here left
        // sizes that boxes were sized by looking like sizes nothing had asked for (SizesLost).
        for (int i = 0; _passGen == 0 && i < _boxes.DirtyCount; i++)
        {
            ForgetIntrinsic(_boxes.DirtyAt(i));
            ForgetSizesOfHeightTakers(_boxes, _boxes.DirtyAt(i), keep: false);
        }

        if (_passGen == 0)
        {
            ForgetStalePercentSizes(boxCount);
        }

        _isp = 0;
    }

    // Off only for the test that compares the two.
    internal static bool ReuseAcrossPasses { get; set; } = true;

    // In a later scrollbar pass, the generation of the pass before it: its records describe the boxes as they are now. 0 otherwise.
    private int _passGen;

    // A box that changed is laid out again, unless the pass before this one has just done that.
    private bool IsStale(int box) => _boxes.IsDirty(box) && (_passGen == 0 || _m[box].Gen != _passGen);

    // The records and content sizes that hold a box whose scroll bars changed in the pass just made: its own and those of the boxes
    // around it.
    private void DropRecordsAroundChangedBars(BoxTree boxes)
    {
        _passGen = _gen;
        for (int i = 0; i < _sbTouchedCount; i++)
        {
            for (int b = _sbTouched[i]; b >= 0; b = boxes.ParentOf(b))
            {
                _m[b].Valid = false;
                if (b < _lost.Length)
                {
                    // Measured, and dropped here: what was sized by it is not known any more unless this pass measures it again.
                    _lost[b] |= !double.IsNaN(_minContent[b]);
                }

                _minContent[b] = double.NaN;
                _maxContent[b] = double.NaN;
                if (b < _minInner.Length)
                {
                    _minInner[b] = double.NaN;
                    _maxInner[b] = double.NaN;
                }

                if (b < _alt.Length)
                {
                    // The sizes a grid item keeps for its other row length were measured with the bars as they were, and would come back with that length.
                    _alt[b].Held = false;
                }
            }
        }
    }

    private bool MemoEligible(Box c, in Frame nf)
    {
        return _recording
            && !_quirks
            && _mcOpen == 0
            && c.Kind == BoxKind.Container
            && !IsLineClamp(c, in c.Values)
            && c.Values.Ext.TextBoxTrim == 0
            && !IsTurned(c)
            && (c.Context is FormattingContext.Block or FormattingContext.FlowRoot or FormattingContext.Flex || (c.Context == FormattingContext.Grid && !IsSubgridBox(c))
                || (c.Context == FormattingContext.TableCell && (c.Flags & BoxTraits.RubyPart) == 0))
            && (nf.Flags & (FrameFlags.Multicol | FrameFlags.Flex | FrameFlags.Float)) == 0
            && CopiesWhole(c)
            && _gridIntrinsicMode == 0
            && _sp < 50_000;
    }

    // What a box in a vertical writing mode holds is laid out in its flow's own frame and turned into the page's axes when the flow root
    // closes (CSS Writing Modes 4 section 7.1). An earlier tree holds it turned already, so a copy would be turned a second time.
    private static bool IsTurned(Box c) => c.Values.OwnFrame != FlowFrame.HorizontalTb;

    // Positioned boxes inside the subtree are copied with it when the subtree holds their containing blocks; one whose containing block lies further out
    // is queued again (see BlockLayoutEngine.Requeue.cs). A box whose scroll bars depend on what overflows it is laid out again, since positioned boxes
    // add to that after it has closed.
    private bool CopiesWhole(Box c)
    {
        byte hazard = ReuseHazard(c);
        return hazard == 0
            || ((hazard & ~(BoxTree.HazardOutOfFlow | BoxTree.HazardLooseAbsolute)) == 0 && c.Values.OverflowX != OverflowKind.Auto && c.Values.OverflowY != OverflowKind.Auto);
    }

    // Where a positioned box stands among the boxes around it does not reach into its own layout, so only what lies in it counts.
    // A table is laid out from its containing block's width and height and its own content like any block, so the box around it takes it along;
    // only a table's own parts cannot be copied by themselves, and those are not eligible above.
    private byte ReuseHazard(Box c) => (byte)((c.Values.Position is PositionKind.Absolute or PositionKind.Fixed ? _boxes.HazardBelow(c.Index) : _boxes.HazardOf(c.Index)) & ~(BoxTree.HazardTable | BoxTree.HazardFloatWithin));

    // A subtree copied with positioned boxes in it: their overflow was added after its root closed, and the root's record holds what it had then.
    private (int Fragment, Rect Overflow)[] _copiedOverflow = new (int, Rect)[16];
    private int _copiedOverflowCount;

    // Gives the copied roots the overflow they had, and marks them so that the boxes above take it as they do from the positioned boxes themselves.
    private bool ApplyCopiedOverflow(int firstFragment)
    {
        bool any = false;
        int keep = 0;
        for (int i = 0; i < _copiedOverflowCount; i++)
        {
            (int frag, Rect ov) = _copiedOverflow[i];
            if (frag < firstFragment)
            {
                _copiedOverflow[keep++] = (frag, ov);
                continue;
            }

            _out.SetScrollableOverflow(new Fragment(_out, frag), ov);
            _dirty[frag] = 1;
            any = true;
        }

        _copiedOverflowCount = keep;
        return any;
    }

    // A subgrid takes its tracks from the grid around it, which the frame key does not describe.
    private static bool IsSubgridBox(Box c) => c.Values.GridTemplateColumns.IsSubgrid || c.Values.GridTemplateRows.IsSubgrid;

    private MemoKey KeyOf(in Frame f) => new(
        f.W,
        f.ContentLeft,
        f.ContentTop,
        f.BottomEdge,
        f.ContentWidth,
        f.SpecH,
        f.MinH,
        f.MaxH,
        f.RatioH,
        (ushort)(f.Flags & MemoFlagMask),
        _gridDepth,
        _tableDepth,
        _depth);

    /// <summary>
    /// Called when a block formatting context root has just been opened. Returns true when its children were taken from the earlier
    /// layout (so the caller skips laying them out); in any case the frame is marked so that its result is recorded when it closes.
    /// </summary>
    private bool MemoOpen(int ni, Box c)
    {
        ref Frame f = ref _frames[ni];
        f.MemoRec = false;
        f.MemoHit = false;
        if (!_recording)
        {
            return false;
        }

        if (!MemoEligible(c, in f))
        {
            // Laid out in a way the record does not describe: it must not be used for a later copy.
            DropRecord(c.Index);
            return false;
        }

        MemoKey key = KeyOf(in f);
        f.MemoKey = key;
        // A trial layout is undone, so there is nothing to record.
        f.MemoRec = _trialNesting == 0 && !_asking;
        if (_prevTree is null || IsStale(c.Index))
        {
            return false;
        }

        return MemoTake(ni, c);
    }

    /// <summary>
    /// Called with the leaf block's margin run already settled, just before its lines would be laid out. A leaf block is a block that
    /// is not a formatting context root and holds only inline content. Once the margins are settled its lines depend on its own frame
    /// alone (nothing in the formatting context is beside it, and nothing inside it floats or is positioned out of flow), so they are
    /// copied from the earlier layout like a root's children. Returns true when they were.
    /// </summary>
    private bool MemoLeafOpen(int ni, Box c)
    {
        ref Frame f = ref _frames[ni];
        if (!_recording || (f.Flags & FrameFlags.Bfc) != 0)
        {
            return false;
        }

        if (!LeafEligible(c, in f, ni))
        {
            DropRecord(c.Index);
            return false;
        }

        f.MemoKey = KeyOf(in f);
        f.MemoRec = _trialNesting == 0 && !_asking;
        if (_prevTree is null || IsStale(c.Index))
        {
            return false;
        }

        return MemoTake(ni, c);
    }

    // A small layout that is refused, or only asks, leaves the records of the page as they are.
    private void DropRecord(int box)
    {
        if (_asking || !_m[box].Valid)
        {
            return;
        }

        if (_aloneRun)
        {
            KeepRecord(box);
        }

        _m[box].Valid = false;
    }

    private bool LeafEligible(Box c, in Frame f, int ni)
    {
        if (c.Context != FormattingContext.Block
            || c.IsAnonymous
            || c.ChildLayout != ChildLayout.Inline
            || c.FirstChild.IsNull
            || (f.Flags & (FrameFlags.Cleared | FrameFlags.ClearsFloats)) != 0
            || _probeBox >= 0
            || !MemoEligible(c, in f)
            || _bsp == 0)
        {
            return false;
        }

        // Floats beside the block (or deferred until its position is known) would shorten its lines.
        ref BfcState s = ref _bfcs[_bsp - 1];
        return _floatCount == s.FloatBase && _defCount == s.DefBase && ClampFrameOf(ni) < 0;
    }

    // The records of long preformatted paragraphs (see HardLineMemo), by the index of the container box.
    private Dictionary<int, HardLineMemo>? _hardLines;

    /// <summary>
    /// The record of a long paragraph of preserved text in one text box, when this layout can read and write it: the layout is recording, not
    /// a trial or a clamp probe, and no float is beside the paragraph. The request then carries the record and, when the record describes the
    /// tree the last layout produced, that tree. A container that cannot use it loses its record, since it is laid out another way.
    /// </summary>
    private HardLineMemo? HardLinesFor(int ni, Box c, int clampFrame, ref InlineLayoutRequest req)
    {
        Box tb = c.FirstChild;
        if (tb.Kind != BoxKind.Text || !tb.NextSibling.IsNull || tb.Values.WhiteSpaceCollapse == Style.WhiteSpaceCollapseKind.Collapse || tb.Text.Length < HardLineMemo.MinLines * 2)
        {
            return null;
        }

        HardLineMemo? m = null;
        _hardLines?.TryGetValue(c.Index, out m);
        // A box laid out alone (BlockLayoutEngine.Relayout.cs) writes into a spare tree that may be given up: no record of lines is made of it or read for it.
        bool usable = _recording && !_aloneRun && _trialNesting == 0 && _mcOpen == 0 && _probeBox < 0 && clampFrame < 0 && _bsp > 0 && _inline is InlineLayoutEngine && !IsTurned(c);
        if (usable)
        {
            ref BfcState s = ref _bfcs[_bsp - 1];
            usable = _floatCount == s.FloatBase && _defCount == s.DefBase;
        }

        if (!usable)
        {
            if (m is not null)
            {
                m.Valid = false;
            }

            return null;
        }

        if (m is null)
        {
            _hardLines ??= [];
            _hardLines[c.Index] = m = new HardLineMemo();
        }

        bool reads = m.Valid && _prevTree is not null && m.Gen >= _base && m.Gen < _gen;
        req = req with { HardLines = m, PreviousTree = reads ? _prevTree : null };
        return m;
    }

    // Copies what the earlier layout made for the box's children and restores the frame values they left behind.
    private bool MemoTake(int ni, Box c)
    {
        ref Frame f = ref _frames[ni];
        ref MemoEntry e = ref _m[c.Index];
        MemoKey key = f.MemoKey;
        if (!e.Valid || e.Gen < _base || e.Gen == _gen || !e.Key.Equals(key))
        {
            return false;
        }

        FragmentTree prev = _prevTree!;
        int pf = prev.FirstFragmentOfBox(c.Index);
        if (pf < 0 || prev.BoxColumnOf(pf) != c.Index || prev.NextOfBoxOf(pf) >= 0)
        {
            return false;
        }

        byte hazard = ReuseHazard(c);
        if ((hazard & BoxTree.HazardLooseAbsolute) == 0)
        {
            _out.CopyDescendants(prev, pf, f.Frag);
        }
        else if (!CopyAndQueueAgain(ni, c, prev, pf))
        {
            return false;
        }

        _out.CopyOwnRecords(prev, pf, f.Frag);

        // Positioned boxes copied along added their overflow to the boxes around the one copied, which has to be done again. A queued one does it
        // itself, from its containing block.
        if (hazard != 0 && ((hazard & BoxTree.HazardLooseAbsolute) == 0 || _queueHeld))
        {
            if (_copiedOverflowCount == _copiedOverflow.Length)
            {
                Array.Resize(ref _copiedOverflow, _copiedOverflowCount * 2);
            }

            _copiedOverflow[_copiedOverflowCount++] = (f.Frag, prev.OverflowOf(pf));
        }

        if ((_boxes.HazardOf(c.Index) & BoxTree.HazardTable) != 0)
        {
            CarryTableRecords(prev, pf);
        }

        if ((f.Flags & FrameFlags.Bfc) != 0)
        {
            ref BfcState s = ref _bfcs[_bsp - 1];
            s.MaxBottom = e.FloatBottom;
            s.OvL = e.FloatL;
            s.OvT = e.FloatT;
            s.OvR = e.FloatR;
            s.OvB = e.FloatB;
        }

        f.MemoHit = true;
        f.PercentChild = e.PercentChild;
        f.Cursor = e.Cursor;
        // A flex container turns its height into a definite one while it closes.
        f.SpecH = e.SpecH;
        f.MinH = e.MinH;
        f.MaxH = e.MaxH;
        f.RatioH = e.RatioH;
        f.FirstBaseline = e.FirstBaseline;
        f.InflowEnd = e.InflowEnd;
        f.InflowEndX = e.InflowEndX;
        f.InflowStartX = e.InflowStartX;
        f.InflowStartY = e.InflowStartY;
        f.OvL = e.OvL;
        f.OvT = e.OvT;
        f.OvR = e.OvR;
        f.OvB = e.OvB;
        f.Flags |= (FrameFlags)e.FlagsAdded;
        f.NextChild = -1;
        _pos = e.Pos;
        _neg = e.Neg;
        _clearedRun = e.ClearedRun;
        // Nothing is reused in quirks mode, where the two runs differ.
        _firmPos = e.Pos;
        _firmNeg = e.Neg;
        _hits++;
        // The record still describes the copy.
        f.MemoRec = false;
        return true;
    }

    // What the box's children were laid out to is no longer what lies under it, so the next layout lays them out.
    private void ForgetRecord(int box)
    {
        if (box < _m.Length)
        {
            _m[box].Valid = false;
        }
    }

    private void MemoPut(int box, in MemoEntry entry)
    {
        if (_aloneRun)
        {
            KeepRecord(box);
        }

        _m[box] = entry;
        _m[box].Alone = _aloneRun ? _askStamp : 0;
        _m[box].Valid = true;
        _m[box].Gen = _gen;
        if (_logCount == _log.Length)
        {
            Array.Resize(ref _log, _log.Length * 2);
        }

        _log[_logCount++] = box;
    }

    // Called as a frame starts to close: its children are final, so what they left in the frame is what a reuse must restore.
    private void MemoClose(in Frame t)
    {
        var e = new MemoEntry
        {
            Frag = t.Frag,
            Key = t.MemoKey,
            Cursor = t.Cursor,
            SpecH = t.SpecH,
            MinH = t.MinH,
            MaxH = t.MaxH,
            RatioH = t.RatioH,
            FirstBaseline = t.FirstBaseline,
            InflowEnd = t.InflowEnd,
            InflowEndX = t.InflowEndX,
            InflowStartX = t.InflowStartX,
            InflowStartY = t.InflowStartY,
            OvL = t.OvL,
            OvT = t.OvT,
            OvR = t.OvR,
            OvB = t.OvB,
            Pos = _pos,
            Neg = _neg,
            ClearedRun = _clearedRun,
            FlagsAdded = (ushort)(t.Flags & (FrameFlags.HasContent | FrameFlags.AnyChild | FrameFlags.EndPaddingInOverflow)),
            PercentChild = t.PercentChild,
        };
        if ((t.Flags & FrameFlags.Bfc) != 0)
        {
            ref BfcState s = ref _bfcs[_bsp - 1];
            e.FloatBottom = s.MaxBottom;
            e.FloatL = s.OvL;
            e.FloatT = s.OvT;
            e.FloatR = s.OvR;
            e.FloatB = s.OvB;
        }

        MemoPut(t.Box, in e);
        _stores++;
    }

    // A trial layout was undone: records written since point at fragments that no longer exist.
    private void MemoTruncate(int fragmentCount)
    {
        while (_copiedOverflowCount > 0 && _copiedOverflow[_copiedOverflowCount - 1].Fragment >= fragmentCount)
        {
            _copiedOverflowCount--;
        }

        if (!_recording)
        {
            return;
        }

        while (_logCount > 0)
        {
            int box = _log[_logCount - 1];
            if (_m[box].Frag < fragmentCount)
            {
                break;
            }

            _m[box].Valid = false;
            _logCount--;
        }
    }
}
