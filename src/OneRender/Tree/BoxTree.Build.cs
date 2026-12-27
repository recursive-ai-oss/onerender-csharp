using System.Runtime.CompilerServices;
using OneRender.Style;

namespace OneRender.Tree;

public sealed partial class BoxTree
{
    /// <summary>
    /// The deepest chain of inline boxes the engine splits around a block-level descendant. Splitting costs one new box per
    /// inline ancestor, so an unbounded chain with many block children would be quadratic; deeper blocks are laid out as
    /// inline-blocks instead and a diagnostic says so.
    /// </summary>
    public const int MaxSplitDepth = 64;

    private BFrame[] _frames = new BFrame[64];
    private int _top;

    /// <summary>
    /// Generates the boxes for the whole styled tree, replacing any earlier boxes (CSS Display 3 §2, CSS2 §9.2).
    /// </summary>
    /// <param name="cancellationToken">Checked every few hundred nodes.</param>
    /// <exception cref="OperationCanceledException">Cancelled; the tree is partly built.</exception>
    public void Build(CancellationToken cancellationToken = default)
    {
        StyledTree st = Styled;
        _count = 0;
        Reserve(st.Count);
        _limitReported = false;
        _structMode = false;
        _regenBox = -1;
        _structContainer = -1;
        _structAddedCount = 0;
        _structGoneCount = 0;
        _freeBoxCount = 0;
        _twin.Clear();
        _foreignFrames.Clear();
        _twinOrigin.Clear();
        _spanOverride.Clear();
        _rubyBoxes = 0;
        _runInSeen = false;
        _inlineTableParts = false;
        _rubyHome.Clear();
        _firstLineBackground.Clear();
        if (_nodeBox.Length < st.Count)
        {
            _nodeBox = new int[Math.Max(st.Count, _nodeBox.Length * 2)];
        }

        Array.Fill(_nodeBox, -1);
        _top = -1;
        if (st.Count == 0)
        {
            PrepareIncremental();
            return;
        }

        Visit(0);
        RunFrames(cancellationToken);
        PrepareIncremental();
    }

    // Generates boxes for the frames on the stack until it is empty (an explicit stack: depth never follows the tree).
    private void RunFrames(CancellationToken cancellationToken)
    {
        StyledTree st = Styled;
        int counter = 0;
        while (_top >= 0)
        {
            if ((++counter & 255) == 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
            }

            int child = _frames[_top].Next;
            if (child < 0)
            {
                Pop();
                continue;
            }

            _frames[_top].Next = st.NextSiblingOf(child);
            Visit(child);
        }
    }

    // The rows Visit derives are made in methods of their own: a method clears its large value locals on entry, and every node of every
    // build passes through Visit.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static StyleId InlineBlockStyle(StyledTree st, StyleId sid)
    {
        ComputedValues v = st.Styles[sid];
        v.Display = new DisplayType(OuterDisplay.Inline, InnerDisplay.FlowRoot);
        return st.Styles.Derive(sid, in v);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static StyleId SkippedTextStyle(StyledTree st, StyleId sid)
    {
        ComputedValues v = st.Styles[sid];
        v.Visibility = VisibilityKind.Hidden;
        v.InSkippedSubtree = true;
        v.ContentVisibility = ContentVisibilityKind.Visible;
        return st.Styles.Derive(sid, in v);
    }

    // Inside combined text an inline box is set horizontally, with the cell's line and spacing.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static StyleId InCombinedStyle(StyledTree st, StyleId sid, StyleId cell)
    {
        ComputedValues v = st.Styles[sid];
        ref readonly ComputedValues pv = ref st.Styles[cell];
        v.WritingMode = WritingModeKind.HorizontalTb;
        v.Direction = DirectionKind.Ltr;
        v.LineHeight = pv.LineHeight;
        v.LetterSpacing = pv.LetterSpacing;
        v.TextWrapMode = pv.TextWrapMode;
        return st.Styles.Derive(sid, in v);
    }

    private void Visit(int s)
    {
        StyledTree st = Styled;
        var kind = (StyledNodeKind)st.KindOf(s);
        StyleId sid = st.StyleOf(s);
        int parentFrame = _top;
        int parentBox = parentFrame < 0 ? -1 : _frames[_frames[parentFrame].Attach].Box;
        if (parentBox >= 0 && parentBox == _regenBox && TryKeep(s, parentBox))
        {
            return;
        }

        switch (kind)
        {
            case StyledNodeKind.Text:
                if (parentBox >= 0 && !st.TextOf(s).IsEmpty)
                {
                    StyleId parentRow = new(_style[parentBox]);
                    if (st.Styles[parentRow].TextCombineUpright != TextCombineKind.None && st.Styles[parentRow].WritingMode == WritingModeKind.HorizontalTb
                        && st.Styles[sid].WritingMode != WritingModeKind.HorizontalTb)
                    {
                        sid = parentRow; // the text of a combined cell is set in the cell's horizontal flow
                    }

                    if ((BoxKind)_kind[parentBox] == BoxKind.Container && (_flags[parentBox] & (ushort)BoxTraits.CombinedText) == 0
                        && st.Styles[sid].TextCombineUpright == TextCombineKind.All && st.Styles[sid].WritingMode is WritingModeKind.VerticalRl or WritingModeKind.VerticalLr
                        && !st.TextOf(s).IsWhiteSpace())
                    {
                        // Text of a block that inherits `all` is combined as a run of its own (CSS Writing Modes 4 §9.1).
                        StyleId cellSid = CombinedCellStyle(st, sid);
                        int cell = NewBox(BoxKind.Container, BoxLevel.Inline, FormattingContext.FlowRoot, BoxTraits.CombinedText, InlineBlockStyle(st, cellSid), _node[parentBox], parentBox);
                        if (cell >= 0)
                        {
                            _childLayout[cell] = (byte)ChildLayout.Inline;
                            int ct = NewBox(BoxKind.Text, BoxLevel.Inline, FormattingContext.None, BoxTraits.None, cellSid, s, cell);
                            if (ct >= 0)
                            {
                                _nodeBox[s] = ct;
                            }
                        }

                        return;
                    }

                    if (st.Styles[sid].SkipsContents)
                    {
                        // Text directly in a content-visibility: hidden element shares its style: it stays laid out, but hidden (Containment 2 section 3.2).
                        sid = SkippedTextStyle(st, sid);
                    }

                    int t = NewBox(BoxKind.Text, BoxLevel.Inline, FormattingContext.None, BoxTraits.None, sid, s, parentBox);
                    if (t >= 0)
                    {
                        _nodeBox[s] = t;
                        MakeFirstLineTwin(t, st.FirstLineOf(st.ParentOf(s)), s);
                    }
                }

                return;
            case StyledNodeKind.Marker:
                if (st.TextOf(s).IsEmpty && st.FirstChildOf(s) < 0)
                {
                    AddMarker(s, parentBox, sid);
                    return;
                }

                break; // a marker with text of its own is a box of inline content
        }

        ref readonly ComputedValues v = ref st.Styles[sid];
        if (kind == StyledNodeKind.Element && parentBox >= 0 && v.WritingMode is WritingModeKind.VerticalRl or WritingModeKind.VerticalLr
            && v.TextCombineUpright != TextCombineKind.None)
        {
            // Inside combined text everything is set horizontally: an inline box there that only inherited the vertical mode follows the cell.
            ref readonly ComputedValues pv = ref st.Styles[new StyleId(_style[parentBox])];
            if (pv.WritingMode == WritingModeKind.HorizontalTb && pv.TextCombineUpright != TextCombineKind.None
                && ((_flags[parentBox] & (ushort)BoxTraits.CombinedText) != 0 || (BoxKind)_kind[parentBox] == BoxKind.Inline))
            {
                sid = InCombinedStyle(st, sid, new StyleId(_style[parentBox]));
                v = ref st.Styles[sid];
            }
        }
        DisplayType d = v.Display;
        if (d.IsNone)
        {
            return;
        }

        if (d.Outside == OuterDisplay.Block && parentBox >= 0 && !v.IsOutOfFlow && kind == StyledNodeKind.Element)
        {
            // CSS Ruby 1 section 2.2: boxes directly inside a ruby container or one of its parts are inlinified (CSS Display 3 section 2.7).
            DisplayType pd = st.Styles[new StyleId(_style[parentBox])].Display;
            if (pd.IsRubyInternal || pd is { Outside: OuterDisplay.Inline, Inside: InnerDisplay.Ruby })
            {
                d = new DisplayType(OuterDisplay.Inline, d.Inside == InnerDisplay.Flow ? InnerDisplay.FlowRoot : d.Inside, d.IsListItem);
            }
        }

        if (d.IsContents && s == 0)
        {
            // The root has no parent box to promote its children into, and a tree needs a root box: lay it out as a block.
            d = DisplayType.Block;
        }

        ReplacedKind replaced = st.ReplacedOf(s);
        bool isBr = kind == StyledNodeKind.Element && replaced == ReplacedKind.None && st.TagNameOf(s).Equals("br", StringComparison.Ordinal);
        if (d.IsContents)
        {
            // CSS Display 3 §2.5: the element generates no box and its children are generated as if they were its parent's children;
            // replaced elements and br have no children to promote, so they generate nothing.
            if (replaced == ReplacedKind.None && !isBr && (kind == StyledNodeKind.Element || (kind is StyledNodeKind.Before or StyledNodeKind.After or StyledNodeKind.ScrollMarker && st.FirstChildOf(s) >= 0)))
            {
                PushFrame(s, st.FirstChildOf(s), -1, -1);
            }
            else if (kind is StyledNodeKind.Before or StyledNodeKind.After or StyledNodeKind.ScrollMarker && parentBox >= 0 && !st.TextOf(s).IsEmpty)
            {
                // The generated string of a ::before, ::after or ::scroll-marker that computes to display: contents is its only child, so the text is
                // generated in the pseudo-element's place (CSS Display 3 section 2.5).
                int gt = NewBox(BoxKind.Text, BoxLevel.Inline, FormattingContext.None, BoxTraits.None, sid, s, parentBox);
                if (gt >= 0)
                {
                    MakeFirstLineTwin(gt, st.FirstLineOf(s), s);
                }
            }

            return;
        }

        if (isBr)
        {
            // HTML rendering section 15.3.1 makes a br a newline. Browsers keep it one under any display the author gives it (display: none
            // and contents, handled above, remove it), so no other value reaches the box tree.
            d = DisplayType.Inline;
        }

        // CSS Writing Modes 3 §3.1: an inline box whose block flow direction differs from its parent's computes to inline-block.
        if (d.Outside == OuterDisplay.Inline && d.Inside == InnerDisplay.Flow && parentBox >= 0 && replaced == ReplacedKind.None && !isBr
            && BlockFlowOf(v.WritingMode) != BlockFlowOf(st.Styles[new StyleId(_style[parentBox])].WritingMode))
        {
            d = new DisplayType(OuterDisplay.Inline, InnerDisplay.FlowRoot, d.IsListItem);
        }

        bool combinedCell = false;
        if (kind == StyledNodeKind.Marker && d.Outside == OuterDisplay.Inline && d.Inside == InnerDisplay.Flow && parentBox >= 0 && (BoxKind)_kind[parentBox] != BoxKind.Inline
            && st.Styles[new StyleId(_style[parentBox])].ListStylePosition == ListStylePositionKind.Outside && CombinesUpright(st, s, in v))
        {
            // An outside marker is an inline-block with a line of its own (and so a strut); its text is combined as a run inside it,
            // not the whole box as a cell, so the box is as tall as a line the way a wrapper span around combined text is.
            d = new DisplayType(OuterDisplay.Inline, InnerDisplay.FlowRoot);
        }
        else if (d.Outside == OuterDisplay.Inline && d.Inside == InnerDisplay.Flow && kind is StyledNodeKind.Element or StyledNodeKind.Before or StyledNodeKind.After or StyledNodeKind.Marker && replaced == ReplacedKind.None && !isBr
            && (parentBox < 0 || (_flags[parentBox] & (ushort)BoxTraits.CombinedText) == 0) && CombinesUpright(st, s, in v))
        {
            // CSS Writing Modes 4 §9.1: text-combine-upright sets the text of the element horizontally in a cell one em wide, which
            // is an inline-block in a horizontal flow whose advance in the vertical line is one em.
            sid = CombinedCellStyle(st, sid);
            v = ref st.Styles[sid];
            d = new DisplayType(OuterDisplay.Inline, InnerDisplay.FlowRoot, d.IsListItem);
            combinedCell = true;
        }

        if (kind == StyledNodeKind.Element && replaced == ReplacedKind.None && v.Control != Forms.ControlKind.None && d.Outside != OuterDisplay.None)
        {
            // CSS Display 3 §2.7 and CSS Tables 3 §5.2: a replaced element given a table display type (a form control counts) is handled as block for
            // table and as inline for every other table value, so it stays an atomic box and never becomes a table part.
            if (v.Control == Forms.ControlKind.Fieldset && d.Outside == OuterDisplay.TableInternal)
            {
                // HTML rendering §15.3.13 renders a fieldset as a block box. It is not replaced, so a table-internal display value
                // does not make it a table part: it stays a regular block-level box.
                d = DisplayType.Block;
            }
            else if (d.Outside == OuterDisplay.Inline && d.Inside == InnerDisplay.Flow)
            {
                // A control is always an atomic inline-level box, even with display: inline.
                d = new DisplayType(OuterDisplay.Inline, InnerDisplay.FlowRoot);
            }
            else if (d.Outside == OuterDisplay.TableInternal || d.Inside == InnerDisplay.Table)
            {
                d = d.Outside == OuterDisplay.Block ? new DisplayType(OuterDisplay.Block, InnerDisplay.FlowRoot) : new DisplayType(OuterDisplay.Inline, InnerDisplay.FlowRoot);
            }
        }

        bool outOfFlow = v.IsOutOfFlow;
        BoxTraits flags = outOfFlow ? BoxTraits.OutOfFlow : BoxTraits.None;
        if (d.Outside == OuterDisplay.Block && d.Inside is InnerDisplay.Flow or InnerDisplay.FlowRoot && !outOfFlow && InlinizedByRuby(parentBox))
        {
            // CSS Ruby 1 section 2: the in-flow content of ruby boxes is inlinized, all the way down.
            d = new DisplayType(OuterDisplay.Inline, d.Inside, d.IsListItem);
        }

        if (combinedCell)
        {
            flags |= BoxTraits.CombinedText;
        }

        if (kind == StyledNodeKind.Element && replaced == ReplacedKind.None && !isBr && st.TagNameOf(s).Equals("wbr", StringComparison.Ordinal))
        {
            flags |= BoxTraits.Wbr;
        }

        bool richMarker = kind == StyledNodeKind.Marker;
        if (richMarker)
        {
            flags |= BoxTraits.RichMarker;
            if (parentBox >= 0 && st.Styles[new StyleId(_style[parentBox])].ListStylePosition == ListStylePositionKind.Outside && (BoxKind)_kind[parentBox] != BoxKind.Inline)
            {
                flags |= BoxTraits.OutsideRichMarker; // an inline-level item's marker stays inside (CSS Lists 3 section 3.1)
            }

            if (d.IsBlockLevel)
            {
                // The marker sits in a line: a block display makes it an inline-block (CSS Lists 3 section 3.1).
                d = new DisplayType(OuterDisplay.Inline, d.Inside == InnerDisplay.Flow ? InnerDisplay.FlowRoot : d.Inside);
            }
        }

        if (d.IsListItem)
        {
            flags |= BoxTraits.ListItem;
        }

        // CSS Display 3 §2.7: children of flex and grid containers are blockified.
        if (parentBox >= 0 && (FormattingContext)_ctx[parentBox] is FormattingContext.Flex or FormattingContext.Grid)
        {
            DisplayType blockified = d.Blockified();
            if (blockified != d)
            {
                d = blockified;
                flags |= BoxTraits.Blockified;
            }
        }

        BoxKind bk;
        BoxLevel level;
        FormattingContext ctx;
        if (isBr)
        {
            bk = BoxKind.LineBreak;
            level = BoxLevel.Inline;
            ctx = FormattingContext.None;
        }
        else if (replaced != ReplacedKind.None)
        {
            bk = BoxKind.Replaced;
            level = d.IsBlockLevel ? BoxLevel.Block : BoxLevel.Inline;
            ctx = FormattingContext.None;
        }
        else
        {
            Classify(d, out bk, out level, out ctx);
        }

        // CSS Tables 3 §2.2.1: a table part directly in an inline box does not split it; the parts are wrapped in an anonymous
        // inline-table when the inline box is finished.
        if (d.Outside == OuterDisplay.TableInternal && !outOfFlow && parentBox >= 0 && (BoxKind)_kind[parentBox] == BoxKind.Inline)
        {
            level = BoxLevel.Inline;
            _inlineTableParts = true;
        }

        // CSS2 §9.2.1.1: a block-level box in an inline box splits the inline box around it. Out-of-flow boxes do not split it.
        int placeParent = parentBox;
        int splitBase = -1;
        if (parentBox >= 0 && d.Outside == OuterDisplay.TableInternal && !outOfFlow && (BoxKind)_kind[parentBox] == BoxKind.Inline && !isBr)
        {
            // CSS2 section 17.2.1 stage 3: a table part whose parent is an inline box is wrapped in an anonymous inline-table, so it does
            // not split the inline box the way a block does; the wrapping is done when the inline box ends.
            level = BoxLevel.Inline;
        }
        else if (parentBox >= 0 && level == BoxLevel.Block && !outOfFlow && (BoxKind)_kind[parentBox] == BoxKind.Inline)
        {
            int fc = FindContainerFrame(parentFrame);
            if (fc >= 0)
            {
                placeParent = _frames[fc].Box;
                splitBase = fc + 1;
            }
            else
            {
                level = BoxLevel.Inline;
                if (bk == BoxKind.Container)
                {
                    ctx = ctx == FormattingContext.Block ? FormattingContext.FlowRoot : ctx;
                }

                flags |= BoxTraits.UnsplitBlockInInline;
                Styled.Diagnostics.Add(DiagnosticKind.LimitExceeded, "block-level box inside more than " + MaxSplitDepth.ToString(System.Globalization.CultureInfo.InvariantCulture) + " nested inline boxes is laid out as an inline-block");
            }
        }

        int b = NewBox(bk, level, ctx, flags, sid, s, placeParent);
        if (b < 0)
        {
            return;
        }

        if (splitBase >= 0)
        {
            // The inline box this block split (CSS2 §9.2.1.1); layout moves the block by that box's relative offset (CSS2 §9.4.3).
            _splitOrigin[b] = parentBox;
        }

        if (d.IsRunIn)
        {
            _runInSeen = true;
            if (_structMode)
            {
                _regenFailed = true; // run-ins move between subtrees: generate the whole tree again
            }
        }

        if (level == BoxLevel.Block && !outOfFlow && placeParent >= 0 && (BoxKind)_kind[placeParent] == BoxKind.Container)
        {
            _flags[placeParent] |= (ushort)BoxTraits.HasBlockChild;
        }

        _nodeBox[s] = b;
        if (d.IsRubyInternal && placeParent >= 0 && !InRubyContext(placeParent))
        {
            _flags[placeParent] |= (ushort)BoxTraits.RubyOrphans;
        }

        int leafBlockFrame = _top + 1;
        MakeFirstLineTwin(b, st.FirstLineOf(s), s);
        if (bk == BoxKind.Container && !st.FirstLineBackgroundOf(s).IsNone)
        {
            int bgBox = NewBox(BoxKind.Inline, BoxLevel.Inline, FormattingContext.None, BoxTraits.None, st.FirstLineBackgroundOf(s), s, -1);
            if (bgBox >= 0)
            {
                _firstLineBackground[b] = bgBox;
                _twinOrigin[bgBox] = b;
            }
        }
        if (bk == BoxKind.Replaced && replaced == ReplacedKind.Svg && st.FirstChildOf(s) >= 0)
        {
            // The foreignObject boxes of an inline svg (SVG 2 §13.5) hang off the svg's box; layout places them once its size is known.
            PushFrame(s, st.FirstChildOf(s), b, -1);
        }

        if (bk is BoxKind.Container or BoxKind.Inline)
        {
            bool hasChildren = kind is StyledNodeKind.Element or StyledNodeKind.SliderContainer or StyledNodeKind.SliderTrack or StyledNodeKind.SliderThumb || st.FirstChildOf(s) >= 0;
            PushFrame(s, hasChildren && !ContentsNotRendered(s) ? st.FirstChildOf(s) : -1, b, splitBase);
            if (!hasChildren && !st.TextOf(s).IsEmpty)
            {
                // The generated string of ::before / ::after is the box's only child.
                if (bk == BoxKind.Container && (flags & BoxTraits.CombinedText) == 0 && st.Styles[sid].TextCombineUpright == TextCombineKind.All
                    && st.Styles[sid].WritingMode is WritingModeKind.VerticalRl or WritingModeKind.VerticalLr && !st.TextOf(s).IsWhiteSpace())
                {
                    // Its text is combined as a run of its own, as the text of a block that inherits `all` is (CSS Writing Modes 4 §9.1).
                    StyleId cellSid = CombinedCellStyle(st, sid);
                    ComputedValues cellValues = st.Styles[cellSid];
                    cellValues.Display = new DisplayType(OuterDisplay.Inline, InnerDisplay.FlowRoot);
                    StyleId boxSid = st.Styles.Derive(cellSid, in cellValues);
                    int cell = NewBox(BoxKind.Container, BoxLevel.Inline, FormattingContext.FlowRoot, BoxTraits.CombinedText, boxSid, s, b);
                    if (cell >= 0)
                    {
                        _childLayout[cell] = (byte)ChildLayout.Inline;
                        NewBox(BoxKind.Text, BoxLevel.Inline, FormattingContext.None, BoxTraits.None, cellSid, s, cell);
                    }

                    return;
                }

                int gt = NewBox(BoxKind.Text, BoxLevel.Inline, FormattingContext.None, BoxTraits.None, sid, s, b);
                if (gt >= 0)
                {
                    MakeFirstLineTwin(gt, st.FirstLineOf(s), s);
                }
            }
        }
        else if (splitBase >= 0)
        {
            // A block with no frame of its own (an img, say) splits the inline boxes as soon as it is generated.
            MakeContinuations(splitBase, leafBlockFrame);
        }
    }

    // HTML rendering section 15.5.4: the contents of a closed details element are not rendered, so they have no boxes and every query for
    // them answers with an empty rectangle. (An author's content-visibility: hidden keeps its contents laid out; see ComputedValues.SkipsContents.)
    private bool ContentsNotRendered(int s)
    {
        if ((StyledNodeKind)Styled.KindOf(s) != StyledNodeKind.Element)
        {
            return false;
        }

        // Read in place: a pattern on the returned row would copy all of it for every element.
        ref readonly ComputedValues v = ref Styled.Styles[Styled.StyleOf(s)];
        return v.DetailsClosed && v.SkipsContents;
    }

    private static int BlockFlowOf(WritingModeKind m) => m switch
    {
        WritingModeKind.VerticalRl or WritingModeKind.SidewaysRl => 1,
        WritingModeKind.VerticalLr or WritingModeKind.SidewaysLr => 2,
        _ => 0,
    };

    // Boxes on a block container's first line: a copy of the box carrying the first-line style (CSS2 section 5.12.1). It is in no child list;
    // inline layout uses it for the part of the box that lands on the first line, so the fragments there are the copy's.
    private readonly Dictionary<int, int> _twin = [];
    private readonly Dictionary<int, int> _twinOrigin = [];
    private readonly Dictionary<int, int> _firstLineBackground = [];

    /// <summary>The box that paints the background of a container's first line, or -1.</summary>
    internal int FirstLineBackgroundOf(int container) => _firstLineBackground.Count > 0 && _firstLineBackground.TryGetValue(container, out int t) ? t : -1;

    private void MakeFirstLineTwin(int box, StyleId firstLine, int node)
    {
        if (firstLine.IsNone)
        {
            return;
        }

        int p = _parent[box];
        int tp = p >= 0 && (BoxKind)_kind[p] != BoxKind.Container && _twin.TryGetValue(p, out int pt) ? pt : p;
        int t = NewBox((BoxKind)_kind[box], (BoxLevel)_level[box], (FormattingContext)_ctx[box], (BoxTraits)_flags[box], firstLine, node, -1);
        if (t < 0)
        {
            return;
        }

        _parent[t] = tp;
        _twin[box] = t;
        _twinOrigin[t] = box;
    }

    private readonly Dictionary<int, int> _splitOrigin = [];
    private readonly Dictionary<int, int> _pieceOrigin = [];

    /// <summary>The first piece of an inline box that a block split into pieces (CSS2 §9.2.1.1); any other box is its own.</summary>
    internal int FirstPieceOf(int box) => _pieceOrigin.Count > 0 && _pieceOrigin.TryGetValue(box, out int o) ? o : box;

    /// <summary>The inline box a block-level box split (the box it was written inside), or -1.</summary>
    internal int SplitOriginOf(int box) => _splitOrigin.Count > 0 && _splitOrigin.TryGetValue(box, out int o) ? o : -1;

    /// <summary>The first-line twin of a box (see <see cref="Build"/>), or -1.</summary>
    internal int TwinOf(int box) => _twin.Count > 0 && _twin.TryGetValue(box, out int t) ? t : -1;

    /// <summary>The box a first-line twin copies; any other box is its own.</summary>
    internal int CanonicalOf(int box) => _twinOrigin.Count > 0 && _twinOrigin.TryGetValue(box, out int o) ? o : box;

    private static void Classify(DisplayType d, out BoxKind kind, out BoxLevel level, out FormattingContext ctx)
    {
        switch (d.Outside)
        {
            case OuterDisplay.Block:
                kind = BoxKind.Container;
                level = BoxLevel.Block;
                ctx = d.Inside switch
                {
                    InnerDisplay.FlowRoot => FormattingContext.FlowRoot,
                    InnerDisplay.Table => FormattingContext.Table,
                    InnerDisplay.Flex => FormattingContext.Flex,
                    InnerDisplay.Grid or InnerDisplay.GridLanes => FormattingContext.Grid,
                    _ => FormattingContext.Block,
                };
                return;
            case OuterDisplay.TableInternal:
                kind = BoxKind.Container;
                level = BoxLevel.Block;
                ctx = d.Inside switch
                {
                    InnerDisplay.TableRowGroup => FormattingContext.TableRowGroup,
                    InnerDisplay.TableHeaderGroup => FormattingContext.TableHeaderGroup,
                    InnerDisplay.TableFooterGroup => FormattingContext.TableFooterGroup,
                    InnerDisplay.TableRow => FormattingContext.TableRow,
                    InnerDisplay.TableCell => FormattingContext.TableCell,
                    InnerDisplay.TableColumnGroup => FormattingContext.TableColumnGroup,
                    InnerDisplay.TableColumn => FormattingContext.TableColumn,
                    _ => FormattingContext.TableCaption,
                };
                return;
            default:
                level = BoxLevel.Inline;
                if (d.Inside is InnerDisplay.Flow or InnerDisplay.Ruby || d.IsRubyInternal)
                {
                    kind = BoxKind.Inline;
                    ctx = FormattingContext.None;
                    return;
                }

                kind = BoxKind.Container;
                ctx = d.Inside switch
                {
                    InnerDisplay.Table => FormattingContext.Table,
                    InnerDisplay.Flex => FormattingContext.Flex,
                    InnerDisplay.Grid or InnerDisplay.GridLanes => FormattingContext.Grid,
                    _ => FormattingContext.FlowRoot,
                };
                return;
        }
    }

    // The style of the cell that text-combine-upright turns text into: one em square, set horizontally.
    private static StyleId CombinedCellStyle(StyledTree st, StyleId sid)
    {
        ComputedValues cv = st.Styles[sid];
        cv.WritingMode = WritingModeKind.HorizontalTb;
        if (cv.UnicodeBidi is not (UnicodeBidiKind.BidiOverride or UnicodeBidiKind.IsolateOverride))
        {
            cv.Direction = DirectionKind.Ltr;
        }
        // else: an override reorders the cell's characters in its own direction (css-writing-modes text-combine-upright-rtl-001).
        cv.Width = Length.FromPx(cv.FontSize);
        cv.Height = Length.FromPx(cv.FontSize);
        cv.BoxSizing = BoxSizingKind.ContentBox;
        cv.LineHeight = new Length(LengthKind.Px, cv.FontSize);
        cv.TextAlign = TextAlignKind.Center;
        cv.TextWrapMode = TextWrapModeKind.NoWrap;
        cv.LetterSpacing = Length.Zero;
        return st.Styles.Derive(sid, in cv);
    }

    // CSS Writing Modes 4 §9.1: `all` combines whatever the element holds; `digits N` only a run of at most N ASCII digits that is all of it.
    private static bool CombinesUpright(StyledTree st, int s, in ComputedValues v)
    {
        if (v.TextCombineUpright == TextCombineKind.None || v.WritingMode is not (WritingModeKind.VerticalRl or WritingModeKind.VerticalLr))
        {
            return false;
        }

        if (v.TextCombineUpright == TextCombineKind.All)
        {
            return true;
        }

        int limit = v.TextCombineUpright == TextCombineKind.Digits2 ? 2 : v.TextCombineUpright == TextCombineKind.Digits3 ? 3 : 4;
        int child = st.FirstChildOf(s);
        if (child < 0 || st.NextSiblingOf(child) >= 0 || (StyledNodeKind)st.KindOf(child) != StyledNodeKind.Text)
        {
            return false;
        }

        ReadOnlySpan<char> text = st.TextOf(child);
        if (text.Length == 0 || text.Length > limit)
        {
            return false;
        }

        foreach (char ch in text)
        {
            if (ch is < '0' or > '9')
            {
                return false;
            }
        }

        return true;
    }

    private void AddMarker(int s, int parentBox, StyleId sid)
    {
        if (parentBox < 0)
        {
            return;
        }

        StyleTable styles = Styled.Styles;
        ref readonly ComputedValues mv = ref styles[sid];
        if (!mv.ListStyleTypeIsString && mv.ListStyleType.Equals("none", StringComparison.OrdinalIgnoreCase) && mv.ListStyleImage.Kind != ImageSourceKind.Url)
        {
            return; // CSS Lists 3 §3: list-style-type: none generates no marker (unless content gives it one, which comes with generated content); a list-style-image still does (CSS2 12.5.1)
        }

        bool outside = styles[new StyleId(_style[parentBox])].ListStylePosition == ListStylePositionKind.Outside;
        if (outside && (BoxKind)_kind[parentBox] == BoxKind.Inline)
        {
            // CSS Lists 3 section 3.1: an inline-level list item has no block container to hang the marker outside of, so the marker
            // sits inside, as the first inline of the item.
            outside = false;
            ComputedValues inside = styles[sid];
            inside.ListStylePosition = ListStylePositionKind.Inside;
            sid = styles.Derive(sid, in inside);
        }

        int m = NewBox(BoxKind.Marker, BoxLevel.Inline, FormattingContext.None, outside ? BoxTraits.OutsideMarker : BoxTraits.None, sid, s, parentBox);
        if (m >= 0)
        {
            _nodeBox[s] = m;
        }
    }

    /// <summary>Finds the frame of the block container a chain of inline frames hangs from; -1 when the chain is longer than the limit.</summary>
    private int FindContainerFrame(int parentFrame)
    {
        int f = _frames[parentFrame].Attach;
        int depth = 0;
        while ((BoxKind)_kind[_frames[f].Box] == BoxKind.Inline)
        {
            if (++depth > MaxSplitDepth)
            {
                return -1;
            }

            f = _frames[f - 1].Attach;
        }

        return f;
    }

    private void PushFrame(int node, int next, int box, int splitBase)
    {
        if (_top + 1 == _frames.Length)
        {
            Array.Resize(ref _frames, _frames.Length * 2);
        }

        int index = _top + 1;
        _frames[index] = new BFrame(node, next, box, box >= 0 ? index : _frames[_top].Attach, splitBase);
        _top = index;
    }

    private void Pop()
    {
        BFrame f = _frames[_top];
        if (f.Box >= 0)
        {
            if (((BoxTraits)_flags[f.Box] & BoxTraits.RubyOrphans) != 0)
            {
                WrapOrphanRuby(f.Box);
            }

            if ((BoxKind)_kind[f.Box] == BoxKind.Container)
            {
                FinishContainer(f.Box);
            }
            else
            {
                if ((BoxKind)_kind[f.Box] == BoxKind.Inline)
                {
                    for (int c = _first[f.Box]; c >= 0; c = _next[c])
                    {
                        if (RoleOf(c) != 0)
                        {
                            WrapStrayTableParts(f.Box);
                            break;
                        }
                    }
                }

                _childLayout[f.Box] = (byte)(_first[f.Box] >= 0 ? ChildLayout.Inline : ChildLayout.Empty);
                if (_inlineTableParts && (BoxKind)_kind[f.Box] == BoxKind.Inline)
                {
                    WrapStrayTableParts(f.Box, true);
                }

                if ((BoxKind)_kind[f.Box] == BoxKind.Inline && (BoxTraits)_flags[f.Box] is var tr && (tr & BoxTraits.Continuation) == 0
                    && Styled.Styles[new StyleId(_style[f.Box])].Display is { Outside: OuterDisplay.Inline, Inside: InnerDisplay.Ruby })
                {
                    FixupRuby(f.Box);
                }
            }
        }

        if (f.SplitBase >= 0)
        {
            MakeContinuations(f.SplitBase, _top);
        }

        _top--;
    }

    /// <summary>
    /// After a block-level box that split the inline boxes of frames <paramref name="splitBase"/> up to <paramref name="blockFrame"/>
    /// (exclusive) has been generated, open a continuation of each inline box after it, nested like the originals (CSS2 §9.2.1.1).
    /// </summary>
    private void MakeContinuations(int splitBase, int blockFrame)
    {
        int containerBox = _frames[splitBase - 1].Box;
        int last = -1;
        for (int i = splitBase; i < blockFrame; i++)
        {
            int old = _frames[i].Box;
            if (old < 0)
            {
                continue;
            }

            BoxTraits flags = (BoxTraits)_flags[old] & ~BoxTraits.ListItem | BoxTraits.Continuation;
            int c = NewBox(BoxKind.Inline, (BoxLevel)_level[old], FormattingContext.None, flags, new StyleId(_style[old]), _node[old], last >= 0 ? last : containerBox);
            if (c < 0)
            {
                return;
            }

            _nextPiece[old] = c;
            _pieceOrigin[c] = _pieceOrigin.TryGetValue(old, out int po) ? po : old;
            _frames[i].Box = c;
            last = c;
        }
    }

    // ---- finishing a container: anonymous block wrapping and white space (CSS2 §9.2.1.1, CSS Text 3 §4.1.1) ----

    private void FinishContainer(int box)
    {
        switch ((FormattingContext)_ctx[box])
        {
            case FormattingContext.Block:
            case FormattingContext.FlowRoot:
            case FormattingContext.TableCell:
            case FormattingContext.TableCaption:
                WrapStrayTableParts(box);
                FinishFlow(box);
                break;
            case FormattingContext.Table:
            case FormattingContext.TableRowGroup:
            case FormattingContext.TableHeaderGroup:
            case FormattingContext.TableFooterGroup:
            case FormattingContext.TableRow:
            case FormattingContext.TableColumnGroup:
            case FormattingContext.TableColumn:
                FinishTablePart(box);
                break;
            case FormattingContext.Flex:
            case FormattingContext.Grid:
                FinishItems(box);
                break;
            default:
                // Table structure and ruby: only the white space between children goes; the table support adds the rest.
                for (int c = _first[box]; c >= 0;)
                {
                    int next = _next[c];
                    if (IsCollapsibleWhiteSpace(c))
                    {
                        Discard(c);
                    }

                    c = next;
                }

                _childLayout[box] = (byte)(_first[box] >= 0 ? ChildLayout.Block : ChildLayout.Empty);
                break;
        }
    }

    // CSS Lists 3 section 3.1: the marker belongs to the first line box of the list item. When the item's content starts with blocks, the
    // line box is the first one in the first block that has any, so the marker moves there (an empty block has no line box).
    private void MoveMarkerToFirstLine(int item)
    {
        int marker = _first[item];
        if (marker < 0 || (_flags[marker] & (ushort)BoxTraits.OutsideRichMarker) == 0)
        {
            return; // an inside marker is an inline box of the item itself: blocks after it get their own lines (CSS2 section 12.5.1)
        }

        Span<int> stack = stackalloc int[MaxMarkerDepth];
        int sp = 0;
        int node = item;
        int c = _next[marker];
        int target = -1;
        while (true)
        {
            if (c < 0)
            {
                if (sp == 0)
                {
                    return;
                }

                c = _next[stack[--sp]];
                continue;
            }

            if (IsNeutral(c))
            {
                c = _next[c];
                continue;
            }

            if (_level[c] != (byte)BoxLevel.Block || (BoxKind)_kind[c] != BoxKind.Container)
            {
                if (IsCollapsibleWhiteSpace(c))
                {
                    c = _next[c];
                    continue;
                }

                return; // inline content before any block: the marker stays in the item's own first line
            }

            if (_childLayout[c] == (byte)ChildLayout.Inline)
            {
                target = c;
                break;
            }

            if (_childLayout[c] == (byte)ChildLayout.Block && sp < stack.Length)
            {
                stack[sp++] = c;
                node = c;
                c = _first[c];
                continue;
            }

            c = _next[c];
        }

        _ = node;
        int after = _next[marker];
        _first[item] = after;
        if (after >= 0)
        {
            _prev[after] = -1;
        }
        else
        {
            _last[item] = -1;
        }

        int head = _first[target];
        _parent[marker] = target;
        _prev[marker] = -1;
        _next[marker] = head;
        if (head >= 0)
        {
            _prev[head] = marker;
        }
        else
        {
            _last[target] = marker;
        }

        _first[target] = marker;
    }

    private const int MaxMarkerDepth = 64;

    private void FinishFlow(int box)
    {
        if (_runInSeen && ((BoxTraits)_flags[box] & BoxTraits.HasBlockChild) != 0)
        {
            RunInFixup(box);
        }

        if ((((BoxTraits)_flags[box]) & (BoxTraits.ListItem | BoxTraits.HasBlockChild)) == (BoxTraits.ListItem | BoxTraits.HasBlockChild))
        {
            MoveMarkerToFirstLine(box);
        }

        if (((BoxTraits)_flags[box] & BoxTraits.HasBlockChild) == 0)
        {
            // An inline formatting context (or empty): trim the white space that would collapse away at the line edges.
            if (_first[box] >= 0)
            {
                int head = _first[box], tail = _last[box];
                TrimRun(ref head, ref tail);
            }

            bool any = false, inline = false;
            for (int c = _first[box]; c >= 0; c = _next[c])
            {
                any = true;
                if (!IsNeutral(c))
                {
                    inline = true;
                    break;
                }
            }

            _childLayout[box] = (byte)(!any ? ChildLayout.Empty : inline ? ChildLayout.Inline : ChildLayout.Block);
            return;
        }

        // CSS2 §9.2.1.1: when a block container has block-level children, wrap each run of inline-level children in an anonymous block.
        int runHead = -1, runTail = -1;
        for (int c = _first[box]; c >= 0;)
        {
            int next = _next[c];
            if (IsNeutral(c))
            {
                if (runHead >= 0)
                {
                    runTail = c;
                }
            }
            else if (_level[c] == (byte)BoxLevel.Block)
            {
                FlushRun(box, ref runHead, ref runTail);
            }
            else
            {
                if (runHead < 0)
                {
                    runHead = c;
                }

                runTail = c;
            }

            c = next;
        }

        FlushRun(box, ref runHead, ref runTail);
        _childLayout[box] = (byte)ChildLayout.Block;
    }

    private void FlushRun(int parent, ref int head, ref int tail)
    {
        if (head < 0)
        {
            return;
        }

        if (TrimRun(ref head, ref tail))
        {
            WrapRun(parent, head, tail);
        }

        head = -1;
        tail = -1;
    }

    /// <summary>
    /// Removes white-space-only text that would collapse away at the edges of a run of inline-level siblings and reports
    /// whether in-flow inline content remains. <paramref name="head"/> and <paramref name="tail"/> are updated.
    /// </summary>
    private bool TrimRun(ref int head, ref int tail)
    {
        int parent = _parent[head];
        int before = _prev[head];
        int after = _next[tail];
        for (int c = head; c != after && c >= 0;)
        {
            int next = _next[c];
            if (IsNeutral(c))
            {
                c = next;
            }
            else if (IsCollapsibleWhiteSpace(c))
            {
                Discard(c);
                c = next;
            }
            else
            {
                break;
            }
        }

        int cur = after >= 0 ? _prev[after] : _last[parent];
        while (cur >= 0 && cur != before)
        {
            int prev = _prev[cur];
            if (IsNeutral(cur))
            {
                cur = prev;
            }
            else if (IsCollapsibleWhiteSpace(cur))
            {
                Discard(cur);
                cur = prev;
            }
            else
            {
                break;
            }
        }

        head = before >= 0 ? _next[before] : _first[parent];
        tail = after >= 0 ? _prev[after] : _last[parent];
        if (head < 0 || head == after)
        {
            head = tail = -1; // trimming emptied the run
            return false;
        }

        for (int c = head; c >= 0; c = c == tail ? -1 : _next[c])
        {
            if (!IsNeutral(c))
            {
                return true;
            }
        }

        return false;
    }

    // The first line of a container whose content starts with inline-level boxes before a block (the first piece of a block-in-inline, or
    // text before a child block) is the first line of the anonymous block that wraps them, so that block takes the container's first-line
    // style (CSS Pseudo-Elements 4 section 2.1: the first formatted line of the box, wherever it sits).
    private void MakeAnonymousFirstLineTwin(int parent, int anon, int head)
    {
        if (_twin.Count == 0 || !_twin.TryGetValue(parent, out int pt))
        {
            return;
        }

        for (int c = _prev[head]; c >= 0; c = _prev[c])
        {
            if (!IsNeutral(c))
            {
                return;
            }
        }

        StyleId style = Styled.Styles.GetAnonymous(new StyleId(_style[pt]), DisplayType.Block);
        int t = NewBox(BoxKind.Container, BoxLevel.Block, FormattingContext.Block, BoxTraits.Anonymous, style, -1, -1);
        if (t < 0)
        {
            return;
        }

        _parent[t] = parent;
        _twin[anon] = t;
        _twinOrigin[t] = anon;
        if (_firstLineBackground.TryGetValue(parent, out int bg))
        {
            int nbg = NewBox(BoxKind.Inline, BoxLevel.Inline, FormattingContext.None, BoxTraits.None, new StyleId(_style[bg]), -1, -1);
            if (nbg >= 0)
            {
                _firstLineBackground[anon] = nbg;
                _twinOrigin[nbg] = anon;
            }
        }
    }

    private void WrapRun(int parent, int head, int tail)
    {
        StyleId style = Styled.Styles.GetAnonymous(new StyleId(_style[parent]), DisplayType.Block);
        UnicodeBidiKind bidi = Styled.Styles[new StyleId(_style[parent])].UnicodeBidi;
        if (bidi is UnicodeBidiKind.BidiOverride or UnicodeBidiKind.IsolateOverride or UnicodeBidiKind.Plaintext)
        {
            // The inline content around a child block belongs to its container's paragraph, so its override or plaintext resolution
            // reaches the anonymous blocks that hold it (CSS Writing Modes 4 §2.4, unicode-bidi applies to the element's inline content).
            ComputedValues av = Styled.Styles[style];
            av.UnicodeBidi = bidi;
            style = Styled.Styles.Derive(style, in av);
        }

        int anon = NewBox(BoxKind.Container, BoxLevel.Block, FormattingContext.Block, BoxTraits.Anonymous, style, -1, -1);
        if (anon < 0)
        {
            return;
        }

        MakeAnonymousFirstLineTwin(parent, anon, head);
        int before = _prev[head];
        int after = _next[tail];
        _parent[anon] = parent;
        _prev[anon] = before;
        _next[anon] = after;
        if (before >= 0)
        {
            _next[before] = anon;
        }
        else
        {
            _first[parent] = anon;
        }

        if (after >= 0)
        {
            _prev[after] = anon;
        }
        else
        {
            _last[parent] = anon;
        }

        _prev[head] = -1;
        _next[tail] = -1;
        _first[anon] = head;
        _last[anon] = tail;
        for (int c = head; c >= 0; c = _next[c])
        {
            _parent[c] = anon;
            if (_twin.Count > 0 && _twin.TryGetValue(c, out int ct) && _parent[ct] == parent)
            {
                _parent[ct] = anon; // a first-line twin keeps the parent chain of its box
            }
        }

        _childLayout[anon] = (byte)ChildLayout.Inline;
    }

    private void FinishItems(int box)
    {
        // Flexbox §4 and Grid §6: each contiguous run of text in a flex or grid container becomes an anonymous block item; a run of only
        // collapsible white space is not rendered. White space between two text boxes belongs to the run (display: contents children
        // put their text next to each other), so the run is judged as a whole.
        int runHead = -1, runTail = -1;
        bool anyText = false;
        for (int c = _first[box]; c >= 0;)
        {
            int next = _next[c];
            // A br is inline content like the text around it, so it joins the run's anonymous item (it breaks the line inside it).
            bool lineBreak = (BoxKind)_kind[c] == BoxKind.LineBreak;
            if ((BoxKind)_kind[c] == BoxKind.Text || lineBreak)
            {
                if (runHead < 0)
                {
                    runHead = c;
                }

                runTail = c;
                anyText |= !lineBreak && !IsWhiteSpaceOnly(c);
            }
            else if (runHead >= 0)
            {
                FlushItemRun(box, runHead, runTail, anyText);
                runHead = runTail = -1;
                anyText = false;
            }

            c = next;
        }

        if (runHead >= 0)
        {
            FlushItemRun(box, runHead, runTail, anyText);
        }

        _childLayout[box] = (byte)(_first[box] >= 0 ? ChildLayout.Block : ChildLayout.Empty);
    }

    private void FlushItemRun(int box, int head, int tail, bool anyText)
    {
        if (anyText)
        {
            WrapRun(box, head, tail);
            return;
        }

        for (int c = head; c >= 0;)
        {
            int next = c == tail ? -1 : _next[c];
            Discard(c);
            c = next;
        }
    }

    /// <summary>Out-of-flow boxes and outside markers do not take part in the lines or block stack of their parent.</summary>
    private bool IsNeutral(int b) => ((BoxTraits)_flags[b] & (BoxTraits.OutOfFlow | BoxTraits.OutsideMarker)) != 0;

    /// <summary>
    /// A text box of only document white space that the <c>white-space</c> of its style collapses away (CSS Text 3 §4.1.1):
    /// not under <c>preserve</c>, <c>preserve-spaces</c> or <c>break-spaces</c>, and not under <c>preserve-breaks</c> when it has a line break.
    /// </summary>
    private bool IsCollapsibleWhiteSpace(int b)
    {
        if ((BoxKind)_kind[b] != BoxKind.Text)
        {
            return false;
        }

        WhiteSpaceCollapseKind mode = Styled.Styles[new StyleId(_style[b])].WhiteSpaceCollapse;
        if (mode is WhiteSpaceCollapseKind.Preserve or WhiteSpaceCollapseKind.PreserveSpaces or WhiteSpaceCollapseKind.BreakSpaces)
        {
            return false;
        }

        foreach (char ch in Styled.TextOf(_node[b]))
        {
            if (ch is '\n' or '\r')
            {
                if (mode == WhiteSpaceCollapseKind.PreserveBreaks)
                {
                    return false;
                }
            }
            else if (ch is not (' ' or '\t'))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>A text box of nothing but white space characters, whatever its <c>white-space</c> says (Flexbox §4, Grid §6: such a run is not rendered).</summary>
    private bool IsWhiteSpaceOnly(int b)
    {
        if ((BoxKind)_kind[b] != BoxKind.Text)
        {
            return false;
        }

        foreach (char ch in Styled.TextOf(_node[b]))
        {
            if (ch is not (' ' or '\t' or '\n' or '\r' or '\f'))
            {
                return false;
            }
        }

        return true;
    }

    private struct BFrame(int node, int next, int box, int attach, int splitBase)
    {
        public int Node = node;
        public int Next = next;
        public int Box = box;
        public int Attach = attach;
        public int SplitBase = splitBase;
    }
}
