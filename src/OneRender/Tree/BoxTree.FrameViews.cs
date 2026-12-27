using OneRender.Style;

namespace OneRender.Tree;

// Layout reads each box's style through its flow frame (CSS Writing Modes 4 §7): a box in a vertical writing mode sees its physical
// sides and sizes renamed so the block, float and inline algorithms can stay written for lines that run left to right and blocks that
// stack top to bottom. The renamed rows replace the boxes' own rows for the length of one layout pass, so nothing else has to know.
public sealed partial class BoxTree
{
    private int[] _phys = [];
    private bool _viewsOn;
    private int _rootRow;
    private readonly Dictionary<long, int> _viewRows = new(16);
    private long _viewGeneration = -1;

    /// <summary>True while layout holds the frame views.</summary>
    internal bool ViewsOn => _viewsOn;

    /// <summary>Swaps in the frame view of every box whose style has a vertical writing mode, or sits under such a box. Returns false when no box needs one.</summary>
    internal bool EnterFrameViews()
    {
        if (_viewsOn)
        {
            return true;
        }

        StyleTable styles = Styled.Styles;
        if (_count == 0 || (!styles.HasVertical && !BodyChangesRootDirection(styles)))
        {
            return false;
        }

        if (_viewGeneration != styles.Generation)
        {
            _viewRows.Clear();
            _viewGeneration = styles.Generation;
        }

        if (_phys.Length < _count)
        {
            _phys = new int[Math.Max(_count, _phys.Length * 2)];
        }

        Array.Copy(_style, _phys, _count);
        // CSS Writing Modes 4 §8: the root element takes the writing mode and direction of its body child.
        _rootRow = _style[0];
        Box bodyBox = BodyBox();
        if (!bodyBox.IsNull)
        {
            ref readonly ComputedValues body = ref styles[new StyleId(_style[bodyBox.Index])];
            ComputedValues rv = styles[new StyleId(_style[0])];
            // Containment on the root or on the body keeps the body's mode and direction to itself (CSS Contain 2: size, layout, paint
            // and style containment each stop the propagation).
            if (((rv.Contain | body.Contain) & PropagationBlockers) == 0 && (rv.WritingMode != body.WritingMode || rv.Direction != body.Direction))
            {
                rv.WritingMode = body.WritingMode;
                rv.Direction = body.Direction;
                WritingModeKind inherited = styles[new StyleId(_style[0])].WritingMode;
                _phys[0] = styles.Derive(new StyleId(_style[0]), in rv).Index;
                int originalRoot = _style[0];
                for (int g = _first[0]; g >= 0; g = _next[g])
                {
                    bool wrapper = _node[g] < 0 && (BoxLevel)_level[g] == BoxLevel.Block;
                    if (wrapper && (_style[g] == originalRoot || styles[new StyleId(_style[g])].WritingMode == inherited))
                    {
                        // A block the root's content was wrapped in (around generated content next to the body, say) holds lines of the
                        // root's own, so it lays them out in the used mode and direction (CSS Writing Modes 4 §8).
                        if (_style[g] == originalRoot)
                        {
                            _phys[g] = _phys[0];
                        }
                        else
                        {
                            ComputedValues wv = styles[new StyleId(_style[g])];
                            wv.WritingMode = body.WritingMode;
                            wv.Direction = body.Direction;
                            _phys[g] = styles.Derive(new StyleId(_style[g]), in wv).Index;
                        }
                        for (int h = _first[g]; h >= 0; h = _next[h])
                        {
                            FollowBodyMode(styles, h, inherited, body.WritingMode);
                            SetRootTextMode(styles, h, inherited, body.WritingMode);
                        }
                    }
                    else
                    {
                        FollowBodyMode(styles, g, inherited, body.WritingMode);
                        SetRootTextMode(styles, g, inherited, body.WritingMode);
                    }
                }
            }
        }

        _style[0] = _phys[0];
        for (int b = 1; b < _count; b++)
        {
            // CSS Writing Modes 3 §7.1 / Tables 3: writing-mode and direction do not apply to rows, row groups, columns and column groups.
            if ((FormattingContext)_ctx[b] is FormattingContext.TableRow or FormattingContext.TableRowGroup or FormattingContext.TableHeaderGroup
                or FormattingContext.TableFooterGroup or FormattingContext.TableColumnGroup && _parent[b] >= 0)
            {
                ref readonly ComputedValues pv = ref styles[new StyleId(_phys[_parent[b]])];
                ComputedValues cv = styles[new StyleId(_phys[b])];
                if (cv.WritingMode != pv.WritingMode || cv.Direction != pv.Direction)
                {
                    cv.WritingMode = pv.WritingMode;
                    cv.Direction = pv.Direction;
                    _phys[b] = styles.Derive(new StyleId(_phys[b]), in cv).Index;
                }
            }
        }

        for (int b = 0; b < _count; b++)
        {
            FlowFrame own = styles[new StyleId(_phys[b])].OwnFrame;
            FlowFrame outer = OuterFrameOf(b);
            if (outer == FlowFrame.HorizontalTb && own == FlowFrame.HorizontalTb)
            {
                // The root's wrapper blocks may have taken the body's direction.
                _style[b] = _phys[b];
                continue;
            }

            _style[b] = ViewRow(styles, _phys[b], outer);
        }

        _viewsOn = true;
        return true;
    }

    // Text that is a child of the root itself sets its glyphs in the root's used writing mode (CSS Writing Modes 4 §8).
    private void SetRootTextMode(StyleTable styles, int t, WritingModeKind inherited, WritingModeKind used)
    {
        if ((BoxKind)_kind[t] == BoxKind.Text && styles[new StyleId(_style[t])].WritingMode == inherited)
        {
            ComputedValues tv = styles[new StyleId(_style[t])];
            tv.WritingMode = used;
            _phys[t] = styles.Derive(new StyleId(_style[t]), in tv).Index;
        }
    }

    // An inline box takes its writing mode from the block that holds it, so the root's generated inline boxes follow the body's mode.
    private void FollowBodyMode(StyleTable styles, int g, WritingModeKind inherited, WritingModeKind used)
    {
        if (_node[g] >= 0 && (BoxLevel)_level[g] == BoxLevel.Inline && (StyledNodeKind)Styled.KindOf(_node[g]) is StyledNodeKind.Before or StyledNodeKind.After
            && styles[new StyleId(_style[g])].WritingMode == inherited)
        {
            ComputedValues gv = styles[new StyleId(_style[g])];
            gv.WritingMode = used;
            _phys[g] = styles.Derive(new StyleId(_style[g]), in gv).Index;
            // The text inside the generated box sets its glyphs in the same mode, with the orientation the box declares.
            for (int t = _first[g]; t >= 0; t = _next[t])
            {
                if (styles[new StyleId(_style[t])].WritingMode == inherited)
                {
                    ComputedValues tv = styles[new StyleId(_style[t])];
                    tv.WritingMode = used;
                    _phys[t] = styles.Derive(new StyleId(_style[t]), in tv).Index;
                }
            }
        }
    }

    private const ContainParts PropagationBlockers = ContainParts.Size | ContainParts.Layout | ContainParts.Paint | ContainParts.Style;

    // CSS Writing Modes 4 §8: the root element takes the direction of its body child, which matters even with no vertical box.
    private bool BodyChangesRootDirection(StyleTable styles)
    {
        Box body = BodyBox();
        return !body.IsNull && ((styles[new StyleId(_style[0])].Contain | styles[new StyleId(_style[body.Index])].Contain) & PropagationBlockers) == 0
            && styles[new StyleId(_style[body.Index])].Direction != styles[new StyleId(_style[0])].Direction;
    }

    /// <summary>Puts every box's own style row back.</summary>
    internal void ExitFrameViews()
    {
        if (!_viewsOn)
        {
            return;
        }

        Array.Copy(_phys, _style, _count);
        _style[0] = _rootRow;
        _viewsOn = false;
    }

    /// <summary>Makes the box's style the view for its own content: the frame its writing mode lays content out in. Undone by <see cref="UseOuterView"/>.</summary>
    internal void UseInnerView(int box)
    {
        StyleTable styles = Styled.Styles;
        _style[box] = ViewRow(styles, _phys[box], styles[new StyleId(_phys[box])].OwnFrame);
    }

    /// <summary>Puts back the view the box's parent sees it through.</summary>
    internal void UseOuterView(int box)
    {
        StyleTable styles = Styled.Styles;
        _style[box] = ViewRow(styles, _phys[box], OuterFrameOf(box));
    }

    /// <summary>
    /// The frame a box's parent lays it out in. Lines of vertical-lr text have their over side to the right although blocks stack to
    /// the right (CSS Writing Modes 4 §7.5), so what sits in a line is laid out in the frame of vertical-rl lines.
    /// </summary>
    private FlowFrame OuterFrameOf(int box)
    {
        int p = _parent[box];
        if (p < 0)
        {
            return FlowFrame.HorizontalTb;
        }

        StyleTable styles = Styled.Styles;
        if (styles[new StyleId(_phys[box])].Position is PositionKind.Absolute or PositionKind.Fixed)
        {
            // A positioned box is laid out against its containing block, whatever lies between (CSS Writing Modes 4 §7.3.2): the
            // initial containing block, which takes the root's writing mode (§8.1), when no ancestor is positioned.
            int cb = p;
            bool fixedBox = styles[new StyleId(_phys[box])].Position == PositionKind.Fixed;
            while (cb > 0 && !FormsContainingBlock(in styles[new StyleId(_phys[cb])], fixedBox))
            {
                cb = _parent[cb];
            }

            // What lies between the box and its containing block is laid out in frames of its own when one of those boxes is a flow root: its
            // content (this box included) is in the page's axes once that root is turned, so the box is placed in them.
            for (int a = p; a > 0 && a != cb; a = _parent[a])
            {
                if (_parent[a] >= 0 && (BoxKind)_kind[a] == BoxKind.Container && styles[new StyleId(_phys[a])].OwnFrame != styles[new StyleId(_phys[_parent[a]])].OwnFrame)
                {
                    return FlowFrame.HorizontalTb;
                }
            }

            p = cb <= 0 ? 0 : cb;
        }

        FlowFrame outer = styles[new StyleId(_phys[p])].OwnFrame;
        if (styles[new StyleId(_phys[box])].Position is not (PositionKind.Absolute or PositionKind.Fixed) && SubgridLevelFrame(p, styles, out FlowFrame levelFrame))
        {
            // Grid 2 §9.1: the items of a subgrid in an orthogonal writing mode are placed in the tracks of the grid that owns them, whose
            // axes they share, so they are laid out in that grid's frame, as the items of the grid itself are.
            return levelFrame;
        }

        if (outer == FlowFrame.VerticalLr && ((BoxKind)_kind[box] != BoxKind.Container || (BoxLevel)_level[box] == BoxLevel.Inline))
        {
            return FlowFrame.VerticalRl;
        }

        return outer;
    }

    private const int MaxSubgridChain = 32;

    // A grid container that is an in-flow item of a grid container (not a grid lanes one) and takes tracks from it: `subgrid` in either axis,
    // and no layout or paint containment, which would make it an independent formatting context (Grid 2 §9).
    private bool IsSubgridItem(int x, StyleTable styles)
    {
        if (x <= 0 || (BoxKind)_kind[x] != BoxKind.Container || (FormattingContext)_ctx[x] != FormattingContext.Grid)
        {
            return false;
        }

        ref readonly ComputedValues v = ref styles[new StyleId(_phys[x])];
        if (!(v.GridTemplateColumns.IsSubgrid || v.GridTemplateRows.IsSubgrid) || v.HasLayoutOrPaintContainment || v.IsQueryContainer || v.Position is PositionKind.Absolute or PositionKind.Fixed)
        {
            return false;
        }

        int g = _parent[x];
        return g > 0 && (BoxKind)_kind[g] == BoxKind.Container && (FormattingContext)_ctx[g] == FormattingContext.Grid && !styles[new StyleId(_phys[g])].IsGridLanes;
    }

    /// <summary>
    /// For a subgrid <paramref name="p"/> whose writing mode is orthogonal to the grid that owns its tracks: that grid's frame, the one the
    /// subgrid's items are laid out in (Grid 2 §9.1). False for anything else, so the items keep their parent's frame.
    /// </summary>
    private bool SubgridLevelFrame(int p, StyleTable styles, out FlowFrame frame)
    {
        frame = FlowFrame.HorizontalTb;
        if (!IsSubgridItem(p, styles))
        {
            return false;
        }

        int cur = p;
        for (int guard = 0; guard < MaxSubgridChain; guard++)
        {
            int g = _parent[cur];
            if (!IsSubgridItem(g, styles))
            {
                FlowFrame root = styles[new StyleId(_phys[g])].OwnFrame;
                FlowFrame own = styles[new StyleId(_phys[p])].OwnFrame;
                if ((root == FlowFrame.HorizontalTb) == (own == FlowFrame.HorizontalTb))
                {
                    return false;
                }

                frame = root;
                return true;
            }

            cur = g;
        }

        return false;
    }

    /// <summary>True for an orthogonal subgrid, whose items are laid out in the frame of the grid that owns their tracks rather than its own.</summary>
    internal bool HoldsItemsInOwnerFrame(int box) => _viewsOn && SubgridLevelFrame(box, Styled.Styles, out _);

    /// <summary>The style row of the box's own (physical) style, also while the views are on.</summary>
    internal StyleId PhysicalStyleOf(int box) => _viewsOn ? new StyleId(_phys[box]) : new StyleId(_style[box]);

    /// <summary>True for a box whose writing mode lays its content out in another frame than its parent's: the root of an orthogonal or opposed flow.</summary>
    internal bool IsFlowRootBox(int box)
    {
        if (!_viewsOn)
        {
            return false;
        }

        return (BoxKind)_kind[box] == BoxKind.Container && Styled.Styles[new StyleId(_phys[box])].OwnFrame != OuterFrameOf(box);
    }

    // CSS Position 3 §3: a positioned box, and any box with a transform or a filter, is the containing block of absolutely positioned descendants.
    // A fixed box is contained only by what transforms or filters, not by a positioned ancestor (CSS Position 3 section 2.1).
    internal static bool FormsContainingBlock(in ComputedValues v, bool fixedBox) =>
        fixedBox ? v.CreatesTransformContext || v.CreatesFilterContainingBlock : FormsAbsoluteContainingBlock(in v);

    internal static bool FormsAbsoluteContainingBlock(in ComputedValues v) =>
        v.Position != PositionKind.Static || v.WillChangePosition || v.CreatesTransformContext || v.CreatesFilterContainingBlock;

    private int ViewRow(StyleTable styles, int physRow, FlowFrame frame)
    {
        var id = new StyleId(physRow);
        if (frame == FlowFrame.HorizontalTb && styles[id].Frame == FlowFrame.HorizontalTb)
        {
            return physRow;
        }

        bool cacheable = !styles.IsPrivateRow(id);
        long key = ((long)physRow << 3) | (long)frame;
        if (cacheable && _viewRows.TryGetValue(key, out int row))
        {
            return row;
        }

        ComputedValues view = ComputedValues.ToFrame(in styles[id], frame);
        StyleId made = styles.Derive(id, in view);
        if (cacheable)
        {
            _viewRows[key] = made.Index;
        }

        return made.Index;
    }
}
