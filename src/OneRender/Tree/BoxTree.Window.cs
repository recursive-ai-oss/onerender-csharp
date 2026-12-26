using OneRender.Style;

namespace OneRender.Tree;

public sealed partial class BoxTree
{
    // ---------------------------------------------------------------------------------------------------------------------
    // Regeneration of a window of a long list.
    //
    // A block container whose children are all block-level boxes (a list of rows) gains, loses or moves a few children: the boxes of those children
    // are made or dropped where they stand, and every other child keeps its box without being visited. Nothing a child does depends on its siblings
    // when each of them is a block box of its own (no anonymous box wraps a run of inline content, no white space is trimmed between them), so the
    // result is the one a full regeneration of the container gives. A change that does not fit that (an inline sibling, an anonymous wrapper beside
    // the edit, a box that leaves for another container) is left to the full regeneration.
    // ---------------------------------------------------------------------------------------------------------------------

    /// <summary>Whether a few children of a long block container are made again where they stand instead of every child. Off only to compare timings and results in tests.</summary>
    internal static bool WindowedRegenerationEnabled { get => !t_windowedRegenerationEnabledOff; set => t_windowedRegenerationEnabledOff = !value; }

    [System.ThreadStatic]
    private static bool t_windowedRegenerationEnabledOff;

    /// <summary>
    /// Whether the rows of a long table body (or header or footer group) are made and dropped one by one where they stand. The rows are the group's only children and
    /// each is a table row of its own, so what one row's boxes are never depends on the rows beside it (CSS2 §17.2.1).
    /// </summary>
    internal static bool TableRowWindowEnabled { get => !t_tableRowWindowEnabledOff; set => t_tableRowWindowEnabledOff = !value; }

    [System.ThreadStatic]
    private static bool t_tableRowWindowEnabledOff;

    private const int MaxWindowEdits = 32;

    // True while the container of the window being regenerated is a row group: its children are table rows, not blocks.
    private bool _winGroup;

    // Insertion point for the next box made as a child of _placeParent: before this box (-1 for the end), or -2 for no placement in force.
    private int _placeBefore = -2;
    private int _placeParent = -1;

    private readonly int[] _winNew = new int[MaxWindowEdits];
    private readonly int[] _winGone = new int[MaxWindowEdits];
    private readonly int[] _winGoneNode = new int[MaxWindowEdits];
    private readonly int[] _winEdge = new int[MaxWindowEdits * 3];
    private readonly int[] _winGonePrev = new int[MaxWindowEdits];
    private readonly int[] _winGoneNext = new int[MaxWindowEdits];
    private readonly int[] _winNewOldBox = new int[MaxWindowEdits];
    private int _winNewCount;
    private int _winGoneCount;

    // What the last windowed regeneration did, for the layout that follows it: the container, the boxes that were added as its children, and the boxes it dropped
    // (kept intact, unlinked, until the layout has read them: see ReleaseDropped).
    private int _structContainer = -1;
    private int[] _structAdded = new int[MaxWindowEdits];
    private int _structAddedCount;
    private int[] _structGone = new int[MaxWindowEdits];
    private int _structGoneCount;
    private int[] _structAddedMark = [];
    private int _structAddedStamp;

    /// <summary>The container whose children the last structural change added to and dropped from in place, or -1 when the change was another kind.</summary>
    internal int StructContainer => _structContainer;

    /// <summary>How many children the last windowed regeneration added.</summary>
    internal int StructAddedCount => _structAddedCount;

    /// <summary>The <paramref name="i"/>-th child box added by the last windowed regeneration, in the order they were made.</summary>
    internal int StructAddedAt(int i) => _structAdded[i];

    /// <summary>How many children the last windowed regeneration dropped.</summary>
    internal int StructGoneCount => _structGoneCount;

    /// <summary>The <paramref name="i"/>-th child box the last windowed regeneration dropped; its subtree is unlinked but intact until <see cref="ClearDirty"/>.</summary>
    internal int StructGoneAt(int i) => _structGone[i];

    /// <summary>True when box <paramref name="b"/> is one of the children the last windowed regeneration added.</summary>
    internal bool IsStructAdded(int b) => (uint)b < (uint)_structAddedMark.Length && _structAddedMark[b] == _structAddedStamp;

    private void ForgetStructural()
    {
        _structContainer = -1;
        _structAddedCount = 0;
        if (_structGoneCount > 0)
        {
            for (int i = 0; i < _structGoneCount; i++)
            {
                ReleaseSubtree(_structGone[i]);
            }

            _structGoneCount = 0;
        }
    }

    // Whether node is a descendant of a child of x that this window makes again (the cells of a new row, the text of a new block).
    private bool InsideNewChild(StyledTree st, int node, int x)
    {
        int top = node;
        for (int guard = 0; guard < 100000; guard++)
        {
            int p = st.ParentOf(top);
            if (p < 0)
            {
                return false;
            }

            if (p == x)
            {
                break;
            }

            top = p;
        }

        for (int i = 0; i < _winNewCount; i++)
        {
            if (_winNew[i] == top)
            {
                return true;
            }
        }

        return false;
    }

    private bool SeenInWindow(int node)
    {
        for (int i = 0; i < _winNewCount; i++)
        {
            if (_winNew[i] == node)
            {
                return true;
            }
        }

        for (int i = 0; i < _winGoneCount; i++)
        {
            if (_winGoneNode[i] == node)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>The source line of <c>BoxTree.Window.cs</c> where the last windowed regeneration gave up (a diagnostic for tests); negative when the generation had to start over.</summary>
    internal int WindowDecline { get; private set; }

    private bool WinNo([System.Runtime.CompilerServices.CallerLineNumber] int line = 0)
    {
        WindowDecline = line;
        return false;
    }

    // The windowed regeneration found, after it began to change the tree, that the change does not fit. Everything it did is taken back, so the box tree and every
    // table beside it stand as they did before the attempt, and the caller makes the container again in full (false, like a refusal before the first change).
    // Boxes it dropped go back where they were, in reverse order of their removal; boxes it made are unlinked and released.
    private bool WinUndo(int c, int createdStart, byte savedChildLayout, ushort savedFlags, [System.Runtime.CompilerServices.CallerLineNumber] int line = 0)
    {
        _top = -1;
        _placeBefore = -2;
        _placeParent = -1;
        _regenFailed = false;
        for (int i = createdStart; i < _createdCount; i++)
        {
            int b = _created[i];
            if (_parent[b] == c)
            {
                Unlink(b);
            }
        }

        for (int i = createdStart; i < _createdCount; i++)
        {
            int b = _created[i];
            if (_parent[b] < 0 && _node[b] >= -1 && _fresh[b] != 0)
            {
                ReleaseSubtree(b);
            }
        }

        _createdCount = createdStart;
        for (int i = _winGoneCount - 1; i >= 0; i--)
        {
            int g = _winGone[i], p = _winGonePrev[i], n = _winGoneNext[i];
            _parent[g] = c;
            _prev[g] = p;
            _next[g] = n;
            if (p >= 0)
            {
                _next[p] = g;
            }
            else
            {
                _first[c] = g;
            }

            if (n >= 0)
            {
                _prev[n] = g;
            }
            else
            {
                _last[c] = g;
            }
        }

        // The nodes of the dropped boxes point at their boxes again (the boxes made in their place were released above).
        for (int i = 0; i < _winGoneCount; i++)
        {
            int sp = 0;
            Ensure(ref _rel, 1);
            _rel[sp++] = _winGone[i];
            while (sp > 0)
            {
                int b = _rel[--sp];
                int node = _node[b];
                if (node >= 0 && node < _nodeBox.Length)
                {
                    _nodeBox[node] = b;
                }

                for (int ch = _first[b]; ch >= 0; ch = _next[ch])
                {
                    Ensure(ref _rel, sp + 1);
                    _rel[sp++] = ch;
                }
            }
        }

        for (int i = 0; i < _winNewCount; i++)
        {
            int s = _winNew[i];
            if (s < _nodeBox.Length)
            {
                _nodeBox[s] = _winNewOldBox[i];
            }
        }

        _childLayout[c] = savedChildLayout;
        _flags[c] = savedFlags;
        _structContainer = -1;
        _structAddedCount = 0;
        _structGoneCount = 0;
        ForgetAddedMarks();
        WindowDecline = -line;
        return false;
    }

    // No box counts as added by a windowed regeneration any more (the marks are read through the stamp).
    private void ForgetAddedMarks()
    {
        if (++_structAddedStamp == int.MaxValue)
        {
            Array.Clear(_structAddedMark);
            _structAddedStamp = 1;
        }
    }

    private bool WinFail([System.Runtime.CompilerServices.CallerLineNumber] int line = 0)
    {
        WindowDecline = -line;
        return true;
    }

    // Whether the nearest sibling of node s on one side that is not white space or undisplayed is a block box of container c (or already known to become one),
    // or there is none.
    private bool BlockSide(int s, bool before, int c)
    {
        StyledTree st = Styled;
        int q = -1;
        if (before)
        {
            // The styled tree links forward only: the nearest significant sibling before s is found from the first child (a short walk, or a decline).
            int hops = 0;
            for (int p = st.FirstChildOf(st.ParentOf(s)); p >= 0 && p != s; p = st.NextSiblingOf(p))
            {
                if (++hops > 64)
                {
                    return false;
                }

                if (!Insignificant(p))
                {
                    q = p;
                }
            }
        }
        else
        {
            int hops = 0;
            for (int p = st.NextSiblingOf(s); p >= 0; p = st.NextSiblingOf(p))
            {
                if (++hops > 64)
                {
                    return false;
                }

                if (!Insignificant(p))
                {
                    q = p;
                    break;
                }
            }
        }

        if (q < 0)
        {
            return true;
        }

        if ((StyledNodeKind)st.KindOf(q) != StyledNodeKind.Element)
        {
            return false;
        }

        ref readonly ComputedValues qv = ref st.Styles[st.StyleOf(q)];
        if (_mark[q] == _markStamp)
        {
            return qv.Display.Outside == OuterDisplay.Block && !qv.Display.IsContents && !qv.IsOutOfFlow;
        }

        int qb = _nodeBox[q];
        return qb >= 0 && _node[qb] == q && _parent[qb] == c && PlainBlockChild(qb);
    }

    // White space that collapses, and what is not displayed, leave no box between blocks.
    private bool Insignificant(int q)
    {
        StyledTree st = Styled;
        ref readonly ComputedValues qv = ref st.Styles[st.StyleOf(q)];
        var qk = (StyledNodeKind)st.KindOf(q);
        if (qk == StyledNodeKind.Text)
        {
            return st.TextOf(q).IsWhiteSpace() && qv.WhiteSpaceCollapse == WhiteSpaceCollapseKind.Collapse;
        }

        return qk == StyledNodeKind.Element && qv.Display.IsNone;
    }

    // The controls that are drawn from their own box alone: no drop-down, list, gauge or slider with parts kept beside the box.
    private static bool PlainControl(Forms.ControlKind kind) => kind is Forms.ControlKind.None or Forms.ControlKind.TextField or Forms.ControlKind.Password
        or Forms.ControlKind.ButtonInput or Forms.ControlKind.Checkbox or Forms.ControlKind.Radio or Forms.ControlKind.Button;

    // The allowed new row: its whole subtree is plain flow (blocks, inlines, text, table parts) or laid out on its own (flex, grid, flow-root), with no float, position, transform, effect, overflow clip,
    // list item, drop-down or gauge, replaced content, contents or multi-column box. Then the boxes it makes depend on nothing outside it and its paint is its own.
    private bool PlainSubtree(int root)
    {
        StyledTree st = Styled;
        int visited = 0;
        int a = root;
        while (a >= 0)
        {
            if (++visited > 512)
            {
                return false;
            }

            if (st.KindOf(a) == (byte)StyledNodeKind.Element)
            {
                ref readonly ComputedValues v = ref st.Styles[st.StyleOf(a)];
                DisplayType d = v.Display;
                if (!d.IsNone)
                {
                    // A flex, grid or flow-root box lays its content out on its own, so what it holds stays inside it as plain flow does.
                    bool flow = d.Inside is InnerDisplay.Flow or InnerDisplay.FlowRoot or InnerDisplay.Flex or InnerDisplay.Grid || d.Outside == OuterDisplay.TableInternal;
                    if (!flow || d.IsContents || d.IsRunIn || d.IsListItem || v.IsOutOfFlow || v.Floating != FloatKind.None || v.Position != PositionKind.Static || v.HasTransform
                        || v.CreatesEffectContext || v.OverflowX != OverflowKind.Visible || v.OverflowY != OverflowKind.Visible || v.HasPaintContainment || v.IsMulticol
                        || !PlainControl(v.Control) || st.ReplacedOf(a) != ReplacedKind.None || v.WritingMode != WritingModeKind.HorizontalTb || v.TextDecorationLine != TextDecorationLines.None
                        || v.HasOutline || v.TextCombineUpright != TextCombineKind.None || v.Contain != ContainParts.None)
                    {
                        return false;
                    }
                }
            }

            int c = st.FirstChildOf(a);
            if (c >= 0)
            {
                a = c;
                continue;
            }

            while (a >= 0 && a != root && st.NextSiblingOf(a) < 0)
            {
                a = st.ParentOf(a);
            }

            a = a == root ? -1 : st.NextSiblingOf(a);
        }

        return true;
    }

    private bool PlainBlockChild(int b)
    {
        const ushort Bad = (ushort)(BoxTraits.Anonymous | BoxTraits.Continuation | BoxTraits.OutOfFlow | BoxTraits.OutsideMarker | BoxTraits.CombinedText | BoxTraits.RubyOrphans);
        if (_winGroup)
        {
            // A table row: the only table-part hazard in it is its own.
            return (BoxKind)_kind[b] == BoxKind.Container && (FormattingContext)_ctx[b] == FormattingContext.TableRow && _level[b] == (byte)BoxLevel.Block && (_flags[b] & Bad) == 0
                && _node[b] >= 0 && _nextPiece[b] < 0 && (_hazard[b] & ~HazardTable) == 0;
        }

        return (BoxKind)_kind[b] is BoxKind.Container or BoxKind.Replaced && _level[b] == (byte)BoxLevel.Block && (_flags[b] & Bad) == 0 && _node[b] >= 0 && _nextPiece[b] < 0
            && _hazard[b] == 0;
    }

    /// <summary>
    /// Brings the children of container <paramref name="c"/> (made from styled node <paramref name="x"/>) up to date by making only the boxes of the nodes that were
    /// added, moved or removed. False, with nothing changed, when the change does not fit (a refusal after the first change takes it all back, see WinUndo), so the caller generates the container
    /// again.
    /// </summary>
    private bool TryRegenerateWindow(int x, int c, CancellationToken cancellationToken)
    {
        StyledTree st = Styled;
        var cctx = (FormattingContext)_ctx[c];
        bool group = TableRowWindowEnabled && cctx is FormattingContext.TableRowGroup or FormattingContext.TableHeaderGroup or FormattingContext.TableFooterGroup;
        if (!WindowedRegenerationEnabled || (BoxKind)_kind[c] != BoxKind.Container || _node[c] != x || _childLayout[c] != (byte)ChildLayout.Block
            || (group ? (_hazard[c] & ~HazardTable) != 0 : _hazard[c] != 0)
            || (!group && cctx is not (FormattingContext.Block or FormattingContext.FlowRoot)) || _nextPiece[c] >= 0
            || (_flags[c] & (ushort)(BoxTraits.Anonymous | BoxTraits.Continuation | BoxTraits.ListItem | BoxTraits.CombinedText | BoxTraits.RubyOrphans)) != 0
            || ContentsNotRendered(x) || _twin.Count > 0 || _spanOverride.Count > 0 || _pieceOrigin.Count > 0 || _splitOrigin.Count > 0 || _firstLineBackground.Count > 0)
        {
            return WinNo();
        }

        // Which nodes the change made new in this container, and which boxes of it are gone.
        _winGroup = group;
        _winNewCount = 0;
        _winGoneCount = 0;
        bool deepMarked = false;
        int n = st.PendingCount;
        for (int k = 0; k < n; k++)
        {
            int node = st.PendingNode(k);
            if (node == x)
            {
                continue;
            }

            if (SeenInWindow(node))
            {
                return WinNo();
            }

            bool dead = IsDead(st, node);
            bool mine = !dead && st.ParentOf(node) == x;
            NodeChanges kinds = st.PendingKinds(k);
            bool isNew = mine && _mark[node] == _markStamp;
            int ob = node < _nodeBox.Length ? _nodeBox[node] : -1;
            bool inC = ob >= 0 && _node[ob] == node && _parent[ob] == c;
            if (ob < 0 && (isNew || dead) && st.KindOf(node) == (byte)StyledNodeKind.Element)
            {
                // A node that had no box of its own because it was display: contents has its children's boxes in this container; they would be left behind.
                StyleId was = (kinds & NodeChanges.Style) != 0 ? st.OldStyleOf(node) : st.StyleOf(node);
                if ((uint)was.Index < (uint)st.Styles.Count && st.Styles[was].Display.IsContents)
                {
                    return WinNo();
                }
            }

            if (isNew)
            {
                if (_winNewCount == MaxWindowEdits)
                {
                    return WinNo();
                }

                _winNew[_winNewCount++] = node;
            }
            else if (mine && (kinds & (NodeChanges.Added | NodeChanges.TextStructure)) != 0)
            {
                return WinNo();
            }
            else if (!mine && !dead && _mark[node] == _markStamp)
            {
                deepMarked = true;
            }

            if (inC && (dead || !mine || isNew))
            {
                if (_winGoneCount == MaxWindowEdits || !PlainBlockChild(ob))
                {
                    return WinNo();
                }

                _winGone[_winGoneCount] = ob;
                _winGoneNode[_winGoneCount++] = node;
            }
            else if (ob >= 0 && isNew && !inC)
            {
                return WinNo();
            }
        }

        if (_winNewCount + _winGoneCount == 0)
        {
            return WinNo();
        }

        // A node made again that is neither one of this container's children nor inside one that this window makes again sits inside an inline box (or another box the
        // target was found through): only the full regeneration of the container makes that again.
        for (int k = 0; k < n && deepMarked; k++)
        {
            int node = st.PendingNode(k);
            if (node != x && !IsDead(st, node) && st.ParentOf(node) != x && _mark[node] == _markStamp && !InsideNewChild(st, node, x))
            {
                return WinNo();
            }
        }

        // A node that is gone and whose box is somewhere in this container must be in one of the boxes dropped: a box inside an anonymous wrapper or another kept
        // child would stay behind.
        for (int k = 0; k < n; k++)
        {
            int node = st.PendingNode(k);
            int ob = node < _nodeBox.Length ? _nodeBox[node] : -1;
            if (node == x || ob < 0 || _node[ob] != node || !IsDead(st, node))
            {
                continue;
            }

            int top = ob;
            for (int guard = 0; _parent[top] >= 0 && _parent[top] != c && guard < 100000; guard++)
            {
                top = _parent[top];
            }

            if (_parent[top] != c)
            {
                continue; // not in this container: the box was already dropped with an ancestor, or belongs to another one
            }

            bool dropped = false;
            for (int i = 0; i < _winGoneCount && !dropped; i++)
            {
                dropped = _winGone[i] == top;
            }

            if (!dropped)
            {
                return WinNo();
            }
        }

        // A node made again must give exactly one plain block box, or none (display: none, white space between blocks).
        for (int i = 0; i < _winNewCount; i++)
        {
            int s = _winNew[i];
            var kind = (StyledNodeKind)st.KindOf(s);
            ref readonly ComputedValues v = ref st.Styles[st.StyleOf(s)];
            if (kind == StyledNodeKind.Text)
            {
                // White space makes no box between blocks. Beside inline content it is part of a line (and of the anonymous box that wraps it), which only the
                // full pass makes.
                if (!st.TextOf(s).IsWhiteSpace() || v.WhiteSpaceCollapse != WhiteSpaceCollapseKind.Collapse || !BlockSide(s, true, c) || !BlockSide(s, false, c))
                {
                    return WinNo();
                }

                continue;
            }

            if (kind != StyledNodeKind.Element)
            {
                return WinNo();
            }

            DisplayType d = v.Display;
            if (d.IsNone)
            {
                continue;
            }

            if (!PlainSubtree(s))
            {
                return WinNo();
            }

            if (group)
            {
                // Only a table row stands alone among the children of a row group; anything else is wrapped in an anonymous row by the full pass.
                if (d.Outside != OuterDisplay.TableInternal || d.Inside != InnerDisplay.TableRow || v.IsOutOfFlow || v.Control != Forms.ControlKind.None || v.WritingMode != WritingModeKind.HorizontalTb
                    || v.Position != PositionKind.Static)
                {
                    return WinNo();
                }

                continue;
            }

            if (d.Outside != OuterDisplay.Block || d.Inside is not (InnerDisplay.Flow or InnerDisplay.FlowRoot or InnerDisplay.Flex or InnerDisplay.Grid) || d.IsContents || d.IsRunIn
                || v.IsOutOfFlow || st.ReplacedOf(s) != ReplacedKind.None || v.Control != Forms.ControlKind.None || v.WritingMode != WritingModeKind.HorizontalTb
                || v.TextCombineUpright != TextCombineKind.None || !st.FirstLineOf(s).IsNone || !st.FirstLineBackgroundOf(s).IsNone)
            {
                return WinNo();
            }
        }

        // Commit. The dropped boxes leave the list now and are released once the layout has read them.
        ForgetStructural();
        _structContainer = c;
        if (_structAddedMark.Length < _count + 1)
        {
            _structAddedMark = new int[Math.Max(_count + 1, _structAddedMark.Length * 2) + 16];
            _structAddedStamp = 0;
        }

        if (++_structAddedStamp == int.MaxValue)
        {
            Array.Clear(_structAddedMark);
            _structAddedStamp = 1;
        }

        int createdStart = _createdCount;
        byte savedChildLayout = _childLayout[c];
        ushort savedFlags = _flags[c];
        for (int i = 0; i < _winNewCount; i++)
        {
            int sn = _winNew[i];
            _winNewOldBox[i] = sn < _nodeBox.Length ? _nodeBox[sn] : -1;
        }

        int edges = 0;
        for (int i = 0; i < _winGoneCount; i++)
        {
            int g = _winGone[i];
            _winGonePrev[i] = _prev[g];
            _winGoneNext[i] = _next[g];
            if (_prev[g] >= 0)
            {
                _winEdge[edges++] = _prev[g];
            }

            if (_next[g] >= 0)
            {
                _winEdge[edges++] = _next[g];
            }

            Unlink(g);
            _structGone[_structGoneCount++] = g;
            NoteDroppedMargins(g);
            int gn = _winGoneNode[i];
            if (_nodeBox[gn] == g)
            {
                _nodeBox[gn] = -1;
            }
        }

        for (int i = 0; i < _winNewCount; i++)
        {
            int s = _winNew[i];
            if (s < _nodeBox.Length && _nodeBox[s] >= 0 && _parent[_nodeBox[s]] < 0)
            {
                _nodeBox[s] = -1;
            }
        }

        _regenFailed = false;
        for (int i = 0; i < _winNewCount; i++)
        {
            int s = _winNew[i];
            var kind = (StyledNodeKind)st.KindOf(s);
            if (kind == StyledNodeKind.Text || st.Styles[st.StyleOf(s)].Display.IsNone)
            {
                continue;
            }

            // The first following sibling that has a box in this container: the new box goes before it. Siblings without a box are text of white space only,
            // nodes that are not displayed, and nodes that are still to be made.
            int before = -1;
            int hops = 0;
            for (int p = st.NextSiblingOf(s); p >= 0; p = st.NextSiblingOf(p))
            {
                if (++hops > 64)
                {
                    return WinUndo(c, createdStart, savedChildLayout, savedFlags);
                }

                int pb = _nodeBox[p];
                if (pb >= 0)
                {
                    if (_node[pb] != p || _parent[pb] != c)
                    {
                        return WinUndo(c, createdStart, savedChildLayout, savedFlags);
                    }

                    before = pb;
                    break;
                }

                if (_mark[p] == _markStamp)
                {
                    continue;
                }

                var pk = (StyledNodeKind)st.KindOf(p);
                if (pk == StyledNodeKind.Text ? !st.TextOf(p).IsWhiteSpace() || st.Styles[st.StyleOf(p)].WhiteSpaceCollapse != WhiteSpaceCollapseKind.Collapse
                    : !(pk == StyledNodeKind.Element && st.Styles[st.StyleOf(p)].Display.IsNone))
                {
                    return WinUndo(c, createdStart, savedChildLayout, savedFlags);
                }
            }

            _top = -1;
            _regenBox = -1;
            PushFrame(x, -1, c, -1);
            _placeParent = c;
            _placeBefore = before;
            Visit(s);
            _placeBefore = -2;
            _placeParent = -1;
            int guard = 0;
            while (_top >= 1)
            {
                if ((++guard & 255) == 0)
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

            _top = -1;
            if (_regenFailed)
            {
                return WinUndo(c, createdStart, savedChildLayout, savedFlags);
            }

            int nb = _nodeBox[s];
            if (nb >= 0)
            {
                if (_parent[nb] != c || !PlainBlockChildForNew(nb))
                {
                    return WinUndo(c, createdStart, savedChildLayout, savedFlags);
                }

                if (nb >= _structAddedMark.Length)
                {
                    // Boxes made in this pass stand beyond the count read before it.
                    Array.Resize(ref _structAddedMark, Math.Max(nb + 1, _structAddedMark.Length * 2));
                }

                _structAdded[_structAddedCount++] = nb;
                _structAddedMark[nb] = _structAddedStamp;
                _winEdge[edges++] = nb;
            }
        }

        // The boxes next to an edit take part in the flow as blocks of their own, or what stood between them would have wrapped or trimmed differently.
        if (_first[c] < 0)
        {
            return WinUndo(c, createdStart, savedChildLayout, savedFlags);
        }

        for (int i = 0; i < edges; i++)
        {
            int e = _winEdge[i];
            if (_parent[e] != c)
            {
                continue;
            }

            if (!PlainBlockChild(e) && !(_fresh[e] != 0 && PlainBlockChildForNew(e)))
            {
                return WinUndo(c, createdStart, savedChildLayout, savedFlags);
            }

            for (int nbr = _prev[e], step = 0; step < 2; nbr = _next[e], step++)
            {
                if (nbr >= 0 && !(PlainBlockChild(nbr) || (_fresh[nbr] != 0 && PlainBlockChildForNew(nbr))))
                {
                    return WinUndo(c, createdStart, savedChildLayout, savedFlags);
                }
            }
        }

        if (!SettleWindow(c, createdStart))
        {
            return WinUndo(c, createdStart, savedChildLayout, savedFlags);
        }

        NoteRegenerated(c);
        return true;
    }

    // A box made in this pass has no hazard computed yet; what Visit made is judged by its kind, level and flags, and its subtree's hazards afterwards.
    private bool PlainBlockChildForNew(int b)
    {
        const ushort Bad = (ushort)(BoxTraits.Anonymous | BoxTraits.Continuation | BoxTraits.OutOfFlow | BoxTraits.OutsideMarker | BoxTraits.CombinedText | BoxTraits.RubyOrphans);
        if (_winGroup)
        {
            return (BoxKind)_kind[b] == BoxKind.Container && (FormattingContext)_ctx[b] == FormattingContext.TableRow && _level[b] == (byte)BoxLevel.Block && (_flags[b] & Bad) == 0
                && _node[b] >= 0 && _nextPiece[b] < 0;
        }

        return (BoxKind)_kind[b] is BoxKind.Container or BoxKind.Replaced && _level[b] == (byte)BoxLevel.Block && (_flags[b] & Bad) == 0 && _node[b] >= 0 && _nextPiece[b] < 0;
    }

    // The new boxes are dirty and so are the container and its ancestors; the hazards of the new subtrees are computed, and any hazard in them sends the change to the
    // full regeneration (the container's hazard was zero, so nothing above it changes when they are).
    private bool SettleWindow(int c, int createdStart)
    {
        // What can refuse comes first: nothing is marked until the hazards of the new subtrees are known to allow it.
        for (int i = 0; i < _structAddedCount; i++)
        {
            int root = _structAdded[i];
            EnsureStack(_count + 1);
            int sp = 0, n = 0;
            _stack[sp++] = root;
            while (sp > 0)
            {
                int b = _stack[--sp];
                _order[n++] = b;
                for (int ch = _first[b]; ch >= 0; ch = _next[ch])
                {
                    _stack[sp++] = ch;
                }
            }

            for (int k = n - 1; k >= 0; k--)
            {
                int b = _order[k];
                _hazard[b] = SubtreeHazard(b);
            }

            if ((_winGroup ? _hazard[root] & ~HazardTable : _hazard[root]) != 0)
            {
                return false;
            }
        }

        // New rows can be the first under the container to use a block size, which no hazard says.
        UpdateBlockSizeUse(c);
        for (int i = createdStart; i < _createdCount; i++)
        {
            int b = _created[i];
            if (_fresh[b] == 1 && _dirty[b] == 0)
            {
                _dirty[b] = 1;
                if (_dirtyCount == _dirtyList.Length)
                {
                    Array.Resize(ref _dirtyList, _dirtyList.Length * 2);
                }

                _dirtyList[_dirtyCount++] = b;
                MarkOwnOnly(b);
            }
        }

        MarkOwnOnly(c, childrenOnly: true);
        MarkDirty(c);
        return true;
    }
}
