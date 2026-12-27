// Layout from the change: lay out from the changed box
// upward and stop where a box hands its parent the same as before. Each stop box is laid out alone into a spare tree, taking what did not change by copy
// from the page's tree (MemoTake), and is written over its old fragments with FragmentTree.Splice / SpliceReshaped once every stop box of the change has
// come out right. This file holds the layout from the change and the records it keeps.
//
// THE CONTRACT (what a box hands outward). For a box B that is an independent formatting context, with one fragment:
//   must come out equal   border-box size; first baseline (unless nothing reads it); edges and traits; intrinsic sizes; the last line when an
//                         atomic inline around it sits on it; and the ANSWER TO EVERY QUESTION the page asked while it was sized: a flex or
//                         grid container measures an item in trial layouts under other inputs than the final one, and reads its height and baseline.
//   is carried outward    scrollable overflow: folded into each ancestor until one comes out bit-equal or clips it;
//                         an absolutely positioned box in B whose containing block lies above: placed again against that block as it stands;
//                         what it adds to that block's overflow must be inside its padding box or be the same as before.
//   stays inside          floats (B contains them), fixed boxes (the initial containing block does not change), margins, scroll bars of boxes in B.
//   falls back            see Why.

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Threading;
using OneRender.Style;
using OneRender.Tree;

namespace OneRender.Layout;

public sealed partial class BlockLayoutEngine
{
    /// <summary>Why a layout from the change was not used.</summary>
    internal enum Why : byte
    {
        None,
        NoStopBox,          // no box that can be laid out alone lies above the change
        Anchors,            // an anchor name, a top-layer box or a long paragraph record in the box
        NoFragment,         // the box has none, or several
        Inputs,             // the replayed frame did not come out as recorded
        Bars,               // a scroll container in the box gains or loses bars
        Size,
        Baseline,
        LastLine,
        Edges,
        Collapse,           // a transformed block gains or loses all its content
        Intrinsic,
        Answer,             // a trial layout of the box gives another height or baseline than the page was told, and the parent cannot be asked again
        AnswerMatters,      // asked again with the new answer, the parent sizes or places something else
        TooManyQuestions,
        OuterAbsolute,      // an absolutely positioned box adds something else to a containing block outside
        OuterAbsoluteKind,  // one this version does not place (anchored, grid area, inline containing block)
        Shape,              // the fragments cannot be written over the old ones
        OverflowFloat,      // the overflow to carry goes through a float, an absolute box, a line, a scroll container ...
        OverflowAbsolute,
        OverflowLine,
        OverflowScroller,
        OverflowRoot,
        OverflowOthers,     // the box held the ancestor's edge and what else reaches there is not known
        OverflowRule,       // the fold does not give the rectangle the ancestor has
        OverflowRounding,
        BaselineRule,       // which child a box above takes its baseline from is not known
        OverflowTransform,  // the overflow to carry is of a transformed box, and a pass over the page moves only a part of it
        ShapeSeveral,       // several stop boxes, and one of them came out with other fragments than it had (the painter takes one reshaped box per layout)
        Dearer,             // laying the box out alone costs more than laying out the page (CheaperAlone)
        Count,
    }

    // ---- what each independent box was asked, and what it answered ----

    // The inputs of the box's final layout, and the head of its list of trial layouts.
    private struct AskedRec
    {
        public int Stamp;
        public bool Final;
        public byte Mode;
        public int Count;
        public int Ask;
        public double W;
        public double H;
        public MemoKey Key;
    }

    // One trial layout: never changed once written, so an undone run only has to put the records' heads back.
    private struct AskRec
    {
        public int Next;
        public bool Trial;
        public byte Mode;

        // Whether the container that asked keeps the box's own answer in its table of measurements, under the key below: the one it was stored under last.
        public bool Kept;

        // The question's number, never given twice: the answers in the table of measurements name the question they answer by it (FlexMemo.Ask).
        public long Id;
        public double W;
        public double H;
        public double Height;
        public double Baseline;
        public MemoKey Key;
        public double KeepW, KeepH, KeepCW, KeepCH, KeepX, KeepY;
    }

    // The question answered last, for the container that is about to put the answer into its table.
    private int _lastAsk = -1;
    private int _lastAskBox = -1;

    private const int MaxAsks = 12;
    private const int MaxClimb = 3;
    private const int MaxPlaces = 512;

    // The records are kept for the boxes that were ever opened as an independent box, a part of a page's boxes: per box only the place of its record.
    private int[] _askedAt = [];
    private AskedRec[] _askedRecs = new AskedRec[8];
    private int _askedCount;

    private bool HasAsked(int box) => box < _askedAt.Length && _askedAt[box] != 0;

    // What the box was asked; nothing for a box without a record.
    private AskedRec AskedOf(int box) => box < _askedAt.Length && _askedAt[box] != 0 ? _askedRecs[_askedAt[box] - 1] : default;

    // The box's record, made when it has none. The reference holds until the next record is made.
    private ref AskedRec AskedSlot(int box)
    {
        if (_askedAt[box] == 0)
        {
            if (_askedCount == _askedRecs.Length)
            {
                Array.Resize(ref _askedRecs, _askedCount * 2);
            }

            _askedRecs[_askedCount] = default;
            _askedAt[box] = ++_askedCount;
        }

        return ref _askedRecs[_askedAt[box] - 1];
    }

    private AskRec[] _asks = new AskRec[16];
    private int _askTop;
    private long _askId;
    private int _askStamp = 1;
    private int _measureNesting;
    private bool _askOff;
    private (int Box, AskedRec Was)[] _askUndo = new (int, AskedRec)[8];
    private int _askUndoCount;

    private void BeginAsked(BoxTree boxes, bool same)
    {
        _askOff = false;
        _askStamp++;
        _askUndoCount = 0;
        LastStops = 0;
        _lastAsk = -1;
        if (_askedAt.Length < boxes.Count)
        {
            Array.Resize(ref _askedAt, boxes.Count + (boxes.Count / 4) + 64);
        }

        if (_keepMeasures)
        {
            // Another scroll bar pass: what the pass before measured of these boxes stays in the flex and grid tables (KeepMeasures) and is not asked again, so the
            // questions stay too. A pass that takes subtrees from the pass before does not open the boxes in them, so their final records stay as well; a
            // dirty box that is opened again drops its questions at the first touch.
            for (int b = 0; b < _askedAt.Length; b++)
            {
                if (_askedAt[b] == 0)
                {
                    continue;
                }

                if (b >= boxes.Count || _memoKill[b] == _memoGen || (!same && boxes.IsDirty(b)))
                {
                    _askedRecs[_askedAt[b] - 1] = default;
                }
                else if (!same)
                {
                    _askedRecs[_askedAt[b] - 1].Final = false;
                }
            }
        }
        else if (!same)
        {
            Array.Clear(_askedAt);
            _askedCount = 0;
            _askTop = 0;
            _askLive = 0;
        }
        else if (_askTop > 1024 + (2 * _askLive))
        {
            // The list holds more dropped entries than live ones: it stays within about twice what the page's boxes were asked.
            CompactAsks();
        }
    }

    // The list written anew without the entries no record points to any more, into the array the compaction before left: once both have the
    // size the page needs, compacting allocates nothing.
    private AskRec[]? _asksSpare;

    private void CompactAsks()
    {
        AskRec[] fresh = _asksSpare is { } spare && spare.Length >= _asks.Length ? spare : new AskRec[_asks.Length];
        int n = 0;
        for (int b = 0; b < _askedCount; b++)
        {
            int head = -1;
            for (int a = _askedRecs[b].Count == 0 ? -1 : _askedRecs[b].Ask; a >= 0; a = _asks[a].Next)
            {
                if (n == fresh.Length)
                {
                    Array.Resize(ref fresh, n * 2);
                }

                fresh[n] = _asks[a];
                fresh[n].Next = head;
                head = n++;
            }

            _askedRecs[b].Ask = head;
        }

        _asksSpare = _asks;
        _asks = fresh;
        _askTop = n;
        _askLive = n;
    }

    // How many entries the list had after its last compaction.
    private int _askLive;

    // An independent box has been opened: its frame holds everything its inside depends on.
    private void NoteAsked(int ni, Box c, double w, double h)
    {
        ref Frame f = ref _frames[ni];
        f.Asked = false;
        if (_askOff || (_shallowRoot >= 0 && c.Index != _shallowRoot) || c.Index >= _askedAt.Length || c.Kind != BoxKind.Container
            || c.Context is not (FormattingContext.Block or FormattingContext.FlowRoot or FormattingContext.Flex or FormattingContext.Grid))
        {
            return;
        }

        f.Asked = true;
        f.AskW = w;
        f.AskH = h;
        f.AskKey = KeyOf(in f);
        ref AskedRec r = ref TouchAsked(c.Index);
        if (_trialNesting == 0 && _measureNesting == 0)
        {
            r.Final = true;
            r.Mode = (byte)_gridIntrinsicMode;
            r.W = w;
            r.H = h;
            r.Key = f.AskKey;
        }
    }

    // The record of a box this layout comes to; at the first touch what a changed box answered before is dropped.
    private ref AskedRec TouchAsked(int box)
    {
        ref AskedRec r = ref AskedSlot(box);
        if (r.Stamp != _askStamp)
        {
            if (_aloneRun)
            {
                if (_askUndoCount == _askUndo.Length)
                {
                    Array.Resize(ref _askUndo, _askUndoCount * 2);
                }

                _askUndo[_askUndoCount++] = (box, r);
            }

            if (_boxes.IsDirty(box) || r.Count == 0)
            {
                // What it answered before no longer holds, and nothing that asked is copied from the layout before.
                r.Ask = -1;
                r.Count = 0;
                r.Final = false;
            }

            r.Stamp = _askStamp;
        }

        return ref r;
    }

    private int AddAsk(in AskRec q)
    {
        if (_askTop == _asks.Length)
        {
            Array.Resize(ref _asks, _askTop * 2);
        }

        _asks[_askTop] = q;
        _asks[_askTop].Id = ++_askId;
        return _askTop++;
    }

    // A box is laid out as part of its container: what was recorded when it (or another box that had its number) stood alone no longer says anything.
    private void NoteNotAlone(int box)
    {
        if (!_askOff && _shallowRoot < 0 && AskedOf(box).Final)
        {
            if (_aloneRun)
            {
                if (_askUndoCount == _askUndo.Length)
                {
                    Array.Resize(ref _askUndo, _askUndoCount * 2);
                }

                _askUndo[_askUndoCount++] = (box, AskedOf(box));
            }

            AskedSlot(box) = default;
        }
    }

    // It has closed: in a trial or a measurement, what the page reads of it is its height and its first baseline.
    private void NoteAnswer(in Frame t, double height)
    {
        if (_trialNesting == 0 && _measureNesting == 0)
        {
            return;
        }

        ref AskedRec r = ref AskedSlot(t.Box);
        bool trial = _trialNesting > 0;
        byte mode = (byte)_gridIntrinsicMode;
        for (int a = r.Count == 0 ? -1 : r.Ask; a >= 0; a = _asks[a].Next)
        {
            ref AskRec q = ref _asks[a];
            if (q.Trial == trial && q.Mode == mode && Bits(q.W) == Bits(t.AskW) && Bits(q.H) == Bits(t.AskH) && q.Key.Equals(t.AskKey))
            {
                if (q.Height == height && Bits(q.Baseline) == Bits(t.FirstBaseline))
                {
                    (_lastAsk, _lastAskBox) = (a, t.Box);
                    return;
                }

                // Asked before in this layout and answered otherwise (two changed items of one container): only the last answer stands.
                DropAsk(ref r, a);
                break;
            }
        }

        r.Ask = AddAsk(new AskRec { Next = r.Count == 0 ? -1 : r.Ask, Trial = trial, Mode = mode, W = t.AskW, H = t.AskH, Height = height, Baseline = t.FirstBaseline, Key = t.AskKey });
        r.Count++;
        (_lastAsk, _lastAskBox) = (r.Ask, t.Box);
    }

    // Whether the record of the box holds the question the table of measurements (MemoStore) has this answer to. The table outlives the records: a layout that notes
    // nothing measures boxes too, and an attempt that is undone takes its questions back and not its measurements. A box whose container found such an answer would
    // look like one that was never asked, and a change in it would be taken for one that changes nothing outside. A box no record is made for (NoteAsked) needs none.
    // One question can stand behind several answers: a grid measures an item before and after its row has a length, a container is laid out at one width and then
    // another, and the item is asked the same each time. So each answer names its question; the question only remembers where its answer was put last.
    private bool QuestionNoted(in FlexMemo m)
    {
        if (_askOff || _shallowRoot >= 0 || m.Box >= _askedAt.Length || _boxes.Make(m.Box) is not { Kind: BoxKind.Container, Context: FormattingContext.Block or FormattingContext.FlowRoot or FormattingContext.Flex or FormattingContext.Grid })
        {
            return true;
        }

        AskedRec r = AskedOf(m.Box);
        for (int a = r.Count == 0 || m.Ask == 0 ? -1 : r.Ask; a >= 0; a = _asks[a].Next)
        {
            if (_asks[a].Id == m.Ask)
            {
                return true;
            }
        }

        return false;
    }

    // The list without entry `gone`, copied up to it: the entries themselves are shared with what an undo puts back.
    private void DropAsk(ref AskedRec r, int gone)
    {
        int keep = _asks[gone].Next, a = r.Ask, last = -1;
        r.Ask = keep;
        for (; a != gone; a = _asks[a].Next)
        {
            if (_askTop == _asks.Length)
            {
                Array.Resize(ref _asks, _askTop * 2);
            }

            _asks[_askTop] = _asks[a];
            _asks[_askTop].Next = keep;
            if (last < 0)
            {
                r.Ask = _askTop;
            }
            else
            {
                _asks[last].Next = _askTop;
            }

            last = _askTop++;
        }

        r.Count--;
    }

    // What the page was told by the layout before, whatever has been noted since this one began.
    private AskedRec AskedBefore(int box)
    {
        for (int i = 0; i < _askUndoCount; i++)
        {
            if (_askUndo[i].Box == box)
            {
                return _askUndo[i].Was;
            }
        }

        return AskedOf(box);
    }

    // An attempt was given up and a box around it is laid out instead, which finds the answers of the attempt in the table of measurements. So the questions stay noted:
    // they are what these boxes answer now. Only the inputs of a final layout that did not take place go, and the records of the fragments that were cut away.
    private void AttemptGivenUp(int asks, int memos)
    {
        while (_memoUndoCount > memos)
        {
            (int b, MemoEntry was) = _memoUndo[--_memoUndoCount];
            _m[b] = was;
        }

        for (int i = asks; i < _askUndoCount; i++)
        {
            (int box, AskedRec was) = _askUndo[i];
            ref AskedRec r = ref AskedSlot(box);
            (r.Final, r.Mode, r.W, r.H, r.Key) = (was.Final && !_boxes.IsDirty(box), was.Mode, was.W, was.H, was.Key);
        }
    }

    // Puts the records back as they were when the two undo lists had these lengths.
    private void UndoRecords(int asks, int memos)
    {
        while (_memoUndoCount > memos)
        {
            (int b, MemoEntry was) = _memoUndo[--_memoUndoCount];
            _m[b] = was;
        }

        while (_askUndoCount > asks)
        {
            (int box, AskedRec was) = _askUndo[--_askUndoCount];
            AskedSlot(box) = was;
        }
    }

    // The boxes that changed were laid out by a path that keeps no such records.
    private void ForgetAsked(BoxTree boxes, int dirty)
    {
        for (int i = 0; i < dirty; i++)
        {
            int b = boxes.DirtyAt(i);
            if (HasAsked(b))
            {
                AskedSlot(b) = default;
            }
        }
    }

    // ---- laying one box out again at inputs it had ----

    private bool _aloneRun;
    private int _aloneRoot;
    private double _seedX, _seedY;
    private bool _replaying, _replayHeld;
    private MemoKey _replayKey;
    private int _outerCb = -1;
    private double _outerCbX, _outerCbY, _outerCbW, _outerCbH;
    private bool _outerCbRtl;

    // The box's own style and what lies around it are what they were, so its frame is; what the parent alone knew is taken from the record.
    private void TakeReplayedInputs(ref Frame f)
    {
        const FrameFlags Own = MemoFlagMask & ~(FrameFlags.Float | FrameFlags.PercentHeightIndefinite);
        _replaying = false;
        MemoKey k = _replayKey;

        _replayHeld = f.W == k.W && f.ContentLeft == k.ContentLeft && f.ContentTop == k.ContentTop && f.BottomEdge == k.BottomEdge && f.ContentWidth == k.ContentWidth
            && (f.Flags & Own) == ((FrameFlags)k.Flags & Own);
        f.SpecH = k.SpecH;
        f.MinH = k.MinH;
        f.MaxH = k.MaxH;
        f.RatioH = k.RatioH;
        f.Flags |= (FrameFlags)k.Flags & FrameFlags.PercentHeightIndefinite;
    }

    // The box and what it holds are laid out into the spare tree `into`, from its fragment 0.
    private Fragment Replay(Box b, FragmentTree into, in MemoKey key, double w, double h, byte mode, bool trial, bool measure)
    {
        into.Clear();
        _out = into;
        _absCount = 0;
        _copiedOverflowCount = 0;
        _sp = 0;
        StrutClear();
        _bsp = 0;
        _floatCount = _shapeCount = _liveCount = _defCount = 0;
        _shapeRows = 0;
        _fxCount = _itemTop = _lineTop = 0;
        _shrinkNext = false;
        _depth = key.Depth - 1;
        _gridDepth = key.GridDepth;
        _tableDepth = key.TableDepth;
        _gridIntrinsicMode = mode;
        _trialNesting = trial ? 1 : 0;
        _measureNesting = measure ? 1 : 0;
        _replayKey = key;
        _replaying = true;
        _replayHeld = false;
        _absForce = true;
        _absW = key.W;
        _absMl = _absMr = 0;
        _absH = key.SpecH;
        Fragment r = RunIndependent(b, default, w, h, out _);
        _absForce = false;
        _replaying = false;
        _trialNesting = 0;
        _measureNesting = 0;
        _gridIntrinsicMode = 0;
        return r;
    }

    // ---- the stop box ----

    // A box that can be laid out alone: an independent formatting context the last layout recorded the inputs of. Whether its size follows its content does
    // not matter: it is laid out at the inputs it had and has to come out the same.
    private bool IsStopBox(BoxTree boxes, int box)
    {
        if (box <= 0 || box >= _askedAt.Length || box == _vpSource || !AskedBefore(box).Final)
        {
            return false;
        }

        Box c = boxes.Make(box);
        if (c.Kind != BoxKind.Container
            || c.Context is not (FormattingContext.Block or FormattingContext.FlowRoot or FormattingContext.Flex or FormattingContext.Grid)
            || (c.Flags & (BoxTraits.Continuation | BoxTraits.UnsplitBlockInInline | BoxTraits.CombinedText | BoxTraits.OutsideMarker)) != 0
            || !c.NextPiece.IsNull || (boxes.HazardOf(box) & (BoxTree.HazardColumns | BoxTree.HazardTable | BoxTree.HazardForeign)) != 0)
        {
            // Columns and tables are cut and sized by passes of their own. The foreignObject content of an svg is placed once the page is laid out
            // (ResolveForeignObjects), which a box laid out alone does not get.
            return false;
        }

        ref readonly ComputedValues v = ref c.Values;
        return v.OwnFrame == FlowFrame.HorizontalTb && v.Frame == v.OwnFrame && !v.IsMulticol && !IsLineClamp(c, in v) && !IsSubgridBox(c)
            && v.Ext.TextBoxTrim == 0 && !MarginTrimApplies(c, in v) && v.ContentVisibility == ContentVisibilityKind.Visible && v.AnchorData is null && v.TopLayerOrder == 0
            && StandsPlainly(c.Parent);
    }

    // As PlainlyFramed, and nothing above reads into the box: a marker beside its first line, a trimmed margin.
    private static bool StandsPlainly(Box parent)
    {
        for (Box a = parent; !a.IsNull; a = a.Parent)
        {
            if (a.Kind != BoxKind.Container)
            {
                continue;
            }

            ref readonly ComputedValues av = ref a.Values;
            if (av.IsMulticol || av.OwnFrame != FlowFrame.HorizontalTb || a.Context >= FormattingContext.Table || av.ContentVisibility != ContentVisibilityKind.Visible || IsLineClamp(a, in av)
                || av.Ext.TextBoxTrim != 0 || av.Ext.MarginTrim != 0
                || ((a.Flags & BoxTraits.ListItem) != 0 && !a.FirstChild.IsNull && a.FirstChild.Kind == BoxKind.Marker))
            {
                return false;
            }
        }

        return true;
    }

    private struct Stop
    {
        public int Box;
        public int Climbed;
        public bool Done;
        public int Dst;          // its fragment in the page's tree
        public FragmentTree Mini; // what it was laid out to, from fragment 0
        public bool Reshaped;     // other fragments than it had: written with SpliceReshaped
    }

    // The spare trees of the stop boxes of one layout: nothing is written to the page until all have come out right, so each done one keeps its own.
    private readonly List<FragmentTree> _miniPool = [];

    /// <summary>How many spare fragment trees the engine holds for laying out one box alone (a diagnostic for tests): none until a change is laid out that way.</summary>
    internal int SpareTrees
    {
        get
        {
            int n = _miniPool.Count + (_askTree is null ? 0 : 1);
            return _mini is null || _miniPool.Contains(_mini) ? n : n + 1;
        }
    }

    // Lets go of what a layout from a change keeps between layouts: the spare trees and the records of what each box was asked. The layout after it
    // is of the whole page and makes the records again; the trees come back with the first box that is laid out alone.
    private void ReleaseRelayoutState()
    {
        _miniPool.Clear();
        _mini = null;
        _aloneMini = null;
        _askTree = null;
        Array.Clear(_stops);
        _stopCount = 0;
        _askedAt = [];
        _askedRecs = new AskedRec[8];
        _askedCount = 0;
        _asks = new AskRec[16];
        _asksSpare = null;
        _askTop = 0;
        _askLive = 0;
        _lastAsk = -1;
        _askUndo = new (int, AskedRec)[8];
        _askUndoCount = 0;
        _memoUndo = new (int, MemoEntry)[8];
        _memoUndoCount = 0;
        _keptSizes = new KeptSizes[32];
        _keptSizesCount = 0;
        _clearedAt = [];
    }

    private FragmentTree MiniFor(BoxTree boxes)
    {
        if (_miniPool.Count > 0 && !ReferenceEquals(_miniPool[0].Boxes, boxes))
        {
            _miniPool.Clear();
        }

        if (_miniPool.Count == 0)
        {
            // The first is the spare tree the library's own contained layout uses (BeginMiniRun): the two never run at the same time.
            _mini = _mini is { } own && ReferenceEquals(own.Boxes, boxes) ? own : new FragmentTree(boxes);
            _miniPool.Add(_mini);
        }

        foreach (FragmentTree t in _miniPool)
        {
            bool held = false;
            for (int i = 0; i < _stopCount && !held; i++)
            {
                held = _stops[i].Done && ReferenceEquals(_stops[i].Mini, t);
            }

            if (!held)
            {
                return t;
            }
        }

        var fresh = new FragmentTree(boxes);
        _miniPool.Add(fresh);
        return fresh;
    }

    private Stop[] _stops = new Stop[8];
    private int _stopCount;
    private bool _absorbed; // a stop box that was done lies in one added since
    private FragmentTree? _askTree;
    private Why _why;
    internal Why LastWhy => _why;
    internal int LastStops { get; private set; }

    /// <summary>True when the last layout from the change gave the boxes above the overflow they had before the layout before it (TakesBack).</summary>
    internal bool LastTookBack { get; private set; }
    internal int LastRuns { get; private set; }

    private bool Fail(Why why, int at = -1)
    {
        _why = why;
        _whyAt = at;
        return false;
    }

    // The box that was in the way.
    private int _whyAt = -1;

    /// <summary>
    /// Lays out only the boxes the change is in, each the lowest independent box that hands its parent what it did, and writes them into the page's fragments.
    /// False, having changed nothing the next layout depends on, when some change reaches the page or cannot be judged.
    /// </summary>
    private bool LayoutFromChange(BoxTree boxes, in LayoutInput input, FragmentTree output, CancellationToken cancellationToken)
    {
        LastStops = LastRuns = LastShallow = 0;
        LastTookBack = false;
        _why = Why.None;
        if (_askedAt.Length < boxes.Count)
        {
            // Boxes were added since the last layout of the page: the new ones have no record, so none of them is a stop box.
            Array.Resize(ref _askedAt, boxes.Count + (boxes.Count / 4) + 64);
        }

        _boxes = boxes;
        _fonts = input.Fonts;
        _token = cancellationToken;
        _out = output;
        BeginPositioning(boxes, in input);
        if (_quirks)
        {
            return Fail(Why.NoStopBox);
        }

        _askUndoCount = _memoUndoCount = _keptSizesCount = 0;

        // One stop box per changed place; a box inside another one's stop box goes with it.
        _stopCount = 0;
        for (int i = 0, places = 0; i < boxes.DirtyCount; i++)
        {
            int o = boxes.DirtyAt(i);
            byte change = boxes.ChangeOf(o);
            if (change == 0 || LeftTheTree(boxes, o))
            {
                continue;
            }

            if (++places > MaxPlaces || !AddStop(boxes, change == 1 ? o : boxes.ParentOf(o), 0))
            {
                return Fail(Why.NoStopBox, o);
            }
        }

        if (_stopCount == 0)
        {
            return Fail(Why.NoStopBox);
        }

        if (_gen >= int.MaxValue - 1)
        {
            return Fail(Why.NoFragment);
        }

        // Each is laid out alone into a spare tree of its own, and nothing of the page is written until all have come out right.
        // Records written by this layout describe what it lays out: _gen tells them from those that can be taken from.
        _askStamp++;
        _gen++;
        bool ok = true, written = false;
        try
        {
            for (int i = 0; i < _stopCount; i++)
            {
                if (_stops[i].Done)
                {
                    continue;
                }

                LastRuns++;
                int asks = _askUndoCount, memos = _memoUndoCount;
                if (LayoutStop(boxes, in input, output, i))
                {
                    _stops[i].Done = true;
                    continue;
                }

                ForgetWantedBars();
                AttemptGivenUp(asks, memos);
                // What the box hands outward changed: the next independent box above it takes the change. Anything else would not come out better there,
                // and a box that is dearer alone than the page lies in boxes that are dearer still.
                int climbed = _stops[i].Climbed + 1;
                _absorbed = false;
                if (_why is Why.Anchors or Why.Bars or Why.Inputs or Why.Dearer || climbed > MaxClimb || !AddStop(boxes, boxes.ParentOf(_stops[i].Box), climbed))
                {
                    ok = false;
                    break;
                }

                if (_absorbed)
                {
                    // It holds one that was done: all of them again, from the records of the page.
                    AttemptGivenUp(0, 0);
                    for (int k = 0; k < _stopCount; k++)
                    {
                        _stops[k].Done = false;
                    }
                }

                i = -1;
            }

            EndAlone(output);
            if (ok && OneReshapedAtMost() && PlanOverflow(boxes, output) && PlanBaselines(boxes, output))
            {
                WriteStops(boxes, output);
                written = true;
            }
        }
        finally
        {
            if (!written)
            {
                EndAlone(output);
                UndoRecords(0, 0);
                RestoreSizes();
            }
        }

        if (!written)
        {
            return false;
        }

        LastStops = _stopCount;
        return true;
    }

    // For now several stop boxes are written as one layout only when every one of them keeps its shape. The painter takes one reshaped box per
    // layout (LayoutDelta.ReshapeRoot), and a box number freed below one reshaped box may be given to a new box below another.
    private bool OneReshapedAtMost()
    {
        for (int i = 0; _stopCount > 1 && i < _stopCount; i++)
        {
            if (_stops[i].Reshaped)
            {
                return Fail(Why.ShapeSeveral, _stops[i].Box);
            }
        }

        return true;
    }

    // The lowest box from `from` up that can be laid out alone, unless one that holds it is there already; the ones it holds are dropped.
    private bool AddStop(BoxTree boxes, int from, int climbed)
    {
        int stop = -1;
        for (int p = from; p > 0; p = boxes.ParentOf(p))
        {
            if (IsStopBox(boxes, p))
            {
                stop = p;
                break;
            }
        }

        if (stop < 0)
        {
            return false;
        }

        for (int i = 0; i < _stopCount; i++)
        {
            if (IsAtOrBelow(boxes, stop, _stops[i].Box))
            {
                return true;
            }
        }

        int keep = 0;
        for (int i = 0; i < _stopCount; i++)
        {
            if (!IsAtOrBelow(boxes, _stops[i].Box, stop))
            {
                _stops[keep++] = _stops[i];
            }
            else
            {
                _absorbed |= _stops[i].Done;
            }
        }

        _stopCount = keep;
        if (_stopCount == _stops.Length)
        {
            Array.Resize(ref _stops, _stopCount * 2);
        }

        _stops[_stopCount++] = new Stop { Box = stop, Climbed = climbed };
        return true;
    }

    // The state of a layout pass of one box into a spare tree: it takes what did not change by copy from the page as it stands, as a pass over the page does (BeginReuse).
    private void BeginAlone(BoxTree boxes, in LayoutInput input, int root, FragmentTree output, FragmentTree mini)
    {
        _inMiniRun = true;
        _aloneRun = true;
        _aloneRoot = root;
        _askOff = false;
        _recording = true;
        _reuse = true;
        _prevTree = output;
        _logCount = 0;
        _mcOpen = 0;
        _copiedOverflowCount = 0;
        _counter = 0;
        _depthReported = false;
        _tableDepthReported = false;
        _tcActive = false;
        ScrollbarsBegin(boxes, in input);
        ScrollbarsBeginPass(boxes, 0);
        bool pctKnown = _pctReady && _pctBlock.Length > 0;
        PrepareFlex(boxes.Count, again: _flexStamp == _askStamp);
        _flexStamp = _askStamp;
        if (pctKnown)
        {
            RefreshPctBlock(boxes, root);
        }

        if (_clearedAt.Length < boxes.Count)
        {
            Array.Resize(ref _clearedAt, boxes.Count + (boxes.Count / 4) + 64);
        }

        for (int i = 0; i < boxes.DirtyCount; i++)
        {
            int d = boxes.DirtyAt(i);
            if ((!_m[d].Valid && _clearedAt[d] == _askStamp) || !IsAtOrBelow(boxes, d, root))
            {
                continue;
            }

            if (_m[d].Valid)
            {
                // What the boxes that changed laid out to is no longer described by their records.
                KeepRecord(d);
                _m[d].Valid = false;
            }

            if (_clearedAt[d] != _askStamp)
            {
                // Once in this layout: what an attempt that was undone has measured since is as good as before.
                _clearedAt[d] = _askStamp;
                KeepSizes(d);
                ForgetIntrinsic(d);
                ForgetSizesOfHeightTakers(boxes, d, keep: true);
            }
        }

        _isp = 0;

        mini.Clear();
        _aloneMini = mini;
        _out = mini;
        LayoutInput icb = ViewportAdjusted(boxes, in input);
        BeginPositioning(boxes, in icb);
    }

    private FragmentTree? _aloneMini;

    private int _flexStamp;
    private int[] _clearedAt = [];

    // The intrinsic sizes the changed boxes had, put back when nothing came of this layout: the small layouts tried after it (LayoutContained, TryLayoutShifted) compare with
    // them, and take a size that is not there for one nothing was sized by.
    private struct KeptSizes
    {
        public int Box;
        public bool Lost;
        public double Min, Max, InnerMin, InnerMax, TextMin, TextMax, Row;
        public ItemSizes Alt;
    }

    private KeptSizes[] _keptSizes = new KeptSizes[32];
    private int _keptSizesCount;

    private void KeepSizes(int box)
    {
        if (_keptSizesCount == _keptSizes.Length)
        {
            Array.Resize(ref _keptSizes, _keptSizesCount * 2);
        }

        bool inner = box < _minInner.Length, item = box < _alt.Length;
        _keptSizes[_keptSizesCount++] = new KeptSizes
        {
            Box = box, Lost = item && _lost[box], Min = _minContent[box], Max = _maxContent[box], InnerMin = inner ? _minInner[box] : double.NaN, InnerMax = inner ? _maxInner[box] : double.NaN,
            TextMin = _textMin[box], TextMax = _textMax[box], Row = box < _gridRowLength.Length ? _gridRowLength[box] : double.NaN, Alt = item ? _alt[box] : default,
        };
    }

    private void RestoreSizes()
    {
        while (_keptSizesCount > 0)
        {
            ref KeptSizes k = ref _keptSizes[--_keptSizesCount];
            int box = k.Box;
            (_minContent[box], _maxContent[box], _textMin[box], _textMax[box]) = (k.Min, k.Max, k.TextMin, k.TextMax);
            if (box < _minInner.Length)
            {
                (_minInner[box], _maxInner[box]) = (k.InnerMin, k.InnerMax);
            }

            if (box < _gridRowLength.Length)
            {
                _gridRowLength[box] = k.Row;
            }

            if (box < _alt.Length)
            {
                (_alt[box], _lost[box]) = (k.Alt, k.Lost);
            }
        }
    }

    // It was measured, and what came out was dropped since: whether something was sized by it is not known.
    private bool SizesLost(int box) => double.IsNaN(_minContent[box]) && box < _lost.Length && _lost[box];

    // ComputePctBlock for the boxes below one that changed: the others have what they had, and every new box is one that changed.
    private void RefreshPctBlock(BoxTree boxes, int root)
    {
        if (_pctBlock.Length < boxes.Count)
        {
            Array.Resize(ref _pctBlock, Math.Max(boxes.Count, _pctBlock.Length * 2));
        }

        for (int i = 0; i < boxes.DirtyCount; i++)
        {
            int d = boxes.DirtyAt(i);
            if (!IsAtOrBelow(boxes, d, root))
            {
                continue;
            }

            Box b = boxes.Make(d);
            bool reads = b.Kind is BoxKind.Container or BoxKind.Replaced && ReadsBlockPercent(in b.Values);
            for (int c = boxes.FirstChildOf(d); c >= 0 && !reads; c = boxes.NextSiblingOf(c))
            {
                reads = !boxes.IsDirty(c) && _pctBlock[c];
            }

            _pctBlock[d] = reads;
        }

        // Upward, also out of the box: one above may keep a flag nothing below it sets any more, and its measurements are then kept apart by height for nothing.
        for (int i = 0; i < boxes.DirtyCount; i++)
        {
            int d = boxes.DirtyAt(i);
            if (_pctBlock[d] && IsAtOrBelow(boxes, d, root))
            {
                for (int p = boxes.ParentOf(d); p >= 0 && !_pctBlock[p]; p = boxes.ParentOf(p))
                {
                    _pctBlock[p] = true;
                }
            }
        }

        _pctReady = true;
    }

    private void EndAlone(FragmentTree output)
    {
        _aloneRun = false;
        _outerCb = -1;
        _seedX = _seedY = 0;
        _absForce = false;
        _askOff = true;
        _out = output;
        _prevTree = null;
        _lastAsk = -1;
        _reuse = false;
        _recording = false;
    }

    private bool LayoutStop(BoxTree boxes, in LayoutInput input, FragmentTree output, int si)
    {
        Box b = boxes.Make(_stops[si].Box);
        int dst = output.FirstFragmentOfBox(b.Index);
        if (dst < 0 || output.NextOfBoxOf(dst) >= 0 || (FragmentKind)output.KindOf(dst) != FragmentKind.Box || output.BoxOf(dst) != b.Index || output.ParentOf(dst) < 0)
        {
            return Fail(Why.NoFragment);
        }

        // First, since the other checks walk the box as well: a box that is left to the page is the largest there is.
        AskedRec asked = AskedBefore(b.Index);
        if (!CheaperAlone(boxes, b.Index, in asked))
        {
            return Fail(Why.Dearer);
        }

        if (!SubtreeAllowsContainment(boxes, b))
        {
            return Fail(Why.Anchors);
        }

        if (asked.Count > MaxAsks)
        {
            return Fail(Why.TooManyQuestions);
        }

        // What the box measured before; the layout below must reproduce it.
        Rect oldBox = output.BorderBoxOf(dst);
        double oldBaseline = output.BaselineOf(dst);
        bool unread = SitsOnItsLineByTheBaselineOfItsText(b) || !BaselineRead(b);
        double oldMin = _minContent[b.Index], oldMax = _maxContent[b.Index];
        double oldInnerMin = b.Index < _minInner.Length ? _minInner[b.Index] : double.NaN, oldInnerMax = b.Index < _maxInner.Length ? _maxInner[b.Index] : double.NaN;
        for (Box a = b.Parent; !a.IsNull; a = a.Parent)
        {
            EnterItem(a.Index);
        }

        ItemSizes alt = b.Index < _alt.Length ? _alt[b.Index] : default;
        if (SizesLost(b.Index))
        {
            return Fail(Why.Intrinsic);
        }

        double rowLength = b.Index < _gridRowLength.Length ? _gridRowLength[b.Index] : double.NaN;

        FragmentTree mini = MiniFor(boxes);
        BeginAlone(boxes, in input, b.Index, output, mini);
        if (b.Index < _gridRowLength.Length)
        {
            // The grid around the box gave it this; it is an input.
            _gridRowLength[b.Index] = rowLength;
        }

        Origin(output, output.ParentOf(dst), out _seedX, out _seedY);

        // The questions the page asked while it was sized: each has to get the answer it got, or the parent is asked whether the new one matters. They come first, as
        // in a layout of the page, each into the box's spare tree, which is cleared for the next and for the final layout (a second tree as large would be kept for them otherwise).
        bool answersDiffer = false;
        for (int a = asked.Count == 0 ? -1 : asked.Ask; a >= 0; a = _asks[a].Next)
        {
            AskRec q = _asks[a];
            if (AskedAsLaidOut(in q, in asked))
            {
                // That is compared below.
                continue;
            }

            LastRuns++;
            _asking = true;
            Fragment t = Replay(b, mini, in q.Key, q.W, q.H, q.Mode, q.Trial, measure: true);
            _asking = false;
            if (t.IsNull || t.Index != 0 || !_replayHeld)
            {
                return Fail(Why.Inputs);
            }

            double height = mini.BorderBoxOf(0).Height;
            answersDiffer |= height != q.Height || (!unread && !SameBits(mini.BaselineOf(0), q.Baseline));
            if (q.Kept && _lastAskBox == b.Index && _lastAsk >= 0)
            {
                // The container that asks this will find the answer, should the change go up to it.
                MemoStore(b.Index, q.KeepW, q.KeepH, q.KeepCW, q.KeepCH, height, _asks[_lastAsk].Baseline, q.KeepX, q.KeepY);
            }

            // Nothing of a question stays: the positioned boxes it queued and the overflow of what it copied go with its tree.
            _absCount = 0;
            _copiedOverflowCount = 0;
        }

        if (answersDiffer && !AnswersDoNotMatter(boxes, output, b, in asked))
        {
            return false;
        }

        if (alt.Held && !SameAtOtherRowLength(b, in alt))
        {
            return Fail(Why.Intrinsic);
        }

        Fragment r = Replay(b, mini, in asked.Key, asked.W, asked.H, asked.Mode, trial: false, measure: false);
        if (r.IsNull || mini.Count == 0 || r.Index != 0 || !_replayHeld)
        {
            return Fail(Why.Inputs);
        }

        // The size, before the positioned boxes in it are laid out: most boxes that reach the page say so here.
        Rect now = mini.BorderBoxOf(0);
        if (now.Width != oldBox.Width || now.Height != oldBox.Height)
        {
            return Fail(Why.Size);
        }

        if (!unread && !SameBits(mini.BaselineOf(0), oldBaseline))
        {
            return Fail(Why.Baseline);
        }

        if (!mini.SameEdgesAs(0, output, dst))
        {
            return Fail(Why.Edges);
        }

        // At its place in the page: what is positioned is placed by sums from the page's origin.
        mini.SetBorderBox(new Fragment(mini, 0), oldBox);
        if (!PlaceAbsolutesAlone(boxes, output, mini, dst))
        {
            return false;
        }

        _recording = false;
        if (_sbTouchedCount != 0)
        {
            return Fail(Why.Bars);
        }

        // As CollapseChangesTransformedContribution: a transformed block that gains or loses all its content.
        if (b.Values.HasTransform && (mini.FirstChildOf(0) < 0) != (output.FirstChildOf(dst) < 0))
        {
            return Fail(Why.Collapse);
        }

        if (AtomicReadsLastLine(b) && !SameLastLine(boxes, output, dst, mini))
        {
            return Fail(Why.LastLine);
        }

        if (!SameIntrinsicSizes(b, oldMin, oldMax, oldInnerMin, oldInnerMax))
        {
            return Fail(Why.Intrinsic);
        }

        // The same fragments as before, or other ones that can still be written over the old subtree (FragmentTree.CanSpliceReshaped).
        bool reshaped = !output.CanSplice(mini, dst, tracks: true);
        if (reshaped && !(ReshapedSpliceEnabled && output.CanSpliceReshaped(mini, dst, tracks: true)))
        {
            return Fail(Why.Shape);
        }

        ref Stop s = ref _stops[si];
        s.Dst = dst;
        s.Mini = mini;
        s.Reshaped = reshaped;
        return true;
    }

    // A question with the inputs of the box's final layout: the final layout answers it.
    private static bool AskedAsLaidOut(in AskRec q, in AskedRec asked) => q.Mode == asked.Mode && Bits(q.W) == Bits(asked.W) && Bits(q.H) == Bits(asked.H) && q.Key.Equals(asked.Key);

    // The size up to which a box is laid out alone whatever the page holds (the difference is then less than what a layout costs before it reaches its
    // first box), and what laying out one box costs, counted in boxes taken from the layout before.
    private const int AlwaysAlone = 64;
    private const int LaidOutCost = 8;

    /// <summary>
    /// Whether laying the box out alone costs less than laying out the page: what each side lays out again, and what each side takes from the layout before.
    /// A run over the box lays out the boxes that changed or cannot be taken and copies the rest into a spare tree; there is one run for every
    /// question the page asked the box and one for good, and then every fragment is compared with the one it had and written over it, which on
    /// recorded pages cost twice what the copy did. The page lays out what it cannot take, the changed boxes among it, and copies the rest once.
    /// So a box with most of the page in it is left to the page, unless the page would lay out much that the box does not hold.
    /// The walk over the page ends as soon as the answer is known.
    /// </summary>
    private bool CheaperAlone(BoxTree boxes, int root, in AskedRec asked)
    {
        int held = 0;
        for (int b = root; b >= 0; b = NextBox(boxes, b, root, true))
        {
            held++;
        }

        if (held <= AlwaysAlone)
        {
            return true;
        }

        int runs = 1;
        for (int a = asked.Count == 0 ? -1 : asked.Ask; a >= 0; a = _asks[a].Next)
        {
            if (!AskedAsLaidOut(in _asks[a], in asked))
            {
                runs++;
            }
        }

        int laidOut = 0;
        for (int b = root; b >= 0;)
        {
            bool taken = b != root && TakenWhole(boxes, b);
            laidOut += taken ? 0 : 1;
            b = NextBox(boxes, b, root, !taken);
        }

        long alone = (runs * ((long)laidOut * LaidOutCost + held)) + (2L * held), page = boxes.LiveBoxes;
        for (int b = 0; b >= 0 && page < alone;)
        {
            bool taken = b != 0 && TakenWhole(boxes, b);
            page += taken ? 0 : LaidOutCost;
            b = NextBox(boxes, b, 0, !taken);
        }

        return page >= alone;
    }

    // A layout takes the box with all it holds from the layout before, without going into it.
    private bool TakenWhole(BoxTree boxes, int b) => !boxes.IsDirty(b) && _m[b].Valid && _m[b].Gen >= _base && CopiesWhole(boxes.Make(b));

    // A grid measures the box before its rows are sized and after: both figures are what it was told.
    private bool SameAtOtherRowLength(Box b, in ItemSizes old)
    {
        if (!BlockSizeReachesWidths(b))
        {
            return true;
        }

        double row = _gridRowLength[b.Index];
        ChangeRowLength(b, old.Row);
        ComputeIntrinsic(b);
        bool same = SameBits(_minContent[b.Index], old.Min) && SameBits(_maxContent[b.Index], old.Max);
        ChangeRowLength(b, row);
        return same;
    }

    // Set while a box is laid out only to compare its height and baseline: what it lays out is cut away, so no record is kept of it.
    private bool _asking;

    // ---- asking the parent again ----

    private int _shallowRoot = -1;
    private bool _shallowMiss;
    private int _shallowBox = -1;
    private AskedRec _shallowAsked;

    /// <summary>
    /// The box answers a trial layout differently than before (it has yet to come out the same at its final size). Whether that matters is the parent's to say: its
    /// flex or grid algorithm runs again with the new answers, its items standing in with what they are known to answer (none is laid out). When every
    /// item gets the place and size it has, the change stops here; what the parent itself answered is then asked of the parent's parent the same way.
    /// </summary>
    private bool AnswersDoNotMatter(BoxTree boxes, FragmentTree output, Box b, in AskedRec was)
    {
        // The containers are laid out on a small tree of their own: nothing in them is laid out, so there is nothing to take from the page.
        FragmentTree askTree = _askTree = _askTree is { } at && ReferenceEquals(at.Boxes, boxes) ? at : new FragmentTree(boxes);
        _shallowAsked = was;
        _shallowBox = b.Index;
        _prevTree = null;
        _asking = true;
        try
        {
            for (Box child = b; ;)
            {
                Box p = child.Parent;
                int pf = output.ParentOf(output.FirstFragmentOfBox(child.Index));
                if (p.IsNull || p.Index >= _askedAt.Length || !AskedBefore(p.Index).Final || p.Context is not (FormattingContext.Flex or FormattingContext.Grid) || pf < 0
                    || output.BoxOf(pf) != p.Index || output.NextOfBoxOf(pf) >= 0 || IsSubgridBox(p) || AskedBefore(p.Index).Count > MaxAsks)
                {
                    return Fail(Why.Answer, p.IsNull ? -1 : p.Index);
                }

                AskedRec asked = AskedBefore(p.Index);
                bool unread = !BaselineRead(p);
                _shallowRoot = p.Index;
                _shallowMiss = false;
                LastShallow++;
                Fragment r = Replay(p, askTree, in asked.Key, asked.W, asked.H, asked.Mode, trial: false, measure: false);
                if (r.IsNull || !_replayHeld || _shallowMiss || _sbTouchedCount != 0 || askTree.BorderBoxOf(0).Height != output.BorderBoxOf(pf).Height
                    || (!unread && !SameBits(askTree.BaselineOf(0), output.BaselineOf(pf))) || !SamePlaces(boxes, output, pf, askTree))
                {
                    return Fail(Why.AnswerMatters, p.Index);
                }

                bool differ = false;
                for (int a = asked.Count == 0 ? -1 : asked.Ask; a >= 0; a = _asks[a].Next)
                {
                    AskRec q = _asks[a];
                    _shallowMiss = false;
                    LastShallow++;
                    r = Replay(p, askTree, in q.Key, q.W, q.H, q.Mode, q.Trial, measure: true);
                    if (r.IsNull || !_replayHeld || _shallowMiss || _sbTouchedCount != 0)
                    {
                        return Fail(Why.AnswerMatters, p.Index);
                    }

                    differ |= askTree.BorderBoxOf(0).Height != q.Height || (!unread && !SameBits(askTree.BaselineOf(0), q.Baseline));
                }

                if (!differ)
                {
                    return true;
                }

                child = p;
            }
        }
        finally
        {
            _shallowRoot = -1;
            _shallowBox = -1;
            _absCount = 0;
            _copiedOverflowCount = 0;
            _asking = false;
            _out = _aloneMini!;
            _prevTree = output;
        }
    }

    internal int LastShallow { get; private set; }

    // The items of p stand where they stood, with the size they had, on the same tracks.
    private static bool SamePlaces(BoxTree boxes, FragmentTree output, int pf, FragmentTree t)
    {
        for (int c = output.FirstChildOf(pf); c >= 0; c = output.NextSiblingOf(c))
        {
            int cb = output.BoxOf(c);
            if (cb < 0)
            {
                return false;
            }

            if (IsPositioned(in boxes.Make(cb).Values))
            {
                continue;
            }

            int n = t.FirstFragmentOfBox(cb);
            if (n < 0 || !SameRect(output.BorderBoxOf(c), t.BorderBoxOf(n)))
            {
                return false;
            }
        }

        return output.SameGridTracks(pf, t, 0);
    }

    // An item of the container that is asked again: closed as soon as it is opened, with what it is known to answer at these inputs.
    private void StandIn(int ni, Box c, double w, double h)
    {
        ref Frame f = ref _frames[ni];
        MemoKey key = KeyOf(in f);
        double height = 0, baseline = double.NaN;
        var ov = new Rect(0, 0, f.W, 0);
        bool known = false, final = _trialNesting == 0 && _measureNesting == 0;
        AskedRec r = AskedOf(c.Index);
        if (!final)
        {
            for (int a = r.Count == 0 ? -1 : r.Ask; a >= 0 && !known; a = _asks[a].Next)
            {
                ref AskRec q = ref _asks[a];
                if (q.Mode == _gridIntrinsicMode && Bits(q.W) == Bits(w) && Bits(q.H) == Bits(h) && q.Key.Equals(key))
                {
                    (known, height, baseline) = (true, q.Height, q.Baseline);
                    ov = new Rect(0, 0, f.W, height);
                }
            }
        }

        if (c.Index == _shallowBox)
        {
            // It is not laid out for good yet: what it is laid out at is what it was, and it will have to come out as it did.
            (r.Final, r.Mode, r.W, r.H, r.Key) = (_shallowAsked.Final, _shallowAsked.Mode, _shallowAsked.W, _shallowAsked.H, _shallowAsked.Key);
        }

        if (!known && r.Final && r.Mode == _gridIntrinsicMode && Bits(r.W) == Bits(w) && Bits(r.H) == Bits(h) && r.Key.Equals(key))
        {
            // As it stands in the page; the stop box itself has not been written, so what stands there is what it has to come out as.
            FragmentTree from = _memoOut!;
            int at = from.FirstFragmentOfBox(c.Index);
            if (at >= 0 && from.NextOfBoxOf(at) < 0)
            {
                known = true;
                height = from.BorderBoxOf(at).Height;
                baseline = from.BaselineOf(at);
                ov = from.OverflowOf(at);
            }
        }

        _shallowMiss |= !known;
        var frag = new Fragment(_out, f.Frag);
        _out.SetBorderBox(frag, new Rect(f.X + f.RelDx, f.Y + f.RelDy, f.W, height));
        _out.SetBaseline(frag, baseline);
        _out.SetScrollableOverflow(frag, ov);
        f.FirstBaseline = baseline;
        f.OvL = ov.X;
        f.OvT = ov.Y;
        HandUp(ni, height, ov.Right, ov.Bottom, false, false);
    }

    internal static int NextBox(BoxTree boxes, int b, int root, bool into)
    {
        int next = into ? boxes.FirstChildOf(b) : -1;
        while (next < 0)
        {
            if (b == root)
            {
                return -1;
            }

            next = boxes.NextSiblingOf(b);
            b = next < 0 ? boxes.ParentOf(b) : b;
        }

        return next;
    }

    // ---- the records a layout of the page copies by (Reuse.cs): a small layout writes them too, and puts them back when it is refused ----

    private (int Box, MemoEntry Was)[] _memoUndo = new (int, MemoEntry)[8];
    private int _memoUndoCount;

    private void KeepRecord(int box)
    {
        if (_m[box].Alone == _askStamp)
        {
            return;
        }

        if (_memoUndoCount == _memoUndo.Length)
        {
            Array.Resize(ref _memoUndo, _memoUndoCount * 2);
        }

        _memoUndo[_memoUndoCount++] = (box, _m[box]);
    }

    // Where the fragment's border box starts in the page, summed from the root down as FillOrigins does.
    private int[] _chain = new int[64];

    private void Origin(FragmentTree t, int f, out double x, out double y)
    {
        int n = 0;
        for (int p = f; p >= 0; p = t.ParentOf(p))
        {
            if (n == _chain.Length)
            {
                Array.Resize(ref _chain, n * 2);
            }

            _chain[n++] = p;
        }

        x = y = 0;
        while (n > 0)
        {
            Rect r = t.BorderBoxOf(_chain[--n]);
            x += r.X;
            y += r.Y;
        }
    }

    // An inline-block sits on its line by its last line.
    private static bool AtomicReadsLastLine(Box b)
    {
        for (Box a = b; !a.IsNull; a = a.Parent)
        {
            if (a.Kind == BoxKind.Container && a.Level == BoxLevel.Inline)
            {
                // CSS2 section 10.8.1: with a scrolling overflow the inline-block sits on its bottom margin edge, whatever lines it holds (a textarea);
                // a button keeps the baseline of its text (InlineWorker.Prepare, where the line takes the box's baseline).
                return !a.Values.IsScrollContainer || a.Values.Control == OneRender.Forms.ControlKind.Button;
            }

            if (IsPositioned(in a.Values))
            {
                return false;
            }
        }

        return false;
    }

    // What an atomic inline around the box takes from it is the baseline of the last line the inline layout's walk reaches (InlineWorker.LastLineBaseline), and which
    // line that is depends on the styles of the boxes on the way. So the same walk is made on both sides; in the layout before it stops (false) at a fragment whose box
    // changed itself, is new under that number or has left the tree, since the style it had is not known any more.
    private static bool SameLastLine(BoxTree boxes, FragmentTree t, int dst, FragmentTree mini)
    {
        double y0 = double.NaN, y1 = double.NaN;
        return LastLine(boxes, t, dst, 0, 0, true, ref y0) && LastLine(boxes, mini, 0, 0, 0, false, ref y1) && SameBits(y0, y1);
    }

    // As InlineWorker.LastLineBaseline walks: lines in normal flow, not into what is out of flow, clips, hides its baseline or is a flow root; a flex or grid
    // container counts with its own baseline. False where that walk knows more than this one (columns, controls, tables, other writing modes).
    private static bool LastLine(BoxTree boxes, FragmentTree t, int f, double off, int depth, bool earlier, ref double y)
    {
        if (depth > 200)
        {
            return false;
        }

        for (int c = t.FirstChildOf(f); c >= 0; c = t.NextSiblingOf(c))
        {
            Rect r = t.BorderBoxOf(c);
            if ((FragmentKind)t.KindOf(c) == FragmentKind.Line)
            {
                y = off + r.Y + t.BaselineOf(c);
                continue;
            }

            if ((FragmentKind)t.KindOf(c) != FragmentKind.Box)
            {
                continue;
            }

            int bi = t.BoxOf(c);
            if (bi < 0 || (earlier && (boxes.ChangeOf(bi) == 2 || LeftTheTree(boxes, bi))))
            {
                return false;
            }

            Box b = boxes.Make(bi);
            ref readonly ComputedValues v = ref b.Values;
            if (v.IsMulticol || v.Control != OneRender.Forms.ControlKind.None || b.Context >= FormattingContext.Table || v.OwnFrame != FlowFrame.HorizontalTb || v.Frame != FlowFrame.HorizontalTb)
            {
                return false;
            }

            if (v.IsOutOfFlow || v.HidesBaseline || b.Kind != BoxKind.Container || b.Level != BoxLevel.Block)
            {
                continue;
            }

            if (b.Context is FormattingContext.Flex or FormattingContext.Grid)
            {
                if (!v.IsScrollContainer && !double.IsNaN(t.BaselineOf(c)))
                {
                    y = off + r.Y + t.BaselineOf(c);
                    continue;
                }
            }

            if (v.OverflowX == OverflowKind.Visible && v.OverflowY == OverflowKind.Visible && !boxes.IsFlowRootBox(bi) && !LastLine(boxes, t, c, off + r.Y, depth + 1, earlier, ref y))
            {
                return false;
            }
        }

        return true;
    }

    // ---- positioned boxes in the box laid out alone ----

    private int[] _outerAbs = new int[16];
    private int[] _outerAbsCb = new int[16];
    private int _outerCompared;

    /// <summary>
    /// Places every absolutely positioned box queued in the box laid out alone. One whose containing block lies above is placed against that block's
    /// padding box in the page; what it adds to that block's scrollable overflow has to be what it added before, or nothing.
    /// </summary>
    private bool PlaceAbsolutesAlone(BoxTree boxes, FragmentTree output, FragmentTree mini, int dst)
    {
        int outer = 0;
        _out = mini;
        if (_absCount > 0 || _copiedOverflowCount > 0)
        {
            int n = mini.Count;
            EnsureOrigins(n);
            FillOrigins(0, n);
            if (double.IsNaN(_icbH))
            {
                _icbH = output.BorderBoxOf(0).Height;
            }

            for (int e = 0; e < _absCount; e++)
            {
                if (_abs[e].Resolved)
                {
                    continue;
                }

                RetargetToInlineBox(e);
                _outerCb = -1;
                if (_abs[e].Cb < 0)
                {
                    if (!FindOuterContainingBlock(boxes, output, dst, e, out int cb))
                    {
                        return Fail(Why.OuterAbsoluteKind);
                    }

                    if (!_abs[e].Fixed)
                    {
                        if (outer == _outerAbs.Length)
                        {
                            Array.Resize(ref _outerAbs, outer * 2);
                            Array.Resize(ref _outerAbsCb, outer * 2);
                        }

                        _outerAbs[outer] = _abs[e].Frag;
                        _outerAbsCb[outer++] = cb;
                    }
                }

                _pendFrom = 0;
                _pendFirst = int.MinValue;
                _pendIcb = true;
                ResolveOne(e);
            }

            _outerCb = -1;
            ApplyCopiedOverflow(0);
            PropagateAbsoluteOverflow();
            _absCount = 0;
        }

        for (int i = 0; i < outer; i++)
        {
            int f = _outerAbs[i], cb = _outerAbsCb[i], box = mini.BoxOf(f);
            Origin(output, cb, out double cx, out double cy);
            Added(boxes, mini, f, _ox[f] - cx, _oy[f] - cy, out Edges nw);
            int old = output.FirstFragmentOfBox(box);
            // What a box added before is read from its old fragment by the style the box has, its transform and its clipping among it. A box that changed
            // itself may have had another: it is known to have added nothing only where nothing reaches out of the block at all.
            bool itself = boxes.ChangeOf(box) >= 2;
            if (InsidePadding(boxes, output, cb, in nw))
            {
                // Adds nothing; it must have added nothing before either (one that no longer reaches out gives the block's overflow back).
                if (old >= 0 && WasPlacedAgainst(output, old, cb, cx, cy))
                {
                    Origin(output, old, out double qx, out double qy);
                    Added(boxes, output, old, qx - cx, qy - cy, out Edges was);
                    if (!InsidePadding(boxes, output, cb, in was) || (itself && ReachesOut(output, cb)))
                    {
                        return Fail(Why.OuterAbsolute);
                    }
                }

                continue;
            }

            if (itself || old < 0 || output.NextOfBoxOf(old) >= 0 || !WasPlacedAgainst(output, old, cb, cx, cy))
            {
                return Fail(Why.OuterAbsolute);
            }

            Origin(output, old, out double px, out double py);
            Added(boxes, output, old, px - cx, py - cy, out Edges od);
            if (!SameBits(nw.L, od.L) || !SameBits(nw.T, od.T) || !SameBits(nw.R, od.R) || !SameBits(nw.B, od.B))
            {
                return Fail(Why.OuterAbsolute);
            }

            // The same as before only when it added that before: a box that was fixed then stood there and added nothing, and the block has not grown by it.
            Rect has = output.OverflowOf(cb);
            if (od.L < has.X - 0.01 || od.T < has.Y - 0.01 || od.R > has.Right + 0.01 || od.B > has.Bottom + 0.01)
            {
                return Fail(Why.OuterAbsolute);
            }
        }

        _outerCompared = outer;
        return OldAbsolutesAccountedFor(boxes, output, mini, dst);
    }

    private struct Edges
    {
        public double L, T, R, B;
    }

    // What an absolutely positioned box adds to its containing block (see PropagateAbsoluteOverflow), in that block's coordinates.
    private static void Added(BoxTree boxes, FragmentTree t, int f, double dx, double dy, out Edges e)
    {
        Rect ov = t.OverflowOf(f), bb = t.BorderBoxOf(f);
        ref readonly ComputedValues v = ref boxes.Make(t.BoxOf(f)).Values;
        bool cx = v.ContainsOverflow || v.OverflowX != OverflowKind.Visible, cy = v.ContainsOverflow || v.OverflowY != OverflowKind.Visible;
        double l = cx ? 0 : Math.Min(ov.X, 0), tp = cy ? 0 : Math.Min(ov.Y, 0), r = cx ? bb.Width : Math.Max(ov.Right, bb.Width), b = cy ? bb.Height : Math.Max(ov.Bottom, bb.Height);
        TransformOverflow(in v, bb.Width, bb.Height, ref l, ref tp, ref r, ref b);
        e = new Edges { L = l + dx, T = tp + dy, R = r + dx, B = b + dy };
    }

    // The padding box, less the scroll bars, is scrollable overflow of every box.
    private static bool InsidePadding(BoxTree boxes, FragmentTree output, int cb, in Edges e)
    {
        int box = output.BoxOf(cb);
        Insets border = output.BorderOf(cb);
        double gl = 0, gr = 0, gb = 0;
        if (box >= 0)
        {
            ScrollbarBits.GuttersOf(boxes, box, in boxes.Make(box).Values, out gl, out gr, out gb);
        }

        return e.L >= border.Left + gl && e.T >= border.Top && e.R <= output.BorderBoxOf(cb).Width - border.Right - gr && e.B <= output.BorderBoxOf(cb).Height - border.Bottom - gb;
    }

    // Something reaches out of the block's border box: its scrollable overflow is more than the box.
    private static bool ReachesOut(FragmentTree output, int cb)
    {
        Rect ov = output.OverflowOf(cb), bb = output.BorderBoxOf(cb);
        return ov.X < -0.01 || ov.Y < -0.01 || ov.Right > bb.Width + 0.01 || ov.Bottom > bb.Height + 0.01;
    }

    private static bool WasPlacedAgainst(FragmentTree output, int f, int cb, double cx, double cy)
    {
        Rect at = output.ContainingRectOf(f);
        if (at.Width < 0)
        {
            return false;
        }

        // The recorded block is relative to the parent; the padding box is the outer one's when it starts and ends where that one's does.
        double px = 0, py = 0;
        for (int p = output.ParentOf(f); p >= 0; p = output.ParentOf(p))
        {
            Rect r = output.BorderBoxOf(p);
            px += r.X;
            py += r.Y;
        }

        // The initial containing block starts at the page's origin and is as large as the viewport, whatever the root's box measures.
        if (cb == 0 && Near(px + at.X, 0) && Near(py + at.Y, 0))
        {
            return true;
        }

        Insets border = output.BorderOf(cb);
        Rect cr = output.BorderBoxOf(cb);
        return Near(px + at.X, cx + border.Left) && Near(py + at.Y, cy + border.Top) && at.Width <= cr.Width - border.Left - border.Right + 0.01 && at.Height <= cr.Height - border.Top - border.Bottom + 0.01;
    }

    private static bool Near(double a, double b) => Math.Abs(a - b) < 0.01;

    // The containing block of queue entry e outside the box laid out alone, as the frames around it would have said; -1 (none) becomes the root.
    private bool FindOuterContainingBlock(BoxTree boxes, FragmentTree output, int dst, int e, out int cb)
    {
        cb = 0;
        Box c = boxes.Make(_abs[e].Box);
        ref readonly ComputedValues v = ref c.Values;
        if (v.AnchorData is not null || v.TopLayerOrder > 0 || v.Height.Kind == LengthKind.Stretch || v.Width.Kind == LengthKind.Stretch)
        {
            return false;
        }

        bool fixedBox = v.Position == PositionKind.Fixed;
        for (int p = output.ParentOf(dst); p >= 0; p = output.ParentOf(p))
        {
            if ((FragmentKind)output.KindOf(p) != FragmentKind.Box)
            {
                continue;
            }

            Box a = boxes.Make(output.BoxOf(p));
            ref readonly ComputedValues av = ref a.Values;
            bool holds = av.CreatesTransformContext || (av.CreatesFilterContainingBlock && p != 0) || (!fixedBox && (av.Position != PositionKind.Static || av.WillChangePosition));
            if (!holds)
            {
                continue;
            }

            bool placed = v.GridColumnStart.Kind != GridLineKind.Auto || v.GridColumnEnd.Kind != GridLineKind.Auto || v.GridRowStart.Kind != GridLineKind.Auto || v.GridRowEnd.Kind != GridLineKind.Auto;
            if (a.Kind != BoxKind.Container || output.NextOfBoxOf(p) >= 0 || (a.Context == FormattingContext.Grid && placed))
            {
                return false;
            }

            cb = p;
            _abs[e].Fixed = false;
            Rect r = output.BorderBoxOf(p);
            Insets border = output.BorderOf(p);
            Origin(output, p, out double ox, out double oy);
            _outerCb = p;
            _outerCbX = ox + border.Left;
            _outerCbY = oy + border.Top;
            _outerCbW = Math.Max(0, r.Width - border.Horizontal);
            _outerCbH = Math.Max(0, r.Height - border.Vertical);
            _outerCbRtl = av.Direction == DirectionKind.Rtl;
            if (_sbOn)
            {
                ScrollbarBits.GuttersOf(boxes, a.Index, in av, out double gl, out double gr, out double gb);
                _outerCbX += gl;
                _outerCbW = Math.Max(0, _outerCbW - gl - gr);
                _outerCbH = Math.Max(0, _outerCbH - gb);
            }

            return true;
        }

        return true;
    }

    // A positioned box the old fragments held against a block outside, and the new ones do not hold there: gone, or held by a block inside now.
    // The walk goes over all the old fragments: what was copied with its containing block stands against a block inside, as before.
    private bool OldAbsolutesAccountedFor(BoxTree boxes, FragmentTree output, FragmentTree mini, int dst)
    {
        int sp = 0;
        _cWalk[sp++] = dst;
        while (sp > 0)
        {
            int f = _cWalk[--sp];
            for (int c = output.FirstChildOf(f); c >= 0; c = output.NextSiblingOf(c))
            {
                if (sp == _cWalk.Length)
                {
                    Array.Resize(ref _cWalk, sp * 2);
                }

                _cWalk[sp++] = c;
            }

            if (f == dst || output.ContainingRectOf(f).Width < 0)
            {
                continue;
            }

            int box = output.BoxOf(f);
            int nf = box >= 0 ? mini.FirstFragmentOfBox(box) : -1;
            if (nf >= 0 && mini.ContainingRectOf(nf).Width >= 0 && mini.ContainingRectOf(nf).Equals(output.ContainingRectOf(f)))
            {
                // Placed against the same block again, and what it adds there was compared with what it added (PlaceAbsolutesAlone). A box that is fixed now
                // has the same rectangle when its block is the page's and adds nothing: what it added as an absolutely positioned one has to be given back.
                bool compared = false;
                for (int i = 0; i < _outerCompared && !compared; i++)
                {
                    compared = _outerAbs[i] == nf;
                }

                if (compared)
                {
                    continue;
                }
            }

            // The block it stood against is a box above it that held positioned boxes then and whose padding box is the recorded rectangle. The rectangle
            // alone does not say which box: one that fills a positioned box has the same, and holds nothing.
            bool asItWas = box >= 0 && boxes.ChangeOf(box) < 2 && !LeftTheTree(boxes, box);
            bool inside = false, maybe = false;
            for (int p = output.ParentOf(f); p >= 0 && !inside; p = p == dst ? -1 : output.ParentOf(p))
            {
                Origin(output, p, out double cx, out double cy);
                if (!WasPlacedAgainst(output, f, p, cx, cy))
                {
                    continue;
                }

                Held held = HeldBefore(boxes, output, f, p, asItWas);
                inside = held == Held.Yes;
                maybe |= held == Held.Unknown;
            }

            if (inside)
            {
                continue;
            }

            if (maybe)
            {
                // A box inside with this rectangle changed itself, so what it held before is not known. It was the block, or a box around it with
                // the same rectangle was: when no box outside could have been, the block was inside whichever it was.
                bool outside = false;
                for (int q = output.ParentOf(dst); q >= 0 && !outside; q = output.ParentOf(q))
                {
                    Origin(output, q, out double qx, out double qy);
                    outside = WasPlacedAgainst(output, f, q, qx, qy) && (q == 0 ? IsThePagesBlock(boxes, output.ContainingRectOf(f)) : HeldBefore(boxes, output, f, q, asItWas) != Held.No);
                }

                if (outside)
                {
                    return Fail(Why.OuterAbsolute);
                }

                continue;
            }

            // Its block is outside.
            for (int p = output.ParentOf(dst); p >= 0; p = output.ParentOf(p))
            {
                Origin(output, p, out double cx, out double cy);
                if (!WasPlacedAgainst(output, f, p, cx, cy))
                {
                    continue;
                }

                Held held = HeldBefore(boxes, output, f, p, asItWas);
                if (held == Held.Unknown)
                {
                    return Fail(Why.OuterAbsolute);
                }

                if (held == Held.No)
                {
                    continue;
                }

                Origin(output, f, out double ox, out double oy);
                Edges was;
                if (asItWas)
                {
                    // The box is as it was: what it added, moved by its transform and cut by its own clipping.
                    Added(boxes, output, f, ox - cx, oy - cy, out was);
                }
                else
                {
                    // Its style then is not known any more (the box changed itself, is gone, or another has its number), and a transform moves what a box adds:
                    // it added nothing only where nothing reaches out of the block.
                    Rect ov = output.OverflowOf(f), bb = output.BorderBoxOf(f);
                    was = new Edges { L = ox - cx + Math.Min(ov.X, 0), T = oy - cy + Math.Min(ov.Y, 0), R = ox - cx + Math.Max(ov.Right, bb.Width), B = oy - cy + Math.Max(ov.Bottom, bb.Height) };
                    if (ReachesOut(output, p))
                    {
                        return Fail(Why.OuterAbsolute);
                    }
                }

                if (!InsidePadding(boxes, output, p, in was))
                {
                    return Fail(Why.OuterAbsolute);
                }

                break;
            }
        }

        return true;
    }

    // The initial containing block is as large as the viewport, less its scroll bars when they take room.
    private bool IsThePagesBlock(BoxTree boxes, Rect at)
    {
        (double barWidth, double barHeight) = ScrollbarBits.ViewportSize(boxes);
        return at.Width <= _icbW + 0.01 && at.Width >= _icbW - barWidth - 0.01 && (double.IsNaN(_icbH) || (at.Height <= _icbH + 0.01 && at.Height >= _icbH - barHeight - 0.01));
    }

    private enum Held : byte
    {
        No,
        Yes,
        Unknown,
    }

    // Whether the box of fragment p was the containing block of the positioned box of old fragment f, whose recorded rectangle is p's padding box. A box
    // that did not change itself holds what its style says. One that did may have held something else before: not known (the caller then looks whether
    // a box outside could have been the block). The page's root holds whatever
    // nothing below it does. Where the old box's own style is gone (asItWas is false) it may have been fixed, and a fixed box stands against a
    // transformed box further out, not against a positioned one: not known when such a box with the same rectangle lies above.
    private Held HeldBefore(BoxTree boxes, FragmentTree output, int f, int p, bool asItWas)
    {
        if (p == 0)
        {
            return Held.Yes;
        }

        int pb = output.BoxOf(p);
        if ((FragmentKind)output.KindOf(p) != FragmentKind.Box || pb < 0)
        {
            return Held.No;
        }

        if (boxes.ChangeOf(pb) >= 2 || LeftTheTree(boxes, pb))
        {
            return Held.Unknown;
        }

        ref readonly ComputedValues v = ref boxes.Make(pb).Values;
        bool holdsFixed = v.CreatesTransformContext || v.CreatesFilterContainingBlock;
        bool holdsAbsolute = holdsFixed || v.Position != PositionKind.Static || v.WillChangePosition;
        if (asItWas)
        {
            int box = output.BoxOf(f);
            return (boxes.Make(box).Values.Position == PositionKind.Fixed ? holdsFixed : holdsAbsolute) ? Held.Yes : Held.No;
        }

        if (holdsFixed || !holdsAbsolute)
        {
            return holdsFixed ? Held.Yes : Held.No;
        }

        for (int q = output.ParentOf(p); q > 0; q = output.ParentOf(q))
        {
            int qb = output.BoxOf(q);
            if ((FragmentKind)output.KindOf(q) != FragmentKind.Box || qb < 0)
            {
                continue;
            }

            ref readonly ComputedValues qv = ref boxes.Make(qb).Values;
            if (qv.CreatesTransformContext || qv.CreatesFilterContainingBlock || boxes.ChangeOf(qb) >= 2)
            {
                Origin(output, q, out double qx, out double qy);
                if (WasPlacedAgainst(output, f, q, qx, qy))
                {
                    return Held.Unknown;
                }
            }
        }

        return Held.Yes;
    }

    // ---- overflow, carried up ----

    private (int Frag, Rect Ov)[] _carried = new (int, Rect)[32];
    private int _carriedCount;

    private Rect OverflowNow(FragmentTree t, int f)
    {
        for (int i = _carriedCount - 1; i >= 0; i--)
        {
            if (_carried[i].Frag == f)
            {
                return _carried[i].Ov;
            }
        }

        return t.OverflowOf(f);
    }

    private static bool SameRect(in Rect a, in Rect b) => SameBits(a.X, b.X) && SameBits(a.Y, b.Y) && SameBits(a.Width, b.Width) && SameBits(a.Height, b.Height);

    // ---- a carry that the next layout takes back ----
    //
    // A script shows a menu, asks its size and hides it again. Showing it carries the larger overflow of the box laid out alone into the boxes above. Hiding
    // it gives edges back, and what the boxes above keep without them Fold can only say where it sees everything else that reaches there, which it does not
    // when a box holds loose positioned boxes. But the layout before changed nothing outside that one box, so when the next layout is again of that box
    // alone and the box adds what it added before, every box above has what it had before: that is remembered here (WriteStops) and given back
    // (TakesBack). It holds for one layout only: any other layout in between, of any kind, counts the engine's serial on and the record is not used.
    private struct Lent
    {
        public int Frag;
        public int Box;
        public Rect Before;
        public Rect After;
    }

    private Lent[] _lent = new Lent[8];
    private int _lentCount;
    private long _lentSerial = -1;
    private int _lentBox = -1;

    // What the one box laid out alone added to its parent before this layout, and its border box.
    private Edges _stopOld;
    private Rect _stopBorder;
    private Edges _lentEdges;
    private Rect _lentBorder;

    private bool TakesBack(BoxTree boxes, FragmentTree output)
    {
        if (_lentSerial != _layoutSerial || _lentCount == 0 || _stopCount != 1 || _stops[0].Box != _lentBox)
        {
            return false;
        }

        int c = _stops[0].Dst;
        Rect was = output.OverflowOf(c), now = _stops[0].Mini.OverflowOf(0), bb = output.BorderBoxOf(c);
        ref readonly ComputedValues cv = ref boxes.Make(output.BoxOf(c)).Values;
        if (SameRect(in was, in now) || cv.Position is PositionKind.Fixed or PositionKind.Absolute || cv.Floating != FloatKind.None || !SameRect(in bb, in _lentBorder))
        {
            return false;
        }

        bool vp = output.BoxOf(c) == _vpSource;
        Contributed(in cv, vp, in bb, in now, out Edges cNew);
        if (!SameBits(cNew.L, _lentEdges.L) || !SameBits(cNew.T, _lentEdges.T) || !SameBits(cNew.R, _lentEdges.R) || !SameBits(cNew.B, _lentEdges.B))
        {
            return false;
        }

        // The boxes above are the ones the carry went through, and still have what it left there.
        int p = output.ParentOf(c);
        for (int k = 0; k < _lentCount; k++, p = output.ParentOf(p))
        {
            if (p < 0 || p != _lent[k].Frag || output.BoxOf(p) != _lent[k].Box || !SameRect(output.OverflowOf(p), in _lent[k].After))
            {
                return false;
            }
        }

        Contributed(in cv, vp, in bb, in was, out _stopOld);
        _stopBorder = bb;
        Carry(c, in now);
        for (int k = 0; k < _lentCount; k++)
        {
            Carry(_lent[k].Frag, in _lent[k].Before);
        }

        return true;
    }

    // The scrollable overflow each box above the stop boxes takes, worked out before anything is written.
    private bool PlanOverflow(BoxTree boxes, FragmentTree output)
    {
        _carriedCount = 0;
        if (TakesBack(boxes, output))
        {
            LastTookBack = true;
            return true;
        }

        for (int i = 0; i < _stopCount; i++)
        {
            int c = _stops[i].Dst;
            Rect was = output.OverflowOf(c), now = _stops[i].Mini.OverflowOf(0);
            Carry(c, in now);
            while (!SameRect(in was, in now))
            {
                ref readonly ComputedValues cv = ref boxes.Make(output.BoxOf(c)).Values;
                if (cv.Position == PositionKind.Fixed)
                {
                    // Against the viewport a fixed box adds nothing to any box. In a transformed box it stands against that box, as an absolutely
                    // positioned box stands against its block, and what it adds there has changed.
                    if (FixedToThePage(boxes, output, c))
                    {
                        break;
                    }

                    return Fail(Why.OverflowAbsolute, output.BoxOf(c));
                }

                Rect bb = output.BorderBoxOf(c);
                bool vp = output.BoxOf(c) == _vpSource;
                if (cv.HasTransform && (vp || !(cv.ContainsOverflow || (cv.OverflowX != OverflowKind.Visible && cv.OverflowY != OverflowKind.Visible))))
                {
                    // A pass over the page moves by the box's transform what the box holds when it closes, and adds unmoved what its positioned boxes
                    // bring to it afterwards (PropagateAbsoluteOverflow). Which part of the rectangle is which is not known here.
                    return Fail(Why.OverflowTransform, output.BoxOf(c));
                }

                Contributed(in cv, vp, in bb, in was, out Edges cOld);
                Contributed(in cv, vp, in bb, in now, out Edges cNew);
                if (c == _stops[i].Dst)
                {
                    _stopOld = cOld;
                    _stopBorder = bb;
                }

                if (SameBits(cOld.L, cNew.L) && SameBits(cOld.T, cNew.T) && SameBits(cOld.R, cNew.R) && SameBits(cOld.B, cNew.B))
                {
                    break;
                }

                if (cv.Floating != FloatKind.None)
                {
                    return Fail(Why.OverflowFloat, output.BoxOf(c));
                }

                if (cv.Position == PositionKind.Absolute)
                {
                    return Fail(Why.OverflowAbsolute, output.BoxOf(c));
                }

                int p = output.ParentOf(c);
                if (p < 0)
                {
                    // The page's own scrollable area: its bars follow it.
                    if (_sbOn)
                    {
                        return Fail(Why.OverflowRoot);
                    }

                    break;
                }

                if ((FragmentKind)output.KindOf(p) != FragmentKind.Box)
                {
                    return Fail(Why.OverflowLine);
                }

                Box pb = boxes.Make(output.BoxOf(p));
                ref readonly ComputedValues pv = ref pb.Values;
                if (pv.SkipsContents)
                {
                    break;
                }

                if (pb.Kind != BoxKind.Container)
                {
                    return Fail(Why.OverflowLine);
                }

                was = OverflowNow(output, p);
                if ((pv.IsScrollContainer && pb.Index != _vpSource) || pv.HasLayoutOrPaintContainment || (p == 0 && pv.Direction == DirectionKind.Rtl))
                {
                    // Its area has the end padding in it and its bars follow the content: it stays as it is only where neither figure reaches its edges.
                    if (!ScrollerUnmoved(boxes, output, p, in pv, in was, in cOld, in cNew))
                    {
                        return Fail(Why.OverflowScroller, pb.Index);
                    }

                    break;
                }

                if (!Fold(boxes, output, p, c, in was, in cOld, in cNew, out now))
                {
                    return false;
                }

                Carry(p, in now);
                c = p;
            }
        }

        return true;
    }

    // True when a scroll container's area and bars are the same whichever of the two figures its child adds.
    private static bool ScrollerUnmoved(BoxTree boxes, FragmentTree t, int p, in ComputedValues pv, in Rect was, in Edges a, in Edges b)
    {
        if (pv.Direction == DirectionKind.Rtl || (!SameBits(a.L, b.L) && Math.Min(a.L, b.L) <= was.X) || (!SameBits(a.T, b.T) && Math.Min(a.T, b.T) <= was.Y))
        {
            return false;
        }

        Rect bb = t.BorderBoxOf(p);
        Insets border = t.BorderOf(p), padding = t.PaddingOf(p);
        ScrollbarBits.GuttersOf(boxes, t.BoxOf(p), in pv, out _, out double gr, out double gb);
        double right = Math.Max(a.R, b.R), bottom = Math.Max(a.B, b.B);
        return (SameBits(a.R, b.R) || right <= bb.Width - border.Right - padding.Right - gr || right < was.Right - padding.Right)
            && (SameBits(a.B, b.B) || bottom <= bb.Height - border.Bottom - gb);
    }

    private void Carry(int f, in Rect ov)
    {
        if (_carriedCount == _carried.Length)
        {
            Array.Resize(ref _carried, _carriedCount * 2);
        }

        _carried[_carriedCount++] = (f, ov);
    }

    // A box's scrollable overflow as the boxes around it see it: on an axis that clips or scrolls, or is contained, its border box alone
    // (CSS Overflow 3 §2.2, CSS Containment 2 §3.2).
    private static Rect ClippedOverflow(in ComputedValues v, Rect ov, double width, double height)
    {
        if (v.ContainsOverflow || v.OverflowX != OverflowKind.Visible)
        {
            ov = new Rect(0, ov.Y, width, ov.Height);
        }

        if (v.ContainsOverflow || v.OverflowY != OverflowKind.Visible)
        {
            ov = new Rect(ov.X, 0, ov.Width, height);
        }

        return ov;
    }

    // What an in-flow child adds to its parent's scrollable overflow, in the parent's coordinates (CloseTop, Attach, FlexItemDone and
    // PlaceGridItem add it so). A replaced box records no overflow of its own: its border box counts.
    private static void Contributed(in ComputedValues v, bool viewportSource, in Rect bb, in Rect ov, out Edges e)
    {
        Rect own = viewportSource ? ov : ClippedOverflow(in v, ov, bb.Width, bb.Height);
        double l = Math.Min(0, own.X), t = Math.Min(0, own.Y), r = Math.Max(bb.Width, own.Right), b = Math.Max(bb.Height, own.Bottom);

        TransformOverflow(in v, bb.Width, bb.Height, ref l, ref t, ref r, ref b);
        e = new Edges { L = bb.X + l, T = bb.Y + t, R = bb.X + r, B = bb.Y + b };
    }

    /// <summary>
    /// The overflow of p when its child c adds other edges than before. An edge the child did not hold, or now reaches past, follows from the two figures;
    /// an edge it held and gives back is folded again over everything else that reaches there.
    /// </summary>
    private bool Fold(BoxTree boxes, FragmentTree t, int p, int c, in Rect was, in Edges cOld, in Edges cNew, out Rect now)
    {
        now = was;
        double l = was.X, tp = was.Y, r = was.Right, b = was.Bottom;
        // An edge the child adds as before says nothing about p's, and p's need not hold it to the last bit: a rectangle keeps a width, so with a box a million
        // pixels to the left in it, its right edge is rounded.
        bool sameL = SameBits(cOld.L, cNew.L), sameT = SameBits(cOld.T, cNew.T), sameR = SameBits(cOld.R, cNew.R), sameB = SameBits(cOld.B, cNew.B);
        if ((!sameL && cOld.L < l) || (!sameT && cOld.T < tp) || (!sameR && cOld.R > r) || (!sameB && cOld.B > b))
        {
            return Fail(Why.OverflowRule);
        }

        bool backL = !sameL && cOld.L == l && cNew.L > l, backT = !sameT && cOld.T == tp && cNew.T > tp;
        bool backR = !sameR && cOld.R == r && cNew.R < r, backB = !sameB && cOld.B == b && cNew.B < b;
        double nl = sameL ? l : Math.Min(l, cNew.L), nt = sameT ? tp : Math.Min(tp, cNew.T), nr = sameR ? r : Math.Max(r, cNew.R), nb = sameB ? b : Math.Max(b, cNew.B);
        if (backL || backT || backR || backB)
        {
            Rect pb = t.BorderBoxOf(p);
            double ol = 0, ot = 0, or = pb.Width, ob = pb.Height;
            for (int s = t.FirstChildOf(p); s >= 0; s = t.NextSiblingOf(s))
            {
                int sb = t.BoxOf(s);
                if ((FragmentKind)t.KindOf(s) != FragmentKind.Box || sb < 0)
                {
                    return Fail(Why.OverflowOthers);
                }

                // A float, a fixed, anchored or top-layer box anywhere below: what it adds is not in the overflow of the box it lies in.
                const byte Loose = BoxTree.HazardLoose | BoxTree.HazardFloatWithin;
                byte hazard = boxes.HazardOf(sb);
                ref readonly ComputedValues sv = ref boxes.Make(sb).Values;
                if (s != c && IsPositioned(in sv) && sv.AnchorData is null && sv.TopLayerOrder == 0 && (hazard & Loose) == 0)
                {
                    // Placed against p when p holds positioned boxes, and then it counts for p; otherwise it counts for a box above.
                    if (sv.Position == PositionKind.Absolute && HoldsAbsoluteBoxes(boxes, t, p))
                    {
                        Origin(t, p, out double pox, out double poy);
                        Origin(t, s, out double sox, out double soy);
                        Added(boxes, t, s, sox - pox, soy - poy, out Edges a);
                        ol = Math.Min(ol, a.L);
                        ot = Math.Min(ot, a.T);
                        or = Math.Max(or, a.R);
                        ob = Math.Max(ob, a.B);
                    }

                    continue;
                }

                bool alone = AskedOf(sb).Final && sv.Floating == FloatKind.None && !IsPositioned(in sv);
                if ((hazard & BoxTree.HazardLooseAbsolute) != 0 || ((hazard & Loose) != 0 && !alone))
                {
                    return Fail(Why.OverflowOthers, sb);
                }

                if (s == c)
                {
                    continue;
                }

                Rect sr = t.BorderBoxOf(s), so = OverflowNow(t, s);
                Contributed(in sv, sb == _vpSource, in sr, in so, out Edges e);
                ol = Math.Min(ol, e.L);
                ot = Math.Min(ot, e.T);
                or = Math.Max(or, e.R);
                ob = Math.Max(ob, e.B);
            }

            // The fold has to give what the box has now; else something reaches there that is not seen here.
            if (Math.Min(ol, cOld.L) != l || Math.Min(ot, cOld.T) != tp || Math.Max(or, cOld.R) != r || Math.Max(ob, cOld.B) != b)
            {
                return Fail(Why.OverflowRule);
            }

            nl = Math.Min(ol, cNew.L);
            nt = Math.Min(ot, cNew.T);
            nr = Math.Max(or, cNew.R);
            nb = Math.Max(ob, cNew.B);
        }

        // An axis on which neither edge moved keeps what it has.
        bool keepX = nl == l && nr == r, keepY = nt == tp && nb == b;
        now = new Rect(nl, nt, keepX ? was.Width : nr - nl, keepY ? was.Height : nb - nt);
        if ((!keepX && (now.Right != nr || cOld.L < l || cOld.R > r)) || (!keepY && (now.Bottom != nb || cOld.T < tp || cOld.B > b)))
        {
            // The rectangle keeps a width, not an edge: a whole pass would hand up the unrounded edge.
            return Fail(Why.OverflowRounding);
        }

        return true;
    }

    // True when no box above the fragment holds fixed boxes (a transform, a filter): the viewport does.
    private static bool FixedToThePage(BoxTree boxes, FragmentTree t, int f)
    {
        for (int p = t.ParentOf(f); p > 0; p = t.ParentOf(p))
        {
            int box = t.BoxOf(p);
            if ((FragmentKind)t.KindOf(p) != FragmentKind.Box || box < 0)
            {
                continue;
            }

            ref readonly ComputedValues v = ref boxes.Make(box).Values;
            if (v.CreatesTransformContext || v.CreatesFilterContainingBlock)
            {
                return false;
            }
        }

        return true;
    }

    private static bool HoldsAbsoluteBoxes(BoxTree boxes, FragmentTree t, int f)
    {
        ref readonly ComputedValues v = ref boxes.Make(t.BoxOf(f)).Values;
        return v.Position != PositionKind.Static || v.WillChangePosition || v.CreatesTransformContext || (v.CreatesFilterContainingBlock && f != 0);
    }

    // ---- baseline, carried up ----

    private (int Frag, double Baseline)[] _carriedBase = new (int, double)[32];
    private int _carriedBaseCount;

    // Whether anything places a box by the first baseline of this one: a line it stands on, or a flex or grid container that aligns baselines, here or
    // through the boxes above that take their own baseline from it.
    private static bool BaselineRead(Box b)
    {
        for (Box a = b; !a.IsNull; a = a.Parent)
        {
            ref readonly ComputedValues av = ref a.Values;
            if (IsPositioned(in av) || av.Floating != FloatKind.None || (av.HidesBaseline && a.Index != b.Index))
            {
                return false;
            }

            Box p = a.Parent;
            if (p.IsNull)
            {
                return false;
            }

            if (p.Kind != BoxKind.Container || a.Level == BoxLevel.Inline || p.Context >= FormattingContext.Table)
            {
                return true;
            }

            if (p.Context is FormattingContext.Flex or FormattingContext.Grid)
            {
                ref readonly ComputedValues pv = ref p.Values;
                if (OnBaseline(av.AlignSelf) || OnBaseline(av.JustifySelf) || OnBaseline(pv.AlignItems) || OnBaseline(pv.JustifyItems) || OnBaseline(av.AlignContent))
                {
                    return true;
                }
            }
        }

        return false;
    }

    private static bool OnBaseline(AlignKind k) => k is AlignKind.Baseline or AlignKind.LastBaseline;

    // The first baselines the boxes above take from a stop box whose own changed; nothing reads them (BaselineRead), but the fragments keep them.
    private bool PlanBaselines(BoxTree boxes, FragmentTree output)
    {
        _carriedBaseCount = 0;
        for (int i = 0; i < _stopCount; i++)
        {
            int c = _stops[i].Dst;
            double was = output.BaselineOf(c), now = _stops[i].Mini.BaselineOf(0);
            while (!SameBits(was, now))
            {
                CarryBaseline(c, now);
                ref readonly ComputedValues cv = ref boxes.Make(output.BoxOf(c)).Values;
                int p = output.ParentOf(c);
                if (p < 0 || IsPositioned(in cv) || cv.Floating != FloatKind.None || (FragmentKind)output.KindOf(p) != FragmentKind.Box)
                {
                    break;
                }

                double had = BaselineNow(output, p);
                if (!FoldBaseline(boxes, output, p, c, had, was, now, out double has))
                {
                    return Fail(Why.BaselineRule, output.BoxOf(p));
                }

                was = had;
                now = has;
                c = p;
            }
        }

        return true;
    }

    private double BaselineNow(FragmentTree t, int f)
    {
        for (int i = _carriedBaseCount - 1; i >= 0; i--)
        {
            if (_carriedBase[i].Frag == f)
            {
                return _carriedBase[i].Baseline;
            }
        }

        return t.BaselineOf(f);
    }

    private void CarryBaseline(int f, double baseline)
    {
        if (_carriedBaseCount == _carriedBase.Length)
        {
            Array.Resize(ref _carriedBase, _carriedBaseCount * 2);
        }

        _carriedBase[_carriedBaseCount++] = (f, baseline);
    }

    // The first baseline of p, by the rule that gives the one it has: the first in-flow child with one in a block container, the item the
    // container takes its own from in a flex or grid container (an item without a baseline stands on its bottom edge there).
    private bool FoldBaseline(BoxTree boxes, FragmentTree t, int p, int c, double stored, double was, double now, out double result)
    {
        result = stored;
        Box pb = boxes.Make(t.BoxOf(p));
        if (pb.Kind != BoxKind.Container || pb.Values.HidesBaseline)
        {
            return pb.Kind == BoxKind.Container;
        }

        bool items = pb.Context is FormattingContext.Flex or FormattingContext.Grid;
        double first = double.NaN, next = double.NaN;
        double top = t.BorderOf(p).Top + t.PaddingOf(p).Top;
        bool flex = pb.Context == FormattingContext.Flex;
        if (items)
        {
            first = ItemBaseline(t, c, was, flex, top);
            if (!SameBits(first, stored))
            {
                return true; // it takes another item's
            }

            for (int s = t.FirstChildOf(p); s >= 0; s = t.NextSiblingOf(s))
            {
                if (s == c)
                {
                    break;
                }

                if (t.BoxOf(s) < 0 || (!IsPositioned(in boxes.Make(t.BoxOf(s)).Values) && SameBits(ItemBaseline(t, s, BaselineNow(t, s), flex, top), stored)))
                {
                    return false; // either could be the one
                }
            }

            ref readonly ComputedValues pv = ref pb.Values;
            if (flex && (pv.FlexDirection is FlexDirectionKind.RowReverse or FlexDirectionKind.ColumnReverse || pv.FlexWrap == FlexWrapKind.WrapReverse))
            {
                return false;
            }

            result = ItemBaseline(t, c, now, flex, top);
            return true;
        }

        for (int s = t.FirstChildOf(p); s >= 0; s = t.NextSiblingOf(s))
        {
            int sb = t.BoxOf(s);
            if ((FragmentKind)t.KindOf(s) != FragmentKind.Box || sb < 0)
            {
                return false;
            }

            ref readonly ComputedValues sv = ref boxes.Make(sb).Values;
            if (IsPositioned(in sv) || sv.Floating != FloatKind.None)
            {
                continue;
            }

            double y = t.BorderBoxOf(s).Y;
            double o = s == c ? was : BaselineNow(t, s), n = s == c ? now : o;
            first = double.IsNaN(first) && !double.IsNaN(o) ? y + o : first;
            next = double.IsNaN(next) && !double.IsNaN(n) ? y + n : next;
            if (!double.IsNaN(first) && !double.IsNaN(next))
            {
                break;
            }
        }

        result = next;
        return SameBits(first, stored) || (double.IsNaN(first) && double.IsNaN(stored));
    }

    private static double ItemBaseline(FragmentTree t, int s, double baseline, bool flex, double top)
    {
        Rect r = t.BorderBoxOf(s);
        double b = double.IsNaN(baseline) ? r.Height : baseline;
        return flex ? top + ((r.Y - top) + b) : r.Y + b;
    }

    // ---- writing ----

    private void WriteStops(BoxTree boxes, FragmentTree output)
    {
        for (int i = 0; i < boxes.DirtyCount; i++)
        {
            // A box above keeps its sizes, which came out the same at the row length it has; at another one nothing was compared.
            if (boxes.DirtyAt(i) is var d && _clearedAt[d] != _askStamp && d < _alt.Length)
            {
                _alt[d].Held = false;
            }
        }

        // Each stop box is written over the fragments it had, all into one change list and one step of the tree's version; the list then takes what the
        // boxes above get from them.
        for (int i = 0; i < _stopCount; i++)
        {
            ref Stop s = ref _stops[i];
            if (s.Reshaped)
            {
                output.SpliceReshaped(s.Mini, s.Dst, Delta);
            }
            else
            {
                output.Splice(s.Mini, s.Dst, Delta, more: i > 0);
            }
        }

        // What reads the tree by the one subtree a splice rewrote (the hit index) reads all of it when more was written than that subtree.
        bool wider = _stopCount > 1;

        // One box alone, and its overflow went into boxes above: the next layout may take it back (TakesBack). The caller counts this layout.
        bool lend = _stopCount == 1 && _carriedCount > 1;
        _lentCount = 0;
        _lentSerial = lend ? _layoutSerial + 1 : -1;
        _lentBox = lend ? _stops[0].Box : -1;
        _lentEdges = _stopOld;
        _lentBorder = _stopBorder;
        for (int i = 0; i < _carriedCount; i++)
        {
            (int f, Rect ov) = _carried[i];
            Rect was = output.OverflowOf(f);
            if (lend && i > 0)
            {
                if (_lentCount == _lent.Length)
                {
                    Array.Resize(ref _lent, _lentCount * 2);
                }

                _lent[_lentCount++] = new Lent { Frag = f, Box = output.BoxOf(f), Before = was, After = ov };
            }

            if (was.Equals(ov))
            {
                continue;
            }

            wider = true;
            output.SetScrollableOverflow(new Fragment(output, f), ov);
            Delta.Add(f, LayoutDelta.OverflowOnly);
            CarryIntoRecord(boxes, output, f, in was, in ov);
        }

        for (int i = 0; i < _carriedBaseCount; i++)
        {
            (int f, double baseline) = _carriedBase[i];
            double was = output.BaselineOf(f);
            if (SameBits(was, baseline))
            {
                continue;
            }

            // Nothing reads it (PlanBaselines), so nothing below the box stands anywhere else: changed, not moved.
            wider = true;
            output.SetBaseline(new Fragment(output, f), baseline);
            Delta.Add(f, LayoutDelta.Changed);
            ref MemoEntry e = ref _m[output.BoxOf(f)];
            e.Valid &= SameBits(e.FirstBaseline, was);
            e.FirstBaseline = baseline;
        }

        if (wider)
        {
            output.ForgetSplice();
        }

        _hits = 0;
        _stores = 0;
        ContainedLayouts++;
        ContainedRefusal = null;
        boxes.ClearDirty();
    }

    // The record of a box above says what its children left in its frame, and closing the box makes the fragment's overflow of it. Where the two are the same figures (no
    // positioned boxes or floats, no end padding added) the record takes the new ones; otherwise it holds no longer.
    private void CarryIntoRecord(BoxTree boxes, FragmentTree output, int f, in Rect was, in Rect now)
    {
        int box = output.BoxOf(f);
        ref MemoEntry e = ref _m[box];
        ref readonly ComputedValues v = ref boxes.Make(box).Values;
        e.Valid &= boxes.HazardOf(box) == 0 && !v.IsScrollContainer && !v.HasLayoutOrPaintContainment && e.OvL == was.X && e.OvT == was.Y && e.OvR == was.Right
            && Math.Max(e.OvB, output.BorderBoxOf(f).Height) == was.Bottom;
        e.OvL = now.X;
        e.OvT = now.Y;
        e.OvR = now.Right;
        e.OvB = now.Bottom;
    }
}

public sealed partial class FragmentTree
{
    // More than one subtree was rewritten, or fragments above the one that was: what indexes the tree looks at all of it again.
    internal void ForgetSplice() => SpliceVersion = -1;

    internal bool SameGridTracks(int d, FragmentTree o, int s)
    {
        ReadOnlySpan<double> a = _gtTotal > 0 && d < _gtCount.Length ? _gt.AsSpan(_gtFirst[d], _gtCount[d]) : default;
        ReadOnlySpan<double> b = o._gtTotal > 0 && s < o._gtCount.Length ? o._gt.AsSpan(o._gtFirst[s], o._gtCount[s]) : default;
        return a.SequenceEqual(b);
    }

    // Gives fragment d the used track sizes fragment s of source has (getComputedStyle reads them), in d's own slots when they fit.
    private void OverwriteGridTracks(FragmentTree source, int s, int d)
    {
        int n = source._gtTotal > 0 && s < source._gtCount.Length ? source._gtCount[s] : 0;
        int had = _gtTotal > 0 && d < _gtCount.Length ? _gtCount[d] : 0;
        if (n == 0)
        {
            DropGridTracks(d);
            return;
        }

        if (n <= had)
        {
            source._gt.AsSpan(source._gtFirst[s], n).CopyTo(_gt.AsSpan(_gtFirst[d]));
            _gtCount[d] = n;
            return;
        }

        bool cols = source.TryGridTracks(s, 0, out ReadOnlySpan<double> c, out int cb, out int ce);
        bool rows = source.TryGridTracks(s, 1, out ReadOnlySpan<double> r, out int rb, out int re);
        SetGridTracks(d, cols, cb, ce, c, rows, rb, re, r, source.GridAreaBasis(s));
    }
}
