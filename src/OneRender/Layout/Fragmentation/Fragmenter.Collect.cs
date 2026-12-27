using OneRender.Style;
using OneRender.Tree;

namespace OneRender.Layout;

internal sealed partial class Fragmenter
{
    private struct Walk
    {
        public int Frag;
        public int Next;
        public double Top;
        public int PrevFrag;

        /// <summary>The last in-flow child with a block size: the box whose page name counts for a name change (a box with no height has no page of its own).</summary>
        public int NameFrag;
        public double PrevBottom;

        /// <summary>The lowest margin-box bottom of a float inside this box (itself or a nested block), in strip coordinates; negative infinity when none.</summary>
        public double FloatReach;
        public int Lines;
        public int LineNo;
        public double PrevLineBottom;

        /// <summary>The line fragment that ends at <see cref="PrevLineBottom"/>, or -1.</summary>
        public int PrevLineFrag;

        /// <summary>The text-box-trim sides (bit 0 start, bit 1 end) that apply to every fragment of the box rather than to its first and last only (CSS Inline 3 section 6.2).</summary>
        public byte TrimBits;

        // Column sets between spanners: only the first set trims its start and only the last its end (see Visit).
        public byte RootTrim;
        public bool TrimInit;
        public bool SpannerSeen;
        public bool PastLastSpanner;
        public int LastSpanner;
        public bool AvoidUp;

        /// <summary>Inside an avoid box that is itself inside another, so a break here breaks both rules.</summary>
        public bool AvoidTwice;

        /// <summary>
        /// Inside an avoid box that fits a fragmentainer, which is never cut through its content. One too tall for any only ranks the
        /// breaks inside it (CSS Fragmentation 3 section 4.4: a rule that cannot be kept is dropped).
        /// </summary>
        public bool KeptWhole;

        /// <summary>Inside an avoid box too tall for any page, and where the outermost such box starts.</summary>
        public bool InTall;
        public double TallTop;
        public double CloneTop;
        public double CloneBottom;
        public int Orphans;
        public int Widows;
        public double ContentW;
        public bool IsRoot;

        /// <summary>The strip offset below which in-flow content of this box overflows it (the border-box bottom of the nearest ancestor that has one; infinity at the root): overflow is not part of the flow that breaks are chosen in.</summary>
        public double ClipBottom;
        /// <summary>Whether this box or an ancestor below the container clips its overflow, or is a multicol container of its own (repeated table sections are left to pages there).</summary>
        public bool InClipOrMulticol;

        /// <summary>A flex container: its children may sit side by side, so a break needs every earlier child to end above it.</summary>
        public bool Overlapping;

        /// <summary>Inside a table row: breaks here split the cells, so they rank with the avoid-rule breaks (level 2) but fillers stay usable.</summary>
        public bool RowUp;

        /// <summary>Inside a table row whose cells hold nothing but blocks and lines that grow with their content (see <see cref="PlainContent"/>).</summary>
        public bool PlainRow;

        /// <summary>In a table or row group: how far down the cells of the rows walked so far reach.</summary>
        public double SpanReach;

        /// <summary>The strip offset of the bottom of the table row this walk is inside (see <see cref="RowUp"/>).</summary>
        public double RowBottom;

        /// <summary>The block size of the table row this walk is inside (see <see cref="RowUp"/>).</summary>
        public double RowH;

        /// <summary>The candidate added for the start of the current flex line, or -1.</summary>
        public int LineCand;

        /// <summary>When the children are walked in block order instead of tree order (reversed flex containers): the next and the end position in the order pool.</summary>
        public int OrderPos;
        public int OrderEnd;

        /// <summary>The largest bottom edge (margin edge) of floats seen since the last in-flow child: they sit before the next break, so they must end above it (CSS2 section 9.5, Fragmentation 3 section 5.1).</summary>
        public double FloatBottom;
    }

    private struct Filler
    {
        public double Top;
        public double Bottom;
        public double CloneTop;
        public double CloneBottom;

        /// <summary>Border plus padding at the top and bottom of an empty box: a break cannot fall inside them (Fragmentation 3 section 4.1).</summary>
        public double EdgeTop;
        public double EdgeBottom;

        /// <summary>The box has size containment: it is only cut when it is taller than a fragmentainer.</summary>
        public bool Mono;

        /// <summary>The filler is the trailing margin of the last child of a box with an automatic height: a break inside it ends the box there and drops the rest of the margin (Break 3 section 5.2).</summary>
        public bool TrailingMargin;

        /// <summary>A float that may break: when it reaches past the end of a fragmentainer it is cut there, like a block (Fragmentation 3 section 5.1).</summary>
        public bool BreakableFloat;

        /// <summary>The box is only cut when too tall because of <c>break-inside: avoid</c>; unlike size containment that does not make it monolithic (CSS Break 3 section 3.3).</summary>
        public bool Avoidable;

        /// <summary>For a filler that is only the empty tail of an avoid-inside box (its minimum or fixed block size past the content): the box's whole height, which is what decides whether the box is taller than a fragmentainer. 0 when the filler is the whole box.</summary>
        public double Span;

        /// <summary>The filler is the room after the last child of a box (see EndGap): a break may fall at its very top, right after that child.</summary>
        public bool TailGap;

        /// <summary>
        /// The room is inside an avoid box too tall for any page: a break before that box is still preferred to a cut in it, so the box
        /// first starts a new page.
        /// </summary>
        public bool InTall;
        public double TallTop;

        /// <summary>For a <see cref="TailGap"/> filler, the strip offset of the box's top.</summary>
        public double BoxTop;

        /// <summary>The filler is the room before a table's bottom captions: a break may also fall at its very end, before them.</summary>
        public bool ToCaption;

        /// <summary>The box is inside a table row: it is cut only when no break between rows is available (CSS Tables 3 §17).</summary>
        public bool InRow;

        /// <summary>Border-box bottom of the nearest ancestor with a fixed size (infinity when none; 0 for fillers that do not record one): below it the box is overflow, which is cut only when no break between boxes is available (CSS Break 3 section 5.1: overflow is not part of the flow that breaks are chosen in).</summary>
        public double Clip;

        /// <summary>For a filler inside a table row: the strip offset of the row's bottom.</summary>
        public double RowBottom;
    }

    private struct Span2
    {
        public double Top;
        public double Bottom;
    }

    private BreakCandidate[] _c = new BreakCandidate[64];
    private int _cn;
    private int[] _last0 = new int[64];
    private int[] _last1 = new int[64];
    private int[] _last2 = new int[64];
    private int[] _nextForced = new int[65];
    private Filler[] _fillers = new Filler[16];

    // Whether the container being collected is filled in order (not balanced): only then is a float cut where its column ends.
    private bool _floatsBreak;
    private int _fn;
    private Span2[] _floats = new Span2[16];
    private int _flN;

    // Floats reaching below the in-flow block that contains them (strip coordinates by fragment): the block's fragmentainer range grows to hold them.
    private readonly Dictionary<int, double> _floatReach = new();
    private Walk[] _walk = new Walk[32];
    private int[] _fo = new int[16];
    private int _foN;
    private int _wsp;
    private int _steps;

    // Per row of the container (rows are separated by column-span: all boxes): extents of the children that belong to it.
    private double[] _rowFirst = new double[8];
    private double[] _rowLast = new double[8];
    private bool[] _rowHas = new bool[8];

    // The row so far holds only positioned boxes, whose block offset is not final until they are placed after the plan: real content replaces them.
    private bool[] _rowSoft = new bool[8];
    private SpannerRecord[] _spanTmp = new SpannerRecord[4];
    private int _spanTmpN;
    private bool _spannersOn;

    internal int CandidateCount => _cn;

    // A table whose header or footer group a page break repeats (CSS 2 §17.5.2.2, CSS Tables 3 §9.1): the group is copied to the top
    // (header) or bottom (footer) of every page the table continues on, so its height is reserved there like a cloned border.
    private struct RepeatRecord
    {
        public int Box;
        public int Header;
        public double HeaderReserve;
        public int Footer;
        public double FooterReserve;
    }

    private readonly List<RepeatRecord> _repeats = [];

    // The tables of a paged cut, whose row groups are sized to their rows after it (see FitRowGroups).
    private readonly List<int> _pageTables = [];

    // CSS Tables 3 §9.1: a group repeats only when it avoids breaks inside and is at most a quarter of the page or column high, which leaves at least half of
    // each to the rows. For pages the limit is only known once the page sizes are, so the collection remembers the tallest group it repeats and the
    // shortest it leaves alone, and PlanPages collects again when the limit falls on the other side of either.
    private double _repeatLimit = double.PositiveInfinity;

    // As for repeated groups: the tallest page decides which break-inside: avoid boxes can be kept whole.
    private double _avoidLimit = double.PositiveInfinity;
    private double _tallestKept;
    private double _shortestTooTall = double.PositiveInfinity;

    private static int AvoidLevel(in Walk w) => w.AvoidTwice ? 3 : w.AvoidUp || w.RowUp ? 2 : 0;

    private bool FitsAPage(double height)
    {
        if (_kind != FragmentationKind.Page)
        {
            return true;
        }

        if (height > _avoidLimit + Eps)
        {
            _shortestTooTall = Math.Min(_shortestTooTall, height);
            return false;
        }

        _tallestKept = Math.Max(_tallestKept, height);
        return true;
    }
    private double _tallestRepeated;
    private double _shortestNotRepeated = double.PositiveInfinity;

    /// <summary>
    /// Walks the in-flow children of <paramref name="root"/> (a container whose content was laid out as one tall strip) and collects
    /// the possible break points (§4.1 classes A and B; class C points are not used), the boxes with room to break inside (empty
    /// boxes with a height), floats, and, when asked, the top-level <c>column-span: all</c> boxes that split the flow into rows.
    /// </summary>
    /// <param name="tree">The fragment tree.</param>
    /// <param name="root">The fragment whose children are the strip.</param>
    /// <param name="contentTop">The offset of the strip's top inside the root's border box; strip coordinates start at 0 there.</param>
    /// <param name="kind">Which break values force and discourage breaks.</param>
    /// <param name="spanners">Whether top-level <c>column-span: all</c> children end a row.</param>
    /// <param name="ct">Checked every few hundred fragments.</param>
    internal void Collect(FragmentTree tree, int root, double contentTop, FragmentationKind kind, bool spanners, CancellationToken ct) =>
        CollectCore(tree, root, contentTop, kind, spanners, default, false, ct);

    private void CollectCore(FragmentTree tree, int root, double contentTop, FragmentationKind kind, bool spanners, ReadOnlySpan<int> only, bool sub, CancellationToken ct)
    {
        _t = tree;
        UseBoxes(tree.Boxes);
        _kind = kind;
        // CSS Overflow 4 section 5.3.3: a multicol container that discards its overflow has no later fragment to hold the widows of a
        // paragraph, so the widows rule cannot push lines out of the last column that stays.
        _noWidows = kind == FragmentationKind.Column && _boxes.Make(tree.BoxOf(root)).Values.Ext.Continue == 1;
        _cn = 0;
        _fn = 0;
        _flN = 0;
        _floatReach.Clear();
        _spanTmpN = 0;
        _repeats.Clear();
        _pageTables.Clear();
        _tallestRepeated = 0;
        _shortestNotRepeated = double.PositiveInfinity;
        _spannersOn = spanners;
        _steps = 0;
        ResetRow(0);
        _wsp = 0;
        _foN = 0;
        _flexN = sub ? _flexN : 0;
        PushWalk(root, -contentTop, true, default, tree.FirstChildOf(root));
        if (only.Length > 0)
        {
            // Only these children of the root are the flow (the items of one flex line of a column container).
            if (_fo.Length < only.Length)
            {
                Array.Resize(ref _fo, only.Length * 2);
            }

            only.CopyTo(_fo);
            _foN = only.Length;
            _walk[0].OrderPos = 0;
            _walk[0].OrderEnd = only.Length;
            _walk[0].Next = only[0];
        }

        while (_wsp > 0)
        {
            int top = _wsp - 1;
            int c = _walk[top].Next;
            if (c < 0)
            {
                if (!_walk[top].IsRoot && _walk[top].FloatReach > double.NegativeInfinity)
                {
                    double reach = _walk[top].FloatReach;
                    if (reach > _walk[top].Top + _t.BorderBoxOf(_walk[top].Frag).Height + Eps)
                    {
                        _floatReach[_walk[top].Frag] = reach;
                    }

                    _walk[top - 1].FloatReach = Math.Max(_walk[top - 1].FloatReach, reach);
                }

                EndGap(top);
                _wsp--;
                continue;
            }

            if (_walk[top].OrderEnd > 0)
            {
                _walk[top].Next = ++_walk[top].OrderPos < _walk[top].OrderEnd ? _fo[_walk[top].OrderPos] : -1;
            }
            else
            {
                _walk[top].Next = tree.NextSiblingOf(c);
            }

            if ((++_steps & 1023) == 0)
            {
                ct.ThrowIfCancellationRequested();
            }

            Visit(top, c);
        }

        if (!sub)
        {
            ComputeOofExtent(root, -contentTop);
        }
    }

    // §4.1 class C: the room between the last child and the end of the box's content (a fixed height, bottom padding) has no content
    // in it, so it can be cut anywhere, like an empty box.
    private void EndGap(int wi)
    {
        ref Walk w = ref _walk[wi];
        if (w.IsRoot)
        {
            return;
        }

        Box box = _boxes.Make(_t.BoxOf(w.Frag));
        bool avoidSelf = AvoidInside(box.Values.BreakInside);
        bool ancestorAvoids = wi > 0 && _walk[wi - 1].KeptWhole;
        if (ancestorAvoids || (w.KeptWhole && !(avoidSelf && _kind == FragmentationKind.Column)) || (w.PlainRow && box.Context == FormattingContext.TableCell && !avoidSelf))
        {
            return;
        }

        double last = double.NegativeInfinity;
        if (w.PrevFrag >= 0)
        {
            last = w.PrevBottom;
        }

        if (w.LineNo > 0)
        {
            last = Math.Max(last, w.PrevLineBottom);
        }

        Rect bb = _t.BorderBoxOf(w.Frag);
        Insets border = _t.BorderOf(w.Frag), pad = _t.PaddingOf(w.Frag);
        double end = w.Top + bb.Height - border.Bottom - pad.Bottom;
        ref readonly ComputedValues bv = ref box.Values;
        // The bottom padding and border stay together: a break that would fall among them falls before them instead, at the content's end,
        // as shipping browsers do. A cloned decoration repeats them anyway.
        double tail = !avoidSelf && bv.BoxDecorationBreak != BoxDecorationBreakKind.Clone && box.Context is FormattingContext.Block or FormattingContext.FlowRoot or FormattingContext.Grid
            ? border.Bottom + pad.Bottom : 0;
        if (double.IsNegativeInfinity(last) || end - last < -Eps || (end - last <= Eps && tail <= Eps))
        {
            return;
        }

        if (_fn == _fillers.Length)
        {
            Array.Resize(ref _fillers, _fillers.Length * 2);
        }

        // Break 3 section 3.3 as shipping browsers apply it: a break-inside: avoid box whose content fits a column but whose minimum or fixed
        // block size does not is cut only in that empty tail, and as monolithic overflow: it starts the next column when a break before it
        // is available, and carries on in the columns after it.
        bool trailingMargin = _kind == FragmentationKind.Column && !avoidSelf && bv.Height.Kind == LengthKind.Auto && bv.MinHeight.Kind is LengthKind.Auto or LengthKind.Px && (bv.MinHeight.Kind == LengthKind.Auto || bv.MinHeight.Value <= 0)
            && box.Context is FormattingContext.Block or FormattingContext.FlowRoot && w.PrevFrag >= 0 && w.LineNo == 0 && Math.Abs(w.PrevBottom - last) <= Eps;
        if (trailingMargin)
        {
            // The gap must be the last child's own bottom margin and nothing else.
            Length mb = _boxes.Make(_t.BoxOf(w.PrevFrag)).Values.MarginBottom;
            trailingMargin = mb.Kind == LengthKind.Px && Math.Abs(mb.Value - (end - last)) <= Eps;
        }

        _fillers[_fn++] = new Filler { Top = last, Bottom = end + tail, EdgeBottom = tail, CloneTop = w.CloneTop, CloneBottom = w.CloneBottom, Mono = avoidSelf, Avoidable = avoidSelf, Span = avoidSelf ? bb.Height : 0, TrailingMargin = trailingMargin, TailGap = true, BoxTop = w.Top, InTall = w.InTall, TallTop = w.TallTop };
    }

    private void ResetRow(int r)
    {
        _rowFirst = Grown(_rowFirst, r + 1);
        _rowLast = Grown(_rowLast, r + 1);
        _rowHas = Grown(_rowHas, r + 1);
        _rowSoft = Grown(_rowSoft, r + 1);
        _rowSoft[r] = false;
        _rowFirst[r] = 0;
        _rowLast[r] = 0;
        _rowHas[r] = false;
    }

    internal bool RowHasChildren(int r) => _rowHas[r];

    internal double RowFirst(int r) => _rowFirst[r];

    internal double RowLast(int r) => _rowLast[r];

    internal int SpannerCount => _spanTmpN;

    internal SpannerRecord SpannerAt(int i) => _spanTmp[i];

    private void NoteRowChild(double top, double bottom, bool soft = false)
    {
        int r = _spanTmpN;
        if (soft)
        {
            if (!_rowHas[r])
            {
                _rowHas[r] = true;
                _rowSoft[r] = true;
                _rowFirst[r] = top;
                _rowLast[r] = Math.Max(top, bottom);
            }

            return;
        }

        if (_rowSoft[r])
        {
            _rowSoft[r] = false;
            _rowHas[r] = false;
        }

        if (!_rowHas[r])
        {
            _rowHas[r] = true;
            _rowFirst[r] = top;
            _rowLast[r] = Math.Max(top, bottom);
        }
        else
        {
            _rowFirst[r] = Math.Min(_rowFirst[r], top);
            _rowLast[r] = Math.Max(_rowLast[r], bottom);
        }
    }

    // The lines of the anonymous blocks joined to `frag` through blocks that split an inline box: `before` lines come before it and `lines`
    // becomes the total of the run.
    private void SplitRunLines(int frag, ref int before, ref int lines)
    {
        int parent = _t.ParentOf(frag);
        if (parent < 0)
        {
            return;
        }

        int run = 0, own = lines, total = 0, guard = 0;
        bool inRun = false, seen = false;
        int pending = 0;
        for (int c = _t.FirstChildOf(parent); c >= 0 && ++guard < 100_000; c = _t.NextSiblingOf(c))
        {
            if ((FragmentKind)_t.KindOf(c) != FragmentKind.Box)
            {
                continue;
            }

            Box cb = _boxes.Make(_t.BoxOf(c));
            if (cb.IsAnonymous)
            {
                int n = 0;
                for (int l = _t.FirstChildOf(c); l >= 0; l = _t.NextSiblingOf(l))
                {
                    if ((FragmentKind)_t.KindOf(l) == FragmentKind.Line)
                    {
                        n++;
                    }
                }

                if (!inRun)
                {
                    inRun = true;
                    run = 0;
                    total = 0;
                    seen = false;
                    pending = 0;
                }

                total += pending + n;
                pending = 0;
                if (c == frag)
                {
                    seen = true;
                    before = run;
                }
                else if (!seen)
                {
                    run += n;
                }
            }
            else if (inRun && _boxes.SplitOriginOf(_t.BoxOf(c)) >= 0)
            {
                pending = 1;
                if (!seen)
                {
                    run += 1;
                }
            }
            else
            {
                if (seen)
                {
                    break;
                }

                inRun = false;
            }
        }

        if (seen && total > own)
        {
            lines = total;
        }
        else
        {
            before = 0;
        }
    }

    private void PushWalk(int frag, double top, bool isRoot, in Walk parent, int firstChild)
    {
        if (_wsp == _walk.Length)
        {
            Array.Resize(ref _walk, _walk.Length * 2);
        }

        Box box = _boxes.Make(_t.BoxOf(frag));
        ref readonly ComputedValues v = ref box.Values;
        Rect bb = _t.BorderBoxOf(frag);
        Insets border = _t.BorderOf(frag), pad = _t.PaddingOf(frag);
        int lines = 0;
        for (int c = firstChild; c >= 0; c = _t.NextSiblingOf(c))
        {
            if ((FragmentKind)_t.KindOf(c) == FragmentKind.Line)
            {
                lines++;
            }
        }

        // A block inside an inline box splits it, but the lines before and after it still belong to one inline formatting context
        // as far as orphans and widows go (CSS Fragmentation 3 §3.3, CSS2 §9.2.1.1): the anonymous blocks around such a block count
        // their lines together, and the block counts as a line.
        int lineBase = 0;
        if (box.IsAnonymous && !isRoot)
        {
            SplitRunLines(frag, ref lineBase, ref lines);
        }

        var w = new Walk
        {
            Frag = frag,
            Next = firstChild,
            Top = top,
            PrevFrag = -1,
            FloatReach = double.NegativeInfinity,
            NameFrag = -1,
            LineNo = lineBase,
            Lines = lines,
            Orphans = v.Orphans,
            Widows = _noWidows ? 1 : v.Widows,
            ContentW = Math.Max(0, bb.Width - border.Horizontal - pad.Horizontal),
            IsRoot = isRoot,
            ClipBottom = isRoot || _kind != FragmentationKind.Column ? double.PositiveInfinity : Math.Min(parent.ClipBottom, top + bb.Height),
            Overlapping = box.Context is FormattingContext.Flex or FormattingContext.Grid or FormattingContext.TableRow,
            LineCand = -1,
            PrevLineFrag = -1,
            FloatBottom = double.NegativeInfinity,
            InClipOrMulticol = !isRoot && (parent.InClipOrMulticol || (v.OverflowY != OverflowKind.Visible && box.Index != _viewportSource) || v.IsMulticol),
        };
        if (_kind == FragmentationKind.Column)
        {
            // A multi-column container trims the first and last line of every column; a box inside trims per fragment only when it clones
            // its decoration, and its own request on a side replaces the container's on that side (innermost wins).
            byte requested = (byte)(v.Ext.TextBoxTrim & 3);
            bool cloned = v.BoxDecorationBreak == BoxDecorationBreakKind.Clone;
            w.TrimBits = isRoot ? requested : (byte)((parent.TrimBits & ~requested) | (cloned ? requested : 0));
        }
        if (w.Overlapping)
        {
            OrderChildren(ref w, firstChild);
        }

        if (!isRoot)
        {
            bool clone = v.BoxDecorationBreak == BoxDecorationBreakKind.Clone;
            bool avoids = AvoidInside(v.BreakInside);
            w.AvoidTwice = parent.AvoidTwice || (parent.AvoidUp && avoids);
            w.AvoidUp = parent.AvoidUp || avoids;
            bool fits = avoids && FitsAPage(bb.Height);
            w.KeptWhole = parent.KeptWhole || fits;
            (w.InTall, w.TallTop) = !parent.InTall && avoids && !fits ? (true, top) : (parent.InTall, parent.TallTop);
            w.RowUp = parent.RowUp || box.Context == FormattingContext.TableRow;
            w.PlainRow = box.Context == FormattingContext.TableRow ? !SpannedFromAbove(frag) && PlainContent(frag) : parent.PlainRow;
            w.RowBottom = box.Context == FormattingContext.TableRow ? top + bb.Height : parent.RowBottom;
            w.RowH = box.Context == FormattingContext.TableRow ? bb.Height : parent.RowH;
            w.CloneTop = parent.CloneTop + (clone ? border.Top + pad.Top : 0);
            w.CloneBottom = parent.CloneBottom + (clone ? border.Bottom + pad.Bottom : 0);
        }

        if (!isRoot && box.Context == FormattingContext.Table && !v.IsScrollContainer && !v.IsMulticol && (_kind == FragmentationKind.Page || (!w.InClipOrMulticol && !_collectNested)))
        {
            NoteRepeats(frag, box, ref w);
            if (_kind == FragmentationKind.Page)
            {
                _pageTables.Add(box.Index);
            }
        }

        if (!isRoot && box.Context is FormattingContext.Flex or FormattingContext.Grid && !v.IsGridLanes)
        {
            StartGap(in w, firstChild);
        }

        _walk[_wsp++] = w;
    }

    // Break 3 section 4.1 class C: alignment can leave room between the content edge of a flex or grid container and its first items,
    // which holds nothing and so can be cut anywhere.
    private void StartGap(in Walk w, int firstChild)
    {
        if (w.AvoidUp || w.KeptWhole)
        {
            return;
        }

        double first = double.PositiveInfinity;
        for (int c = firstChild; c >= 0; c = _t.NextSiblingOf(c))
        {
            if (InFlowBox(c))
            {
                first = Math.Min(first, _t.BorderBoxOf(c).Y);
            }
        }

        double edge = _t.BorderOf(w.Frag).Top + _t.PaddingOf(w.Frag).Top;
        if (double.IsPositiveInfinity(first) || first - edge <= Eps)
        {
            return;
        }

        if (_fn == _fillers.Length)
        {
            Array.Resize(ref _fillers, _fillers.Length * 2);
        }

        _fillers[_fn++] = new Filler { Top = w.Top + edge, Bottom = w.Top + first, CloneTop = w.CloneTop, CloneBottom = w.CloneBottom };
        Add(w.Top + first, w.Top + first, in w, AvoidLevel(in w), false, false, BreakBits.None);
    }

    // Items of a reversed flex container (column-reverse, wrap-reverse) come after one another in the tree but not in block order, and
    // a break has to be offered between them in block order. The children are put in block order (stable) in a pool when they are not.
    private void OrderChildren(ref Walk w, int firstChild)
    {
        int n = 0;
        bool sorted = true;
        double prev = double.NegativeInfinity;
        for (int c = firstChild; c >= 0; c = _t.NextSiblingOf(c))
        {
            double y = _t.BorderBoxOf(c).Y;
            if (y < prev - Eps)
            {
                sorted = false;
            }

            prev = Math.Max(prev, y);
            n++;
        }

        if (sorted || n < 2)
        {
            return;
        }

        if (_foN + n > _fo.Length)
        {
            Array.Resize(ref _fo, Math.Max(_fo.Length * 2, _foN + n));
        }

        int start = _foN, i = start;
        for (int c = firstChild; c >= 0; c = _t.NextSiblingOf(c))
        {
            _fo[i++] = c;
        }

        _foN += n;
        // Insertion order is the tie-break: sort a copy of (y, position) pairs.
        var keys = new double[n];
        var pos = new int[n];
        for (int k = 0; k < n; k++)
        {
            keys[k] = _t.BorderBoxOf(_fo[start + k]).Y;
            pos[k] = k;
        }

        Array.Sort(pos, (a, b) =>
        {
            int cmp = keys[a].CompareTo(keys[b]);
            return cmp != 0 ? cmp : a.CompareTo(b);
        });
        var tmp = new int[n];
        for (int k = 0; k < n; k++)
        {
            tmp[k] = _fo[start + pos[k]];
        }

        Array.Copy(tmp, 0, _fo, start, n);
        w.Next = tmp[0];
        w.OrderPos = start;
        w.OrderEnd = start + n;
    }

    private void NoteRepeats(int table, Box box, ref Walk w)
    {
        int header = -1, footer = -1;
        double headerReserve = 0, footerReserve = 0;
        double prevBottom = double.NaN;
        double outer = w.CloneTop + w.CloneBottom;
        for (int g = _t.FirstChildOf(table); g >= 0; g = _t.NextSiblingOf(g))
        {
            if ((FragmentKind)_t.KindOf(g) != FragmentKind.Box)
            {
                continue;
            }

            Box gb = _boxes.Make(_t.BoxOf(g));
            Rect r = _t.BorderBoxOf(g);
            if (gb.Context == FormattingContext.TableHeaderGroup && header < 0 && AvoidInside(gb.Values.BreakInside) && Repeatable(r.Height, outer))
            {
                header = g;
                headerReserve = r.Height;
                for (int n = _t.NextSiblingOf(g); n >= 0; n = _t.NextSiblingOf(n))
                {
                    if ((FragmentKind)_t.KindOf(n) == FragmentKind.Box && _boxes.Make(_t.BoxOf(n)).Context is not FormattingContext.TableCaption)
                    {
                        headerReserve = Math.Max(headerReserve, _t.BorderBoxOf(n).Y - r.Y);
                        break;
                    }
                }
            }
            else if (gb.Context == FormattingContext.TableFooterGroup && footer < 0 && AvoidInside(gb.Values.BreakInside) && Repeatable(r.Height, outer))
            {
                footer = g;
                footerReserve = r.Height + (double.IsNaN(prevBottom) ? 0 : Math.Max(0, r.Y - prevBottom));
            }

            if (gb.Context is not (FormattingContext.TableFooterGroup or FormattingContext.TableCaption))
            {
                // Anonymous row groups wrap content that is not a row, so any box of the table's grid counts.
                prevBottom = r.Bottom;
            }
        }

        if (header < 0 && footer < 0)
        {
            return;
        }

        w.CloneTop += headerReserve;
        w.CloneBottom += footerReserve;
        _repeats.Add(new RepeatRecord { Box = box.Index, Header = header, HeaderReserve = headerReserve, Footer = footer, FooterReserve = footerReserve });
    }

    // outer is the room that tables and cloned boxes around this table already take in every fragmentainer. A table nested in them repeats a
    // group only while that and the group stay within half a page, so no depth of nesting fills the page with repeats.
    private bool Repeatable(double height, double outer)
    {
        double needed = Math.Max(height, (outer + height) / 2);
        if (needed > _repeatLimit + Eps)
        {
            _shortestNotRepeated = Math.Min(_shortestNotRepeated, needed);
            return false;
        }

        _tallestRepeated = Math.Max(_tallestRepeated, needed);
        return true;
    }

    private readonly List<int> _plainStack = [];

    // Whether a cell of an earlier row reaches into this one, and notes how far this row's own cells reach for the rows after it.
    // The row's parent is the walk on top of the stack. A cell spans rows of its own group only.
    private bool SpannedFromAbove(int row)
    {
        ref Walk group = ref _walk[_wsp - 1];
        double top = _t.BorderBoxOf(row).Y;
        bool spanned = group.SpanReach > top + Eps;
        for (int cell = _t.FirstChildOf(row); cell >= 0; cell = _t.NextSiblingOf(cell))
        {
            group.SpanReach = Math.Max(group.SpanReach, top + _t.BorderBoxOf(cell).Bottom);
        }

        return spanned;
    }

    // Whether every break inside the row can be found among its lines and blocks. Only then may a cut be refused because a
    // neighbouring cell has content there: a float, a positioned or clipped box, a replaced element or a box of a set height may be
    // taller than the page and hold no break point, and then the empty room of any cell has to stay a place to cut, or what lies
    // beyond the page is lost. A nested table ends the search, so each fragment is looked at for one row only.
    private bool PlainContent(int row)
    {
        _plainStack.Clear();
        for (int cell = _t.FirstChildOf(row); cell >= 0; cell = _t.NextSiblingOf(cell))
        {
            // A cell that reaches past its row spans others.
            if (_t.BorderBoxOf(cell).Bottom > _t.BorderBoxOf(row).Height + Eps)
            {
                return false;
            }

            _plainStack.Add(cell);
        }

        for (int i = 0; i < _plainStack.Count; i++)
        {
            for (int c = _t.FirstChildOf(_plainStack[i]); c >= 0; c = _t.NextSiblingOf(c))
            {
                if ((FragmentKind)_t.KindOf(c) == FragmentKind.Box && !PlainBox(_boxes.Make(_t.BoxOf(c))))
                {
                    return false;
                }

                _plainStack.Add(c);
            }
        }

        return true;
    }

    private bool PlainBox(Box box)
    {
        if (box.Kind is BoxKind.Replaced || box.Context is not (FormattingContext.None or FormattingContext.Block))
        {
            return false;
        }

        if (box.Kind != BoxKind.Container || box.IsAnonymous)
        {
            return true;
        }

        ref readonly ComputedValues v = ref box.Values;
        return !v.IsOutOfFlow && v.Position == PositionKind.Static && v.Height.Kind == LengthKind.Auto
            && (v.MinHeight.Kind == LengthKind.Auto || v.MinHeight.Value == 0) && v.MarginTop.Value >= 0 && v.MarginBottom.Value >= 0
            && !v.IsScrollContainer && !v.IsMulticol && !v.HasSizeContainment && !AvoidInside(v.BreakInside)
            && ((Map(v.BreakBefore) | Map(v.BreakAfter)) & ForcedMask) == 0;
    }

    // CSS Break 3 section 4.1, class C: a table row can be cut in the room no cell has content in, above the highest content (where
    // vertical-align moves it down) and below the lowest. The cells stand side by side, so room that is empty in one cell alone is
    // not empty: a cut there would go through the content of its neighbours. The row does this for its cells, once.
    private void RowGaps(int wi)
    {
        ref Walk w = ref _walk[wi];
        double height = _t.BorderBoxOf(w.Frag).Height;
        double top = 0, bottom = height, firstTop = double.PositiveInfinity, lastBottom = double.NegativeInfinity;
        for (int cell = _t.FirstChildOf(w.Frag); cell >= 0; cell = _t.NextSiblingOf(cell))
        {
            // A cell that avoids breaks inside keeps its own room whole, and with it the row's.
            if (AvoidInside(_boxes.Make(_t.BoxOf(cell)).Values.BreakInside))
            {
                return;
            }

            Rect bb = _t.BorderBoxOf(cell);
            Insets border = _t.BorderOf(cell), pad = _t.PaddingOf(cell);
            top = Math.Max(top, bb.Y + border.Top + pad.Top);
            bottom = Math.Min(bottom, bb.Bottom - border.Bottom - pad.Bottom);
            for (int child = _t.FirstChildOf(cell); child >= 0; child = _t.NextSiblingOf(child))
            {
                Rect r = _t.BorderBoxOf(child);
                firstTop = Math.Min(firstTop, bb.Y + r.Y);
                lastBottom = Math.Max(lastBottom, bb.Y + r.Bottom);
            }
        }

        if (double.IsPositiveInfinity(firstTop))
        {
            AddPieceFiller(w.Top + top, w.Top + bottom, false, in w);
            return;
        }

        AddPieceFiller(w.Top + top, w.Top + Math.Min(firstTop, bottom), false, in w);
        AddPieceFiller(w.Top + Math.Max(lastBottom, top), w.Top + bottom, false, in w);
    }

    private void Visit(int wi, int c)
    {
        FragmentKind k = (FragmentKind)_t.KindOf(c);
        Rect r = _t.BorderBoxOf(c);
        double cTop = _walk[wi].Top + r.Y, cBot = cTop + r.Height;
        if (k == FragmentKind.Line)
        {
            ref Walk lw = ref _walk[wi];
            if (lw.LineNo > 0)
            {
                int level = 0;
                int above = lw.LineNo, below = lw.Lines - above;
                if (above < lw.Orphans || below < lw.Widows)
                {
                    level = 1;
                }

                level = Math.Max(level, AvoidLevel(in lw));

                // Trimmed edges of the lines at a column break are not part of the columns: the column above ends at the earlier line's
                // text-box-edge and the next one starts at the later line's, as truncated margins do.
                double ye = Math.Min(lw.PrevLineBottom, cTop), ys = cTop;
                if ((lw.TrimBits & 2) != 0 && lw.PrevLineFrag >= 0)
                {
                    ye -= _t.LineEdgeOf(lw.PrevLineFrag).Under;
                }

                if ((lw.TrimBits & 1) != 0)
                {
                    ys += _t.LineEdgeOf(c).Over;
                }

                Add(ye, ys, in lw, level, false, true, BreakBits.None);
            }

            if (lw.IsRoot)
            {
                // Lines directly in the fragmented container (inline content with no block children) are its content.
                NoteRowChild(cTop, cBot);
            }

            lw.LineNo++;
            lw.PrevLineBottom = cBot;
            lw.PrevLineFrag = c;
            return;
        }

        if (k != FragmentKind.Box)
        {
            return;
        }

        Box box = _boxes.Make(_t.BoxOf(c));
        ref readonly ComputedValues v = ref box.Values;
        bool isRoot = _walk[wi].IsRoot;
        if (isRoot && _spannersOn && _kind == FragmentationKind.Column)
        {
            // Multicol 1 section 6.1: spanners split the container into column sets. The container's text-box-trim reaches the first
            // line of the first set and the last of the last; the sets between the spanners are not at the container's edges (css-inline
            // text-box-trim multicol-014).
            ref Walk rw = ref _walk[wi];
            if (!rw.TrimInit)
            {
                rw.TrimInit = true;
                rw.RootTrim = rw.TrimBits;
                rw.LastSpanner = -1;
                for (int s = _t.FirstChildOf(rw.Frag); s >= 0; s = _t.NextSiblingOf(s))
                {
                    if ((FragmentKind)_t.KindOf(s) == FragmentKind.Box && _t.BoxOf(s) >= 0 && IsSpannerBox(_boxes.Make(_t.BoxOf(s))))
                    {
                        rw.LastSpanner = s;
                    }
                }
            }

            byte bits = rw.RootTrim;
            if (rw.SpannerSeen)
            {
                bits &= 0xFE;
            }

            if (rw.LastSpanner >= 0 && !rw.PastLastSpanner)
            {
                bits &= 0xFD;
            }

            rw.TrimBits = bits;
            if (v.ColumnSpan == ColumnSpanKind.All && box.Level == BoxLevel.Block && (box.Flags & BoxTraits.OutOfFlow) == 0)
            {
                rw.SpannerSeen = true;
                if (c == rw.LastSpanner)
                {
                    rw.PastLastSpanner = true;
                }
            }
        }
        if ((box.Flags & BoxTraits.OutOfFlow) != 0)
        {
            bool isFloat = v.Floating != FloatKind.None;
            if (isRoot)
            {
                // CSS2 section 9.5: a float's margin box must fit, so its bottom margin counts towards the extent of the content.
                double floatMargin = 0;
                if (isFloat && v.MarginBottom.Kind is LengthKind.Px or LengthKind.Percent or LengthKind.Calc)
                {
                    floatMargin = v.MarginBottom.Resolve(_walk[wi].ContentW);
                    floatMargin = double.IsNaN(floatMargin) ? 0 : Math.Max(0, floatMargin);
                }

                NoteRowChild(cTop, isFloat ? cBot + floatMargin : cTop, !isFloat);
            }
            else if (isFloat && (_kind == FragmentationKind.Page || !AvoidInside(v.BreakInside)))
            {
                // A float that may break reaches the fragmentainers below its block's end, so the block's fragmentainer range must
                // reach them too (Fragmentation 3 section 5.1); one that must stay whole is moved as a unit and needs no reach.
                _walk[wi].FloatReach = Math.Max(_walk[wi].FloatReach, cBot);
            }

            if (isFloat)
            {
                // A float is never cut (it is monolithic here), so the only way to move one that does not fit is to break before it.
                // That break exists only where the float follows an in-flow sibling and nothing else overlaps its top (Fragmentation 3
                // section 5.1: floats move to the next fragmentainer as a whole when they do not fit).
                ref Walk fw = ref _walk[wi];
                if (!fw.Overlapping && cBot > fw.FloatBottom)
                {
                    fw.FloatBottom = cBot;
                }

                bool breakBefore = fw.PrevFrag >= 0 && !fw.Overlapping && cTop >= fw.PrevBottom - Eps && cBot - cTop > Eps;
                if (breakBefore)
                {
                    Add(Math.Min(fw.PrevBottom, cTop), cTop, in fw, AvoidLevel(in fw), false, false, BreakBits.None);
                    _c[_cn - 1].FloatTop = true;
                }

                // A float with a legal break before it that does not fit is moved to the next fragmentainer whole; one with none (the
                // first thing in its block, or after lines only) is cut where its column ends (Fragmentation 3 section 5.1).
                AddMonoFiller(wi, cTop, cBot, in v, true, !breakBefore);
                if (_flN == _floats.Length)
                {
                    Array.Resize(ref _floats, _floats.Length * 2);
                }

                _floats[_flN++] = new Span2 { Top = cTop, Bottom = cBot };
            }

            return;
        }

        if (box.Context is FormattingContext.TableColumn or FormattingContext.TableColumnGroup)
        {
            // Column boxes span the whole table height and are not part of the row flow.
            return;
        }

        if (box.Kind == BoxKind.Marker)
        {
            if (isRoot)
            {
                NoteRowChild(cTop, cTop);
            }

            return;
        }

        if (isRoot && _spannersOn && v.ColumnSpan == ColumnSpanKind.All && box.Level == BoxLevel.Block)
        {
            if (_spanTmpN == _spanTmp.Length)
            {
                Array.Resize(ref _spanTmp, _spanTmp.Length * 2);
            }

            _spanTmp[_spanTmpN++] = new SpannerRecord { Frag = c, Top = cTop, Bottom = cBot };
            ResetRow(_spanTmpN);
            _walk[wi].PrevFrag = -1;
            _walk[wi].NameFrag = -1;
            return;
        }

        if (isRoot)
        {
            NoteRowChild(cTop, cBot);
        }

        if (_walk[wi].PrevFrag < 0 && _walk[wi].Overlapping && !_walk[wi].IsRoot && _boxes.Make(_t.BoxOf(_walk[wi].Frag)).Context == FormattingContext.Flex && !_walk[wi].KeptWhole && !_walk[wi].RowUp)
        {
            // Flexbox section 12.1: the room before the first item (auto margins, alignment, padding-free offsets)
            // holds no content, so the first item can move to the next fragmentainer past it.
            ref Walk gw = ref _walk[wi];
            Insets gb = _t.BorderOf(gw.Frag), gp = _t.PaddingOf(gw.Frag);
            double start = gw.Top + gb.Top + gp.Top;
            bool alone = true;
            for (int g = _t.NextSiblingOf(c); g >= 0 && alone; g = _t.NextSiblingOf(g))
            {
                alone = !InFlowBox(g);
            }

            if (alone && cTop - start > Eps && !AvoidInside(_boxes.Make(_t.BoxOf(gw.Frag)).Values.BreakInside))
            {
                Add(cTop, cTop, in gw, 0, false, false, BreakBits.None);
            }
        }

        bool overflowing = !_walk[wi].IsRoot && cTop > _walk[wi].Top + _t.BorderBoxOf(_walk[wi].Frag).Height + Eps;
        // CSS Tables 3 §2: the table grid box sits between the top captions and the bottom ones; with no rows to fill it, the room it
        // takes (a specified block size) holds no content and can be cut anywhere, like the room after the last child of a block.
        double gapTop = double.NaN, gapEnd = 0;
        if (!_walk[wi].IsRoot && box.Context == FormattingContext.TableCaption && !overflowing && !_walk[wi].KeptWhole && !(wi > 0 && _walk[wi - 1].KeptWhole)
            && _boxes.Make(_t.BoxOf(_walk[wi].Frag)).Context == FormattingContext.Table)
        {
            ref Walk tw = ref _walk[wi];
            Insets tb = _t.BorderOf(tw.Frag), tp = _t.PaddingOf(tw.Frag);
            gapTop = tw.PrevFrag >= 0 ? tw.PrevBottom : tw.Top;
            // The margins between the captions are not room for content: only what lies beyond the larger of them is.
            double margin = Math.Max(0, BlockMargin(v.MarginTop, tw.ContentW));
            if (tw.PrevFrag >= 0)
            {
                margin = Math.Max(margin, MarginPx(_boxes.Make(_t.BoxOf(tw.PrevFrag)).Values.MarginBottom, tw.ContentW));
            }

            gapEnd = cTop - margin;
            if (gapEnd - gapTop > Eps && (tw.PrevFrag >= 0 || v.CaptionSide == CaptionSideKind.Bottom))
            {
                if (_fn == _fillers.Length)
                {
                    Array.Resize(ref _fillers, _fillers.Length * 2);
                }

                _fillers[_fn++] = new Filler { Top = gapTop, Bottom = gapEnd, CloneTop = tw.CloneTop, CloneBottom = tw.CloneBottom, EdgeTop = tb.Top + tp.Top, EdgeBottom = tb.Bottom + tp.Bottom, TailGap = true, ToCaption = true };
            }
            else
            {
                gapTop = double.NaN;
            }
        }
        else if (!_walk[wi].IsRoot && box.Context != FormattingContext.TableCaption && !overflowing && _walk[wi].PrevFrag >= 0
            && _boxes.Make(_t.BoxOf(_walk[wi].Frag)).Context == FormattingContext.Table
            && _boxes.Make(_t.BoxOf(_walk[wi].PrevFrag)).Context == FormattingContext.TableCaption
            && _boxes.Make(_t.BoxOf(_walk[wi].PrevFrag)).Values.CaptionSide != CaptionSideKind.Bottom
            && cTop - _walk[wi].PrevBottom > Eps)
        {
            // CSS Tables 3 section 2: the table's border and padding sit between its top captions and its grid, so a break between them
            // does not skip them: the next fragmentainer starts where the captions end.
            gapTop = _walk[wi].PrevBottom;
        }

        // Break 3 section 3: a break between siblings is a break inside the parent, so a sibling that starts below the parent's own bottom edge
        // (overflow of a box shorter than its children) offers none; the parent is cut before it or not at all.
        if (_walk[wi].PrevFrag >= 0 && !overflowing)
        {
            if (!_walk[wi].Overlapping || cTop >= _walk[wi].PrevBottom - Eps)
            {
                int before = _cn;
                ClassA(wi, c, cTop, in v);
                if (!double.IsNaN(gapTop) && _cn > before)
                {
                    // The next fragmentainer starts with the room of the grid, which the break does not skip.
                    _c[_cn - 1].Ys = Math.Min(_c[_cn - 1].Ys, gapTop);
                }

                _walk[wi].LineCand = _cn - 1;
            }
            else if (_walk[wi].LineCand >= 0)
            {
                // Flexbox §12.1: a forced break before any item of a flex line is a forced break before the line.
                BreakBits own = ChainBits(c, true, out _);
                ref BreakCandidate lc = ref _c[_walk[wi].LineCand];
                if ((own & ForcedMask) != 0 && lc.Ye <= cTop + Eps)
                {
                    lc.Bits |= own;
                    lc.Forced = true;
                    lc.Level = 0;
                }
            }
        }

        else if (!_walk[wi].IsRoot && !_walk[wi].Overlapping && _walk[wi].FloatBottom > double.NegativeInfinity && _walk[wi].FloatBottom <= cTop + Eps && cTop - _walk[wi].FloatBottom <= Eps
            && v.Clear != ClearKind.None && cBot - cTop > Eps)
        {
            // Break 3 section 4.1 class C: a box that clears the floats before it (with nothing in flow between) starts below them; the
            // room the floats occupy can be cut off here, leaving them in the fragmentainer that ends and the box in the next one.
            Add(_walk[wi].FloatBottom, cTop, in _walk[wi], AvoidLevel(in _walk[wi]), false, false, BreakBits.None);
        }

        else if (!_walk[wi].IsRoot && !_walk[wi].Overlapping && _kind == FragmentationKind.Column && _flN > 0 && v.Clear != ClearKind.None && cBot - cTop > Eps && FloatEndsAt(cTop, out double endOfFloat))
        {
            // Break 3 section 4.1 class C, for a box that clears a float outside its own parent (the parent holds nothing before it): the
            // clearance is the room the float occupies, which can be cut off here, leaving the float in the fragmentainer that ends.
            Add(endOfFloat, cTop, in _walk[wi], AvoidLevel(in _walk[wi]), false, false, BreakBits.None);
        }

        _walk[wi].FloatBottom = double.NegativeInfinity;
        _walk[wi].PrevBottom = _walk[wi].Overlapping && _walk[wi].PrevFrag >= 0 ? Math.Max(_walk[wi].PrevBottom, cBot) : cBot;
        _walk[wi].PrevFrag = c;
        if (cBot - cTop > Eps || _t.FirstChildOf(c) < 0)
        {
            _walk[wi].NameFrag = c;
        }

        if (IsNested(c))
        {
            // A multi-column container in this one is cut between its rows of columns, which were made to end where this one's columns do.
            PlanRecord np = _plans[_nm[c] - 1];
            ref Walk nw = ref _walk[wi];
            int nlevel = Math.Max(AvoidLevel(in nw), AvoidInside(v.BreakInside) ? nw.AvoidUp ? 3 : 2 : 0);
            for (int j = np.Lead > 0 ? 0 : 1; j < np.SubRows; j++)
            {
                double y = cTop + np.ContentTop + np.Lead + (j == 0 ? 0 : np.FirstH + ((j - 1) * np.RestH));
                Add(y, y, in nw, nlevel, false, false, BreakBits.None);
            }

            return;
        }

        if (IsSpanNested(c))
        {
            AddSpanNestedPieces(wi, c, cTop);
            return;
        }

        if (IsMono(c, box))
        {
            if (box.Kind != BoxKind.Marker)
            {
                AddMonoFiller(wi, cTop, cBot, in v, wholeGroup: box.Context is FormattingContext.TableHeaderGroup or FormattingContext.TableFooterGroup);
            }

            return;
        }

        if (box.Context is FormattingContext.Flex or FormattingContext.Grid && cBot - cTop > Eps)
        {
            if (FlexUnfolded(c, out int ufIndex))
            {
                AddUnfoldedBreaks(wi, ufIndex, cTop, cBot);
                return;
            }

            NoteFlex(c, cTop, cBot);
        }

        bool flow = false;
        for (int g = _t.FirstChildOf(c); g >= 0; g = _t.NextSiblingOf(g))
        {
            if ((FragmentKind)_t.KindOf(g) == FragmentKind.Line || InFlowBox(g) || (_kind == FragmentationKind.Column && _floatsBreak && v.BoxDecorationBreak != BoxDecorationBreakKind.Clone && IsFloatBox(g)))
            {
                flow = true;
                break;
            }
        }

        if (flow)
        {
            Walk parent = _walk[wi];
            PushWalk(c, cTop, false, in parent, _t.FirstChildOf(c));
            if (box.Context == FormattingContext.TableRow && _walk[_wsp - 1].PlainRow && !_walk[_wsp - 1].KeptWhole)
            {
                RowGaps(_wsp - 1);
            }
        }
        else if (r.Height > Eps)
        {
            // An empty box with a height has no break points of its own but can be cut anywhere (the "break anywhere" last resort of
            // §4.4, applied only when the box is the thing that does not fit).
            ref Walk w = ref _walk[wi];
            bool clone = v.BoxDecorationBreak == BoxDecorationBreakKind.Clone;
            // CSS Break 3 section 3.3: break-inside: avoid is honoured only while the box fits a fragmentainer; one that cannot fit is cut
            // like monolithic content that is too tall, so it is a filler that is used only when it is taller than the fragmentainer.
            bool avoid = w.KeptWhole || AvoidInside(v.BreakInside);
            if ((!avoid || !w.Overlapping) && (avoid || !w.PlainRow || box.Context != FormattingContext.TableCell))
            {
                if (_fn == _fillers.Length)
                {
                    Array.Resize(ref _fillers, _fillers.Length * 2);
                }

                Insets border = _t.BorderOf(c), pad = _t.PaddingOf(c);
                _fillers[_fn++] = new Filler
                {
                    Top = cTop,
                    Bottom = cBot,
                    Clip = w.ClipBottom,
                    CloneTop = w.CloneTop + (clone ? border.Top + pad.Top : 0),
                    CloneBottom = w.CloneBottom + (clone ? border.Bottom + pad.Bottom : 0),
                    Mono = v.HasSizeContainment || avoid,
                    Avoidable = !v.HasSizeContainment,
                    InRow = w.RowUp,
                    InTall = w.InTall,
                    TallTop = w.TallTop,
                    RowBottom = w.RowBottom,
                    EdgeTop = border.Top + pad.Top,
                    EdgeBottom = border.Bottom + pad.Bottom,
                };
            }
        }
    }

    // Monolithic content (and a float) taller than a page overflows it, and on pages the overflow carries on in the pages after it:
    // the box is a filler that only the page planner may cut, and only when it does not fit a page whole (CSS Break 4 §4.1).
    // Multicol 1 section 6.1 inside an outer column: the inner container's rows of columns stay whole (their columns were balanced for
    // this height), and its spanners are blocks that the outer columns cut like any other. A break may fall between any two of them.
    private void AddSpanNestedPieces(int wi, int c, double cTop)
    {
        PlanRecord np = _plans[-_nm[c] - 1];
        ref Walk w = ref _walk[wi];
        int level = AvoidLevel(in w);
        double baseY = cTop + np.ContentTop;
        bool first = true;
        double bottom = baseY;
        BreakBits carry = BreakBits.None;
        for (int i = 0; i < np.RowCount; i++)
        {
            RowRecord row = _rows[np.RowStart + i];
            if (np.Wrap && np.PerRow > 0)
            {
                // Break 3 section 4: each wrapped row of columns is a block the outer columns cut; a break between two rows truncates the
                // gap. A row stays whole: its column boxes are not cut again.
                for (int r = 0; r * np.PerRow < row.FkCount && r < MaxFragmentainers; r++)
                {
                    double top = baseY + row.OutY + WrapRowOffset(in row, r, np.RowGap);
                    double h = r == 0 && row.FirstH > 0 ? row.FirstH : row.H;
                    if (!(h > Eps) || h >= 1e29)
                    {
                        continue;
                    }

                    if (!first)
                    {
                        Add(bottom, top, in w, level, false, false, BreakBits.None);
                    }

                    bottom = top + h;
                    first = false;
                    AddPieceFiller(top, top + h, true, in w);
                }

                continue;
            }

            if (row.FkCount > 0 && row.H > Eps && row.H < 1e29)
            {
                double top = baseY + row.OutY;
                if (!first)
                {
                    AddPieceBreak(top, in w, level, carry);
                }

                carry = BreakBits.None;
                first = false;
                AddPieceFiller(top, top + row.H, true, in w);
            }

            if (i < np.SpanCount)
            {
                SpannerRecord sp = _spans[np.SpanStart + i];
                double top = baseY + sp.OutY;
                // Break 3 section 3.1: break-before and break-after on a spanner are forced breaks between the pieces around it.
                BreakBits before = ChainBits(sp.Frag, true, out _);
                if (!first)
                {
                    AddPieceBreak(top, in w, level, carry | before);
                }

                carry = ChainBits(sp.Frag, false, out _);
                first = false;
                bool empty = _t.FirstChildOf(sp.Frag) < 0;
                AddPieceFiller(top, top + (sp.Bottom - sp.Top), !empty, in w);
            }
        }
    }

    private void AddPieceBreak(double y, in Walk w, int level, BreakBits bits)
    {
        bool forced = (bits & ForcedMask) != 0;
        Add(y, y, in w, forced ? 0 : level, forced, false, bits);
    }

    private void AddPieceFiller(double top, double bottom, bool mono, in Walk w)
    {
        if (bottom - top <= Eps)
        {
            return;
        }

        if (_fn == _fillers.Length)
        {
            Array.Resize(ref _fillers, _fillers.Length * 2);
        }

        _fillers[_fn++] = new Filler { Top = top, Bottom = bottom, CloneTop = w.CloneTop, CloneBottom = w.CloneBottom, Mono = mono };
    }

    private void AddMonoFiller(int wi, double top, double bottom, in ComputedValues v, bool floatBox = false, bool breakable = false, bool wholeGroup = false)
    {
        ref Walk w = ref _walk[wi];
        if ((_kind != FragmentationKind.Page && !(floatBox && _kind == FragmentationKind.Column)) || bottom - top <= Eps || w.KeptWhole || (!wholeGroup && AvoidInside(v.BreakInside)))
        {
            return;
        }

        if (_fn == _fillers.Length)
        {
            Array.Resize(ref _fillers, _fillers.Length * 2);
        }

        _fillers[_fn++] = new Filler { Top = top, Bottom = bottom, CloneTop = w.CloneTop, CloneBottom = w.CloneBottom, Mono = true, BreakableFloat = floatBox && breakable && _kind == FragmentationKind.Column && _floatsBreak };
    }

    // A float child (not absolutely positioned): it is visited so that it can be cut at the end of a column even when its parent holds nothing else.
    private bool IsFloatBox(int g)
    {
        if ((FragmentKind)_t.KindOf(g) != FragmentKind.Box || _t.BoxOf(g) < 0)
        {
            return false;
        }

        Box b = _boxes.Make(_t.BoxOf(g));
        return b.Values.Floating != FloatKind.None && (b.Flags & BoxTraits.OutOfFlow) != 0 && !AvoidInside(b.Values.BreakInside);
    }

    // The latest float collected so far whose bottom margin edge is at y, which is what a box below it that clears it starts at.
    private bool FloatEndsAt(double y, out double end)
    {
        end = 0;
        for (int i = _flN - 1; i >= 0 && i >= _flN - 16; i--)
        {
            if (Math.Abs(_floats[i].Bottom - y) <= Eps && _floats[i].Top < y - Eps)
            {
                end = _floats[i].Bottom;
                return true;
            }
        }

        return false;
    }

    private bool InFlowBox(int g)
    {
        if ((FragmentKind)_t.KindOf(g) != FragmentKind.Box)
        {
            return false;
        }

        Box b = _boxes.Make(_t.BoxOf(g));
        return (b.Flags & BoxTraits.OutOfFlow) == 0 && b.Kind != BoxKind.Marker && b.Context is not (FormattingContext.TableColumn or FormattingContext.TableColumnGroup);
    }

    // §3.1.1: a break-before on the first in-flow child counts for its parent, a break-after on the last for its parent, all the way up.
    private BreakBits ChainBits(int frag, bool first, out string? pageName) => ChainBits(frag, first, out pageName, true);

    private BreakBits ChainBits(int frag, bool first, out string? pageName, bool rowCells)
    {
        BreakBits bits = BreakBits.None;
        pageName = null;
        bool nameFrozen = false;
        int x = frag;
        for (int n = 0; x >= 0 && n < 1_000_000; n++)
        {
            Box box = _boxes.Make(_t.BoxOf(x));
            bits |= Map(first ? box.Values.BreakBefore : box.Values.BreakAfter);
            if (first && _kind == FragmentationKind.Column && IsNested(x) && _plans[_nm[x] - 1].PushBefore)
            {
                // A nested container whose first row cannot be cut where it stands starts the next outer column (see PlanNested).
                bits |= BreakBits.ForceColumn;
            }

            if (!nameFrozen)
            {
                pageName = box.Values.PageName;
            }

            // Paged Media 3 §7.3: the page property applies to in-flow block-level boxes, not to flex items, so a name inside a flex
            // container does not leak out to the container's neighbours.
            nameFrozen |= box.Context is FormattingContext.Flex or FormattingContext.Grid;
            // CSS Containment 2 §3.2: layout containment keeps forced breaks inside the box from reaching its edges.
            if ((Monolithic(box) && !IsSpanNested(x)) || ((box.Values.Contain & ContainParts.Layout) != 0 && box.Values.HasLayoutOrPaintContainment))
            {
                break;
            }

            if (rowCells && box.Context == FormattingContext.TableRow)
            {
                // CSS Break 3 section 3.1: a forced break between cells of a row is a forced break of the row, so it propagates to
                // the row's own edge: every cell's break values count there, not only the first or last cell's.
                for (int g = _t.FirstChildOf(x); g >= 0; g = _t.NextSiblingOf(g))
                {
                    if ((FragmentKind)_t.KindOf(g) == FragmentKind.Box && InFlowBox(g))
                    {
                        bits |= ChainBits(g, first, out _, false);
                    }
                }

                break;
            }

            if (rowCells && box.Context is FormattingContext.Flex or FormattingContext.Grid && FlexEdgeBits(x, first, out BreakBits edge))
            {
                bits |= edge;
                break;
            }

            int next = -1;
            for (int g = _t.FirstChildOf(x); g >= 0; g = _t.NextSiblingOf(g))
            {
                if ((FragmentKind)_t.KindOf(g) == FragmentKind.Line)
                {
                    next = -1;
                    if (first)
                    {
                        break;
                    }

                    continue;
                }

                if (InFlowBox(g))
                {
                    next = g;
                    if (first)
                    {
                        break;
                    }
                }
            }

            x = next;
        }

        return bits;
    }

    // Paged Media 3 section 7.3: the page property reaches only boxes that take part in the page's own block flow; a box that lives in a
    // flow orthogonal to the root's (a vertical box in a horizontal document or the reverse) has its names ignored, while a box inside
    // that one which is turned back to the root's orientation counts again.
    private bool InOrthogonalFlow(int c)
    {
        int n = _t.ParentOf(c);
        while (n >= 0 && (FragmentKind)_t.KindOf(n) != FragmentKind.Box)
        {
            n = _t.ParentOf(n);
        }

        if (n < 0 || (FragmentKind)_t.KindOf(0) != FragmentKind.Box)
        {
            return false;
        }

        bool rootHorizontal = _boxes.Make(_t.BoxOf(0)).Values.WritingMode == WritingModeKind.HorizontalTb;
        return (_boxes.Make(_t.BoxOf(n)).Values.WritingMode == WritingModeKind.HorizontalTb) != rootHorizontal;
    }

    private void ClassA(int wi, int c, double cTop, in ComputedValues cv)
    {
        ref Walk w = ref _walk[wi];
        BreakBits bits = ChainBits(w.PrevFrag, false, out string? prevName) | ChainBits(c, true, out string? nextName);
        if (w.NameFrag >= 0 && w.NameFrag != w.PrevFrag)
        {
            ChainBits(w.NameFrag, false, out prevName);
        }

        // Paged Media 3 section 7.2 counts boxes that have a page: one with content but no block size takes up none, so it does not
        // force a break by its name; the next box that has height is compared with the last one that had.
        bool emptyNext = _t.BorderBoxOf(c).Height <= Eps && _t.FirstChildOf(c) >= 0;
        if (_kind == FragmentationKind.Page && !w.Overlapping && !emptyNext && !string.Equals(prevName, nextName, StringComparison.Ordinal) && !InOrthogonalFlow(c))
        {
            // Paged Media 3 §7.2: a change of used page name between consecutive boxes forces a page break.
            bits |= BreakBits.ForcePage;
        }

        double ye = Math.Min(w.PrevBottom, cTop), ys = cTop;
        if (w.FloatBottom > ye && w.FloatBottom <= cTop + Eps)
        {
            // Floats between the two siblings stay in the fragmentainer that ends here and the next sibling clears them, so that
            // fragmentainer reaches down to the floats' bottom edge.
            ye = w.FloatBottom;
        }

        bool forced = (bits & ForcedMask) != 0;
        int level = 0;
        if (forced)
        {
            // §5.2: the margin before a forced break is truncated, the margin after it is kept.
            Length ml = cv.MarginTop;
            double m = ml.Kind is LengthKind.Px or LengthKind.Percent or LengthKind.Calc ? ml.Resolve(w.ContentW) : 0;
            if (double.IsNaN(m))
            {
                m = 0;
            }

            // A negative margin after the break is kept too: the next fragmentainer starts at the margin edge, so the border box starts above it.
            ys = m < 0 ? cTop - m : cTop - Math.Clamp(m, 0, Math.Max(0, ys - ye));
        }
        else if ((bits & AvoidMask) != 0 || w.AvoidUp || w.RowUp || (_kind == FragmentationKind.Page && _boxes.Make(_t.BoxOf(w.PrevFrag)).Context == FormattingContext.TableHeaderGroup))
        {
            level = Math.Max(AvoidLevel(in w), 2); // a break right after a repeated header would leave a page of header and nothing else
        }

        // Text-box-trim: the lines on either side of a break between blocks lose their trimmed edges to the break, as lines do at one
        // between lines (css-inline text-box-trim multicol-012: orphans push the lines after a block into the next column).
        if ((w.TrimBits & 1) != 0 && EdgeLine(c, true) is int nextLine and >= 0)
        {
            ys += _t.LineEdgeOf(nextLine).Over;
        }

        if ((w.TrimBits & 2) != 0 && w.PrevFrag >= 0 && EdgeLine(w.PrevFrag, false) is int prevLine and >= 0)
        {
            ye -= _t.LineEdgeOf(prevLine).Under;
        }

        Add(ye, ys, in w, level, forced, false, bits);
    }

    // The first (or last) line box of a block through blocks with no border or padding on that side, or -1.
    private int EdgeLine(int frag, bool first)
    {
        int cur = frag;
        for (int depth = 0; depth < 64 && cur >= 0; depth++)
        {
            if ((FragmentKind)_t.KindOf(cur) == FragmentKind.Line)
            {
                return cur;
            }

            if ((FragmentKind)_t.KindOf(cur) != FragmentKind.Box || _t.BoxOf(cur) < 0)
            {
                return -1;
            }

            Box b = _boxes.Make(_t.BoxOf(cur));
            if (b.Kind != BoxKind.Container || (b.Flags & BoxTraits.OutOfFlow) != 0)
            {
                return -1;
            }

            Insets bo = _t.BorderOf(cur), pa = _t.PaddingOf(cur);
            if (first ? bo.Top + pa.Top != 0 : bo.Bottom + pa.Bottom != 0)
            {
                return -1;
            }

            int next = first ? _t.FirstChildOf(cur) : _t.LastChildOf(cur);
            while (next >= 0 && (FragmentKind)_t.KindOf(next) == FragmentKind.Box && _t.BoxOf(next) >= 0 && (_boxes.Make(_t.BoxOf(next)).Flags & BoxTraits.OutOfFlow) != 0)
            {
                next = first ? _t.NextSiblingOf(next) : _t.PreviousSiblingOf(next);
            }

            cur = next;
        }

        return -1;
    }

    private void Add(double ye, double ys, in Walk w, int level, bool forced, bool isLine, BreakBits bits)
    {
        if (!forced && ys > ye + Eps && _kind == FragmentationKind.Column && _floatsBreak && FloatFillsGap(ye, ys, out double floatBottom))
        {
            // The room between the break's two sides holds a float that may break: it is cut like in-flow content, so the break comes
            // before it (the float starts the next fragmentainer) and another after it (what follows starts below it).
            AddCandidate(ye, ye, in w, level, false, isLine, bits);
            AddCandidate(floatBottom, ys, in w, level, false, isLine, BreakBits.None);
            return;
        }

        AddCandidate(ye, ys, in w, level, forced, isLine, bits);
    }

    // A breakable float that lies wholly between ye and ys.
    private bool FloatFillsGap(double ye, double ys, out double bottom)
    {
        bottom = 0;
        for (int i = _fn - 1; i >= 0 && i >= _fn - 16; i--)
        {
            if (_fillers[i].BreakableFloat && _fillers[i].Top >= ye - Eps && _fillers[i].Bottom <= ys + Eps && _fillers[i].Bottom > ye + Eps)
            {
                bottom = _fillers[i].Bottom;
                return true;
            }
        }

        return false;
    }

    private void AddCandidate(double ye, double ys, in Walk w, int level, bool forced, bool isLine, BreakBits bits)
    {
        if (_cn == _c.Length)
        {
            Array.Resize(ref _c, _c.Length * 2);
        }

        _c[_cn] = new BreakCandidate
        {
            Ye = ye,
            Ys = ys,
            CloneTop = w.CloneTop,
            CloneBottom = w.CloneBottom,
            Seq = _cn,
            Level = (byte)level,
            Forced = forced,
            IsLine = isLine,
            Bits = bits,
            LineNo = isLine ? w.LineNo : 0,
            Block = w.Frag,
            Orphans = w.Orphans,
            RowH = w.RowUp ? w.RowH : 0,
        };
        _cn++;
    }

    private static readonly Comparison<BreakCandidate> ByPosition = static (a, b) =>
    {
        int d = a.Ye.CompareTo(b.Ye);
        return d != 0 ? d : a.Seq.CompareTo(b.Seq);
    };

    /// <summary>Orders the candidates by position and builds the lookup tables slicing uses. Call once after <see cref="Collect"/>.</summary>
    internal void Finish()
    {
        bool sorted = true;
        for (int i = 1; i < _cn; i++)
        {
            if (_c[i - 1].Ye > _c[i].Ye)
            {
                sorted = false;
                break;
            }
        }

        if (!sorted)
        {
            new Span<BreakCandidate>(_c, 0, _cn).Sort(ByPosition);
        }

        // A break before a float is the same place as the break between its in-flow neighbours and obeys their avoid rules: the
        // strictest candidate at that position decides.
        for (int i = 0; i < _cn; i++)
        {
            if (!_c[i].FloatTop || _c[i].Forced)
            {
                continue;
            }

            byte lvl = _c[i].Level;
            for (int j = i - 1; j >= 0 && _c[i].Ye - _c[j].Ye <= Eps; j--)
            {
                if (!_c[j].FloatTop)
                {
                    lvl = Math.Max(lvl, _c[j].Level);
                }
            }

            for (int j = i + 1; j < _cn && _c[j].Ye - _c[i].Ye <= Eps; j++)
            {
                if (!_c[j].FloatTop)
                {
                    lvl = Math.Max(lvl, _c[j].Level);
                }
            }

            _c[i].Level = lvl;
        }

        // A break that would cut through a float is a last resort: the float stays whole in the earlier fragmentainer.
        if (_flN > 0)
        {
            new Span<Span2>(_floats, 0, _flN).Sort(static (a, b) => a.Top.CompareTo(b.Top));
            int m = 0;
            for (int i = 1; i < _flN; i++)
            {
                if (_floats[i].Top < _floats[m].Bottom - Eps)
                {
                    _floats[m].Bottom = Math.Max(_floats[m].Bottom, _floats[i].Bottom);
                }
                else
                {
                    _floats[++m] = _floats[i];
                }
            }

            int fp = 0;
            for (int i = 0; i < _cn; i++)
            {
                while (fp <= m && _floats[fp].Bottom <= _c[i].Ye + Eps)
                {
                    fp++;
                }

                if (fp > m)
                {
                    break;
                }

                if (!_c[i].Forced && _c[i].Level < 2 && _floats[fp].Top + Eps < _c[i].Ye && _c[i].Ye < _floats[fp].Bottom - Eps)
                {
                    _c[i].Level = 2;
                }
            }
        }

        if (_fn > 1)
        {
            new Span<Filler>(_fillers, 0, _fn).Sort(static (a, b) => a.Top.CompareTo(b.Top));
        }

        _last0 = Grown(_last0, _cn + 1);
        _last2 = Grown(_last2, _cn + 1);
        _last1 = Grown(_last1, _cn + 1);
        _nextForced = Grown(_nextForced, _cn + 2);
        int l0 = -1, l1 = -1, l2 = -1;
        for (int i = 0; i < _cn; i++)
        {
            if (_c[i].Level == 0)
            {
                l0 = i;
            }

            if (_c[i].Level <= 1)
            {
                l1 = i;
            }

            if (_c[i].Level <= 2)
            {
                l2 = i;
            }

            _last0[i] = l0;
            _last2[i] = l2;
            _last1[i] = l1;
        }

        _nextForced[_cn] = _cn;
        for (int i = _cn - 1; i >= 0; i--)
        {
            _nextForced[i] = _c[i].Forced ? i : _nextForced[i + 1];
        }
    }

    /// <summary>The first candidate whose end position is at or after <paramref name="y"/>, or <see cref="CandidateCount"/>.</summary>
    internal int LowerBound(double y)
    {
        int lo = 0, hi = _cn;
        while (lo < hi)
        {
            int mid = (lo + hi) >> 1;
            if (_c[mid].Ye < y)
            {
                lo = mid + 1;
            }
            else
            {
                hi = mid;
            }
        }

        return lo;
    }
}
