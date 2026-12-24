using OneRender.Style;
using OneRender.Tree;

namespace OneRender.Layout;

public sealed partial class BlockLayoutEngine
{
    // ---------------------------------------------------------------------------------------------------------------------
    // A contained layout that changes the outer size of its box.
    //
    // The box (an editor that gained a line, a field that grew with its text, a box whose width is animated) is laid out on its own at the width its
    // containing block gives it, as a block in a plain block flow gets it. Where it came out another size, the boxes around it are not laid out again:
    //   - the siblings after it, and theirs below them, move by the change of its height (their positions are relative to their parent, so only the
    //     siblings themselves are written);
    //   - each ancestor takes the height (when it is auto), scrollable overflow and baseline its children now give it, and the same is done one level up
    //     while anything about it changed.
    // Every figure an ancestor takes is checked against the same rule applied to the layout before: where the rule does not give the figure the old
    // layout has, something else decides it (padding at the end of a scroll container, a floor of the client size) and the layout is done as a whole.
    // ---------------------------------------------------------------------------------------------------------------------

    /// <summary>Whether a contained box may come out another size, with the boxes around it moved and sized without being laid out again. Off only to compare timings and results in tests.</summary>
    internal static bool ShiftedLayoutEnabled { get => !t_shiftedLayoutEnabledOff; set => t_shiftedLayoutEnabledOff = !value; }

    [System.ThreadStatic]
    private static bool t_shiftedLayoutEnabledOff;

    /// <summary>
    /// Whether the anonymous block that wraps a run of inline content between blocks is laid out alone when only its text changed (a label renamed
    /// in a page of 100,000 rows: 0.2 ms of layout, not 100). On; tests turn it off to compare with a layout of the whole page.
    /// </summary>
    internal static bool AnonymousBlockLayoutEnabled { get => !t_anonymousBlockLayoutEnabledOff; set => t_anonymousBlockLayoutEnabledOff = !value; }

    [System.ThreadStatic]
    private static bool t_anonymousBlockLayoutEnabledOff;

    private struct ShiftLevel
    {
        public int Frag;
        public int Child;
        public double Dy;
        public double NewH;
        public Rect NewOv;
        public double NewBase;
    }

    private ShiftLevel[] _levels = new ShiftLevel[16];

    private bool ShiftRefuse(string why)
    {
        // The text is a constant: a refusal costs no allocation. The numbers that tell which condition it was are kept apart (ContainedRefusalDetail).
        ContainedRefusal = why;
        return false;
    }

    private static bool HoldsAllChangesShifted(BoxTree boxes, int ancestor)
    {
        for (int i = 0; i < boxes.OwnDirtyCount; i++)
        {
            int o = boxes.OwnDirtyAt(i);
            bool inside = o == ancestor && (boxes.OwnDirtyIsChildrenOnly(i) || boxes.OwnDirtyKeepsFlow(i));
            for (int x = boxes.ParentOf(o); x >= 0 && !inside; x = boxes.ParentOf(x))
            {
                if (x == ancestor)
                {
                    inside = true;
                }
            }

            if (!inside && !LeftTheTree(boxes, o))
            {
                return false;
            }
        }

        return true;
    }

    // A box that was marked and has since left the tree (the paragraph an edit merged into the one before it) has nothing to lay out; the box that lost it is
    // marked on its own.
    private static bool LeftTheTree(BoxTree boxes, int box)
    {
        int top = box;
        for (int guard = 0; boxes.ParentOf(top) >= 0 && guard < 100000; guard++)
        {
            top = boxes.ParentOf(top);
        }

        return top != 0;
    }

    // A block in a plain block flow whose own layout does not depend on anything outside it but the width of its containing block.
    private int _flowWhy;
    private int _chainWhyBox, _chainWhyCondition;

    /// <summary>The numbers that say which condition made the last attempt to lay out a block of another size give up (a diagnostic for tests and tooling).</summary>
    internal string ContainedRefusalDetail => "block condition " + _flowWhy + ", chain box " + _chainWhyBox + " condition " + _chainWhyCondition + "; " + AccountDetail;

    private bool FlowNo(int n)
    {
        if (_flowWhy == 0)
        {
            _flowWhy = n;
        }

        return false;
    }

    // Only text and the children of inline boxes changed: no box has another style or size of its own, so the anonymous block holds the same lines made of other text.
    private static bool OnlyInlineBoxesChanged(BoxTree boxes)
    {
        for (int i = 0; i < boxes.OwnDirtyCount; i++)
        {
            BoxKind kind = boxes.Make(boxes.OwnDirtyAt(i)).Kind;
            if (kind != BoxKind.Text && !(kind == BoxKind.Inline && boxes.OwnDirtyIsChildrenOnly(i)))
            {
                return false;
            }
        }

        return true;
    }

    // An inline-block, a form control, a float or a positioned box among the inline content paints items of its own, in the middle of the block's: the painter
    // cannot swap the block's items for new ones around it, so it would paint the whole page. The page is laid out whole instead, which it patches in place.
    private static bool HoldsBoxWithContext(BoxTree boxes, int box)
    {
        int ch = boxes.FirstChildOf(box);
        while (ch >= 0)
        {
            if (boxes.Make(ch).Kind == BoxKind.Container)
            {
                return true;
            }

            int next = boxes.FirstChildOf(ch);
            while (next < 0)
            {
                next = boxes.NextSiblingOf(ch);
                if (next >= 0)
                {
                    break;
                }

                ch = boxes.ParentOf(ch);
                if (ch < 0 || ch == box)
                {
                    return false;
                }
            }

            ch = next;
        }

        return false;
    }

    private bool IsFlowBoundary(BoxTree boxes, Box c)
    {
        if (c.Kind != BoxKind.Container || c.Context is not (FormattingContext.Block or FormattingContext.FlowRoot) || c.Level != BoxLevel.Block || !BoxTree.SelfContained(boxes.HazardOf(c.Index))
            || (c.Flags & (BoxTraits.Continuation | BoxTraits.ListItem | BoxTraits.OutOfFlow | BoxTraits.UnsplitBlockInInline | BoxTraits.CombinedText | BoxTraits.OutsideMarker)) != 0
            || ((c.Flags & BoxTraits.Anonymous) != 0 && (c.ChildLayout != ChildLayout.Inline || !AnonymousBlockLayoutEnabled || !OnlyInlineBoxesChanged(boxes) || HoldsBoxWithContext(boxes, c.Index)))
            || !c.NextPiece.IsNull || c.Index == _vpSource)
        {
            return FlowNo(1);
        }

        ref readonly ComputedValues v = ref c.Values;
        if (v.OwnFrame != FlowFrame.HorizontalTb || v.Frame != v.OwnFrame || v.IsMulticol || IsLineClamp(c, in v) || v.Direction != DirectionKind.Ltr)
        {
            return FlowNo(21);
        }

        if (v.Ext.TextBoxTrim != 0 || MarginTrimApplies(c, in v) || v.ContentVisibility != ContentVisibilityKind.Visible || v.AnchorData is not null)
        {
            return FlowNo(22);
        }

        if (v.Position is PositionKind.Absolute or PositionKind.Fixed or PositionKind.Sticky || v.Floating != FloatKind.None || v.Display.IsListItem)
        {
            return FlowNo(23);
        }

        if (v.Contain != ContainParts.None || v.Ext.BlockStepSize > 0 || (v.AlignContent != AlignKind.Normal && !IsTextControl(in v)) || v.AspectRatio > 0)
        {
            return FlowNo(v.Contain != ContainParts.None ? 24 : v.Ext.BlockStepSize > 0 ? 25 : v.AlignContent != AlignKind.Normal ? 26 : 27);
        }

        if (v.PaddingTop.Kind is not LengthKind.Px || v.PaddingRight.Kind is not LengthKind.Px || v.PaddingBottom.Kind is not LengthKind.Px || v.PaddingLeft.Kind is not LengthKind.Px
            || !PlainLength(v.MinWidth) || !PlainLength(v.MaxWidth) || !PlainLength(v.MinHeight) || !PlainLength(v.MaxHeight)
            || v.Height.Kind is not (LengthKind.Auto or LengthKind.Px))
        {
            return FlowNo(3);
        }

        if (v.MarginTop.Kind is not LengthKind.Px || v.MarginBottom.Kind is not LengthKind.Px || v.MarginTop.Value < 0 || v.MarginBottom.Value < 0)
        {
            return FlowNo(4);
        }

        Box parent = c.Parent;
        if (parent.IsNull || parent.Kind != BoxKind.Container || parent.Context is not (FormattingContext.Block or FormattingContext.FlowRoot))
        {
            return FlowNo(5);
        }

        // A block that is not a formatting context root has its children's margins collapse with its own; laid out alone it could not say how. With only inline
        // content, as a text control, or with block children that have no vertical margins down to the last block, there is nothing that collapses.
        if (!IsTextControl(in v) && !EstablishesBfc(c, in v, false))
        {
            int budget = 2000;
            if (!BlockMarginsZero(boxes, c.Index, ref budget))
            {
                // A long list of blocks goes over the budget above, and nonzero margins between its rows are no obstacle: the box can still say how its
                // children's margins meet its own when no margin reaches its top or bottom edge.
                int edge = 256;
                if (EdgeMarginKind(boxes, c.Index, true, ref edge) == EdgeKind.Fail || EdgeMarginKind(boxes, c.Index, false, ref edge) == EdgeKind.Fail)
                {
                    return FlowNo(6);
                }
            }
        }

        return true;
    }

    private static bool OldMarginAtEdge(BoxTree boxes, FragmentTree old, int fragment, bool top)
    {
        for (int depth = 0; depth < 256; depth++)
        {
            ref readonly ComputedValues v = ref boxes.Make(old.BoxOf(fragment)).Values;
            if (top ? v.PaddingTop.Value != 0 || v.BorderTopWidth != 0 : v.PaddingBottom.Value != 0 || v.BorderBottomWidth != 0)
            {
                return false;
            }

            int child = top ? old.FirstChildOf(fragment) : old.LastChildOf(fragment);
            if (child < 0 || (FragmentKind)old.KindOf(child) != FragmentKind.Box)
            {
                return false;
            }

            Box box = boxes.Make(old.BoxOf(child));
            ref readonly ComputedValues cv = ref box.Values;
            if (box.Level != BoxLevel.Block)
            {
                return false;
            }

            if (cv.MarginTop.Kind != LengthKind.Px || cv.MarginTop.Value != 0 || cv.MarginBottom.Kind != LengthKind.Px || cv.MarginBottom.Value != 0)
            {
                return true;
            }

            fragment = child;
        }

        return true;
    }

    private enum EdgeKind : byte
    {
        // A margin at the edge may collapse with the box's own, or what lies there is not known.
        Fail,

        // Something with height ends the scan at this edge, and no margin on the way reaches the box's edge.
        Stop,

        // Nothing in the box has height: its margins are zero and the scan goes on to the box's next sibling.
        Pass,
    }

    // What lies at the top (or bottom) edge of a block that is not a formatting context root, and could have its margin collapse with the block's own:
    // the first (last) in-flow block child, and through it the first of its own, while the boxes on the way have no margin and no height
    // (CSS2 section 8.3.1). Padding or a border at the edge keeps every margin inside.
    private EdgeKind EdgeMarginKind(BoxTree boxes, int box, bool top, ref int budget)
    {
        Box bx = boxes.Make(box);
        ref readonly ComputedValues bv = ref bx.Values;
        if (top ? bv.PaddingTop.Value != 0 || bv.BorderTopWidth != 0 : bv.PaddingBottom.Value != 0 || bv.BorderBottomWidth != 0)
        {
            return EdgeKind.Stop;
        }

        if (boxes.FirstChildOf(box) < 0)
        {
            return EdgeKind.Pass;
        }

        if (boxes.ChildLayoutOf(box) == (byte)ChildLayout.Inline)
        {
            // Lines have height when there is text; anything else (an empty inline box) may have none.
            for (int ch = boxes.FirstChildOf(box); ch >= 0; ch = boxes.NextSiblingOf(ch))
            {
                if (boxes.Make(ch).Kind == BoxKind.Text)
                {
                    return EdgeKind.Stop;
                }
            }

            return EdgeKind.Fail;
        }

        for (int ch = top ? boxes.FirstChildOf(box) : boxes.LastChildOf(box); ch >= 0; ch = top ? boxes.NextSiblingOf(ch) : boxes.PreviousSiblingOf(ch))
        {
            if (--budget < 0)
            {
                return EdgeKind.Fail;
            }

            Box cb = boxes.Make(ch);
            if ((cb.Flags & BoxTraits.OutOfFlow) != 0)
            {
                continue;
            }

            if (cb.Level != BoxLevel.Block || cb.Kind is not (BoxKind.Container or BoxKind.Replaced))
            {
                return EdgeKind.Fail;
            }

            ref readonly ComputedValues cv = ref cb.Values;
            if (cv.MarginTop.Kind != LengthKind.Px || cv.MarginTop.Value != 0 || cv.MarginBottom.Kind != LengthKind.Px || cv.MarginBottom.Value != 0)
            {
                return EdgeKind.Fail;
            }

            if (cb.Kind == BoxKind.Replaced || cb.Context != FormattingContext.Block || EstablishesBfc(cb, in cv, false))
            {
                return EdgeKind.Stop;
            }

            // A minimum height does not stop them: a block whose content is taller than it lets its last child's margin through, as layout does.
            if (cv.Height.Kind != LengthKind.Auto)
            {
                return EdgeKind.Stop;
            }

            EdgeKind inner = EdgeMarginKind(boxes, ch, top, ref budget);
            if (inner != EdgeKind.Pass)
            {
                return inner;
            }
        }

        return EdgeKind.Pass;
    }

    // Every in-flow block-level box below this one that is not a formatting context root has no vertical margin (so none collapses through the box).
    // Where BlockMarginsZero goes on after each block it has stepped into.
    private int[] _marginWalk = new int[16];

    private bool BlockMarginsZero(BoxTree boxes, int box, ref int budget)
    {
        // A stack of its own: the chain of blocks can be as deep as the document.
        int depth = 0, ch = boxes.FirstChildOf(box);
        while (true)
        {
            if (ch < 0)
            {
                if (depth == 0)
                {
                    return true;
                }

                ch = _marginWalk[--depth];
                continue;
            }

            if (--budget < 0)
            {
                return false;
            }

            Box cb = boxes.Make(ch);
            if ((cb.Flags & BoxTraits.OutOfFlow) == 0 && cb.Level == BoxLevel.Block && cb.Kind is BoxKind.Container or BoxKind.Replaced)
            {
                ref readonly ComputedValues cv = ref cb.Values;
                if (cv.MarginTop.Kind != LengthKind.Px || cv.MarginTop.Value != 0 || cv.MarginBottom.Kind != LengthKind.Px || cv.MarginBottom.Value != 0)
                {
                    return false;
                }

                if (cb.Kind == BoxKind.Container && cb.Context == FormattingContext.Block && !EstablishesBfc(cb, in cv, false))
                {
                    if (depth == _marginWalk.Length)
                    {
                        Array.Resize(ref _marginWalk, depth * 2);
                    }

                    _marginWalk[depth++] = boxes.NextSiblingOf(ch);
                    ch = boxes.FirstChildOf(ch);
                    continue;
                }
            }

            ch = boxes.NextSiblingOf(ch);
        }
    }

    // An ancestor whose height, overflow and baseline follow its children in a way this layout can reproduce.
    private static bool ShiftAncestorOk(Box a, out int why)
    {
        why = 0;
        if (a.Kind != BoxKind.Container || a.Context is not (FormattingContext.Block or FormattingContext.FlowRoot) || (a.Level != BoxLevel.Block && a.Index != 0)
            || (a.Flags & (BoxTraits.ListItem | BoxTraits.OutOfFlow | BoxTraits.Continuation | BoxTraits.UnsplitBlockInInline | BoxTraits.OutsideMarker)) != 0 || !a.NextPiece.IsNull)
        {
            why = 1;
            return false;
        }

        ref readonly ComputedValues v = ref a.Values;
        if (v.OwnFrame != FlowFrame.HorizontalTb || v.Frame != v.OwnFrame || v.IsMulticol || IsLineClamp(a, in v) || v.Direction != DirectionKind.Ltr
            || v.Ext.TextBoxTrim != 0 || MarginTrimApplies(a, in v) || v.ContentVisibility != ContentVisibilityKind.Visible || v.AnchorData is not null
            || v.Position is PositionKind.Absolute or PositionKind.Fixed or PositionKind.Sticky || v.Floating != FloatKind.None || v.Display.IsListItem
            || v.Contain != ContainParts.None || v.Ext.BlockStepSize > 0 || v.AlignContent != AlignKind.Normal || v.AspectRatio > 0 || v.IsQueryContainer)
        {
            why = 2;
            return false;
        }

        if (v.Width.Kind is not (LengthKind.Auto or LengthKind.Px or LengthKind.Percent) || v.Height.Kind is not (LengthKind.Auto or LengthKind.Px))
        {
            why = 3;
            return false;
        }

        // A minimum height is allowed: the figures of a box above refuse it where it would decide the height (see ShiftedFigures).
        if (v.Height.Kind == LengthKind.Auto
            && (v.MinHeight.Kind is not (LengthKind.Auto or LengthKind.Px or LengthKind.Percent) || v.MaxHeight.Kind is not (LengthKind.None or LengthKind.Auto)))
        {
            why = 4;
            return false;
        }

        return true;
    }

    // The block's fragment and the boxes above it: one fragment each, in a plain block flow, with nothing out of flow beside the chain.
    private static bool ShiftChain(BoxTree boxes, FragmentTree output, Box b, out int dst, out int depth, out string? why, out int chainBox, out int chainCondition)
    {
        why = null;
        chainBox = chainCondition = 0;
        depth = 0;
        dst = output.FirstFragmentOfBox(b.Index);
        if (dst < 0 || output.NextOfBoxOf(dst) >= 0 || (FragmentKind)output.KindOf(dst) != FragmentKind.Box || output.BoxOf(dst) != b.Index || output.ParentOf(dst) < 0)
        {
            why = "outer size: the block has no single fragment";
            return false;
        }

        for (int c = dst; ; )
        {
            int p = output.ParentOf(c);
            if (p < 0)
            {
                break;
            }

            int pbi = output.BoxOf(p);
            if ((FragmentKind)output.KindOf(p) != FragmentKind.Box || pbi < 0 || output.NextOfBoxOf(p) >= 0 || output.FirstFragmentOfBox(pbi) != p || boxes.ParentOf(output.BoxOf(c)) != pbi)
            {
                why = "outer size: a box above the block has no single fragment or is not its parent";
                return false;
            }

            if (!ShiftAncestorOk(boxes.Make(pbi), out int awhy))
            {
                why = "outer size: a box above the block is not in a plain block flow";
                chainBox = pbi;
                chainCondition = awhy;
                return false;
            }

            depth++;
            c = p;
        }

        for (int c = dst; ; )
        {
            int p = output.ParentOf(c);
            if (p < 0)
            {
                break;
            }

            int pbi = output.BoxOf(p);
            int cb = output.BoxOf(c);
            for (int s = boxes.FirstChildOf(pbi); s >= 0; s = boxes.NextSiblingOf(s))
            {
                if (s != cb && !BoxTree.SelfContained(boxes.HazardOf(s)))
                {
                    why = "outer size: something out of flow beside the chain";
                    return false;
                }
            }

            c = p;
        }

        return true;
    }

    // True when the box of fragment f and each box above it hold no scrollable overflow beyond their border box.
    private static bool OverflowIsBox(FragmentTree t, int f)
    {
        for (int c = f; c >= 0; c = t.ParentOf(c))
        {
            Rect r = t.BorderBoxOf(c), o = t.OverflowOf(c);
            if (o.X != 0 || o.Y != 0 || o.Width != r.Width || o.Height != r.Height)
            {
                return false;
            }
        }

        return true;
    }

    private bool TryLayoutShifted(BoxTree boxes, in LayoutInput input, FragmentTree output, int below = -1)
    {
        if (!ShiftedLayoutEnabled)
        {
            return false;
        }

        _viewportHeightForShift = input.AvailableHeight;

        // The lowest block that holds every change, can be laid out alone and sits in a chain of plain blocks.
        Box b = default;
        _flowWhy = 0;
        _chainWhyBox = _chainWhyCondition = 0;
        int dst = -1, depth = 0;
        string? chainWhy = null;
        int d0i = 0;
        while (d0i < boxes.OwnDirtyCount && LeftTheTree(boxes, boxes.OwnDirtyAt(d0i)))
        {
            d0i++;
        }

        if (d0i == boxes.OwnDirtyCount)
        {
            return ShiftRefuse("outer size: every box that changed has left the tree");
        }

        // A block that left the tree (an anonymous block the edit dissolved, a paragraph it merged) leaves its fragments and the heights that came from them
        // in the old layout: the blocks above it were sized with them, and the block laid out alone does not say what they now amount to.
        for (int i = 0; i < boxes.OwnDirtyCount; i++)
        {
            int gone = boxes.OwnDirtyAt(i);
            if (LeftTheTree(boxes, gone))
            {
                return ShiftRefuse("outer size: a block left the tree");
            }
        }

        int d0 = boxes.OwnDirtyAt(d0i);
        bool selfOk = boxes.OwnDirtyIsChildrenOnly(d0i) || boxes.OwnDirtyKeepsFlow(d0i);
        int climbed = 0;
        for (int p = selfOk ? d0 : boxes.ParentOf(d0); p > 0 && p != below && climbed < 12; p = boxes.ParentOf(p), climbed++)
        {
            if (!HoldsAllChangesShifted(boxes, p))
            {
                continue;
            }

            Box candidate = boxes.Make(p);
            if (!IsFlowBoundary(boxes, candidate))
            {
                continue;
            }

            if (ShiftChain(boxes, output, candidate, out dst, out depth, out chainWhy, out int cwBox, out int cwCond))
            {
                b = candidate;
                break;
            }

            _chainWhyBox = cwBox;
            _chainWhyCondition = cwCond;
        }

        if (b.IsNull)
        {
            return below >= 0 ? false : ShiftRefuse(chainWhy ?? "outer size: no block holds the change");
        }

        if (!SubtreeAllowsContainment(boxes, b))
        {
            return ShiftRefuse("outer size: anchors or paragraph records below the block");
        }

        if (IsMostOfThePage(boxes, b.Index))
        {
            return ShiftRefuse(MostOfThePage);
        }

        // The allowed edit: a block of plain flow (no float, positioned or out-of-flow box, column or table inside it) whose box, and every box above it up to the
        // root, has no scrollable overflow beyond its own border box. Then the figures of the boxes above follow from the block's size alone (a height that
        // moves what lies below it), and nothing that sticks out can be what a figure was made from. Anything else is laid out whole.
        if (!BoxTree.SelfContained(boxes.HazardOf(b.Index)) || !OverflowIsBox(output, dst))
        {
            return ShiftRefuse("outer size: something sticks out of the block or the boxes above it, or floats or is positioned inside");
        }

        // What the box measured before; the layout below gives the new figures.
        Rect oldBox = output.BorderBoxOf(dst);
        Rect oldOv = output.OverflowOf(dst);
        double oldBase = output.BaselineOf(dst);
        int parentFrag = output.ParentOf(dst);
        int parentBox = output.BoxOf(parentFrag);
        ref readonly ComputedValues bv = ref b.Values;

        // The width of the containing block: the parent's content box, less the scroll bar it has itself.
        Insets pBorder = output.BorderOf(parentFrag), pPad = output.PaddingOf(parentFrag);
        double cbw = output.WidthOf(parentFrag) - pBorder.Left - pBorder.Right - pPad.Left - pPad.Right;
        ref readonly ComputedValues ppv = ref boxes.Make(parentBox).Values;
        if (ppv.IsScrollContainer && parentBox != _vpSource)
        {
            if (ppv.ScrollbarGutter != ScrollbarGutterKind.Auto)
            {
                return ShiftRefuse("outer size: the parent reserves a scroll bar gutter");
            }

            if ((boxes.BarsOf(parentBox) & ScrollbarBits.Vertical) != 0)
            {
                cbw -= ScrollbarBits.Width(in ppv);
            }
        }

        FragmentTree mini = BeginMiniRun(boxes, in input, 0);
        Insets margins;
        bool ok;
        try
        {
            _absForce = false;
            Fragment r = RunIndependent(b, default, cbw, double.NaN, out margins);
            ResolveAbsolutesFrom(0, 0, includeIcb: false);
            ok = !r.IsNull && mini.Count > 0 && _sbTouchedCount == 0 && _absCount == 0;
        }
        finally
        {
            _absForce = false;
            _out = output;
        }

        if (!ok)
        {
            RevertBars(boxes);
            return ShiftRefuse("outer size: the block did not lay out alone");
        }

        Rect newBox = mini.BorderBoxOf(0);
        Rect newOv = mini.OverflowOf(0);
        if (newOv.X != 0 || newOv.Y != 0 || newOv.Width != newBox.Width || newOv.Height != newBox.Height)
        {
            RevertBars(boxes);
            return ShiftRefuse("outer size: the block's own overflow reaches beyond its box");
        }
        double newBase = mini.BaselineOf(0);
        double oldMl = oldBox.X - pBorder.Left - pPad.Left;
        if (Math.Abs(margins.Left - oldMl) > 1e-9 || !mini.SameEdgesAs(0, output, dst) || (FragmentKind)mini.KindOf(0) != FragmentKind.Box)
        {
            RevertBars(boxes);
            return ShiftRefuse("outer size: the block would sit elsewhere or have other edges");
        }

        // A child's margin that reached the edge of the old content escaped the block (CSS2 section 8.3.1). When the child is gone, only the
        // old layout still says so.
        if (!IsTextControl(in b.Values) && !EstablishesBfc(b, in b.Values, false)
            && (OldMarginAtEdge(boxes, output, dst, top: true) || OldMarginAtEdge(boxes, output, dst, top: false)))
        {
            RevertBars(boxes);
            return ShiftRefuse("outer size: a margin reached an edge of the old content");
        }

        if (CollapseChangesTransformedContribution(boxes, output, mini, dst))
        {
            RevertBars(boxes);
            return ShiftRefuse("outer size: a transformed block gains or loses all its content");
        }

        double dh = newBox.Height - oldBox.Height;
        if (dh != 0 && !(oldBox.Height > 0 && newBox.Height > 0))
        {
            RevertBars(boxes);
            return ShiftRefuse("outer size: the block's margins may collapse through it");
        }

        // Something that reaches below the block's own box (a float that sticks out of it) can be what the height of a box above is made of, a box that
        // contains its floats. The figures above are worked out from the block's size, so when that reach changes they cannot say what it amounts to.
        if (oldOv.Bottom != newOv.Bottom && (oldOv.Bottom > oldBox.Height || newOv.Bottom > newBox.Height))
        {
            RevertBars(boxes);
            return ShiftRefuse("outer size: what reaches below the block changed");
        }

        bool reshaped = !output.CanSplice(mini, dst);
        if (ChildMarginsMayEscape(boxes, output, dst, b) || EdgeMarginsChanged(boxes, output, dst, mini, b) || reshaped && !(ReshapedSpliceEnabled && output.CanSpliceReshaped(mini, dst)))
        {
            RevertBars(boxes);
            return ShiftRefuse("outer size: the fragments cannot be written over the old ones");
        }

        // Phase one: what every box above takes, from the layout as it is. Nothing is written yet.
        if (_levels.Length < depth)
        {
            _levels = new ShiftLevel[Math.Max(depth, _levels.Length * 2)];
        }

        int levels = 0;
        Rect cOldRect = oldBox, cNewRect = new Rect(oldBox.X, oldBox.Y, newBox.Width, newBox.Height);
        Rect cOldOv = oldOv, cNewOv = newOv;
        double cOldBase = oldBase, cNewBase = newBase;
        bool changed = !cNewRect.Equals(cOldRect) || !cNewOv.Equals(cOldOv) || BitsDiffer(cNewBase, cOldBase);
        int chainChild = dst;
        string? why = null;
        while (changed)
        {
            int p = output.ParentOf(chainChild);
            if (p < 0)
            {
                break;
            }

            ref readonly ComputedValues pv = ref boxes.Make(output.BoxOf(p)).Values;
            double dy = cNewRect.Height - cOldRect.Height;
            double pw = output.WidthOf(p), pOldH = output.HeightOf(p);
            double pNewH = dy != 0 && pv.Height.Kind == LengthKind.Auto ? pOldH + dy : pOldH;
            Rect pOldOv = output.OverflowOf(p);
            double pOldBase = output.BaselineOf(p);
            if (!ShiftedFigures(boxes, output, p, chainChild, in cOldRect, in cNewRect, in cOldOv, in cNewOv, cOldBase, cNewBase, dy, pw, pOldH, pNewH, in pv, boxes.BarsOf(output.BoxOf(p)),
                out Rect pNewOv, out double pNewBase, out why))
            {
                RevertBars(boxes);
                return ShiftRefuse(why!);
            }

            ref ShiftLevel lv = ref _levels[levels++];
            lv.Frag = p;
            lv.Child = chainChild;
            lv.Dy = dy;
            lv.NewH = pNewH;
            lv.NewOv = pNewOv;
            lv.NewBase = pNewBase;
            Rect pRect = output.BorderBoxOf(p);
            cOldRect = pRect;
            cNewRect = new Rect(pRect.X, pRect.Y, pRect.Width, pNewH);
            cOldOv = pOldOv;
            cNewOv = pNewOv;
            cOldBase = pOldBase;
            cNewBase = pNewBase;
            chainChild = p;
            changed = pNewH != pOldH || !pNewOv.Equals(pOldOv) || BitsDiffer(pNewBase, pOldBase);
        }

        // Phase two: write.
        if (reshaped)
        {
            output.SpliceReshaped(mini, dst, Delta);
        }
        else
        {
            output.Splice(mini, dst, Delta);
        }

        output.SetOuterResult(dst, newBox.Width, newBox.Height, newOv, newBase);
        if (newBox.Width != oldBox.Width || newBox.Height != oldBox.Height)
        {
            // What lies below it was written by the splice, which noted what differs; the box's own size is what paint reads of it here (a baseline that
            // moved is noted by the splice too).
            Delta.Add(dst, LayoutDelta.Changed);
        }
        else if (!newOv.Equals(oldOv))
        {
            Delta.Add(dst, LayoutDelta.OverflowOnly);
        }
        for (int i = 0; i < levels; i++)
        {
            ref ShiftLevel lv = ref _levels[i];
            int first = output.NextSiblingOf(lv.Child);
            if (lv.Dy != 0 && first >= 0)
            {
                output.ShiftSiblingsFrom(first, lv.Dy);
                Delta.AddShift(lv.Frag, first, lv.Dy);
            }

            // What paint reads of a box above: its size (decoration, clips), and for boxes that clip or scroll their overflow. Its baseline matters to the line it
            // stands in, which this layout does not change.
            double levelOldH = output.HeightOf(lv.Frag);
            bool levelOverflowSame = lv.NewOv.Equals(output.OverflowOf(lv.Frag));
            output.SetOuterResult(lv.Frag, output.WidthOf(lv.Frag), lv.NewH, lv.NewOv, lv.NewBase);
            if (lv.NewH != levelOldH)
            {
                Delta.Add(lv.Frag, LayoutDelta.Changed);
            }
            else if (!levelOverflowSame)
            {
                Delta.Add(lv.Frag, LayoutDelta.OverflowOnly);
            }
        }

        if (levels > 0)
        {
            output.MarkShifted();
        }

        // Records of the boxes laid out here or above describe the layout before; the boxes above are the dirty ones.
        InvalidateRecordsBelow(boxes, b.Index);
        for (int i = 0; i < boxes.DirtyCount; i++)
        {
            _m[boxes.DirtyAt(i)].Valid = false;
        }

        _hits = 0;
        _stores = 0;
        _reuse = false;
        _recording = false;
        ContainedLayouts++;
        ShiftedLayouts++;
        ContainedRefusal = null;
        boxes.ClearDirty();
        return true;
    }

    /// <summary>How many contained layouts changed the outer size of their box (a diagnostic for tests and tooling).</summary>
    internal int ShiftedLayouts { get; private set; }

    private static bool BitsDiffer(double a, double b) => BitConverter.DoubleToInt64Bits(a) != BitConverter.DoubleToInt64Bits(b);

    // The scrollable overflow a child adds to its parent, in the parent's coordinates, as Attach adds it.
    private void Contribution(BoxTree boxes, FragmentTree t, int s, double x, double y, double w, double h, in Rect ov, ref double l, ref double tp, ref double r, ref double bt)
    {
        double ovL = ov.X, ovT = ov.Y, ovR = ov.Right, ovB = ov.Bottom;
        int bi = t.BoxOf(s);
        bool isBox = (FragmentKind)t.KindOf(s) == FragmentKind.Box && bi >= 0 && bi != _vpSource;
        if (isBox)
        {
            ref readonly ComputedValues cv = ref boxes.Make(bi).Values;
            if (ovL != 0 || ovT != 0 || ovR != w || ovB != h)
            {
                if (cv.OverflowX != OverflowKind.Visible || cv.ContainsOverflow)
                {
                    ovL = 0;
                    ovR = w;
                }

                if (cv.OverflowY != OverflowKind.Visible || cv.ContainsOverflow)
                {
                    ovT = 0;
                    ovB = h;
                }
            }

            // A transformed box adds the bounding box of its transformed overflow to its parent's, as the full layout does when it attaches the box
            // (CSS Transforms 1 §2), so the figure the parent had and the one it gets are both the transformed ones.
            // An empty block of no height collapses through and is attached as it is, so only a box with something in it or some height counts.
            if (cv.HasTransform && (h != 0 || t.FirstChildOf(s) >= 0))
            {
                TransformOverflow(in cv, w, h, ref ovL, ref ovT, ref ovR, ref ovB);
            }
        }

        l = Math.Min(l, x + ovL);
        tp = Math.Min(tp, y + ovT);
        r = Math.Max(r, x + ovR);
        bt = Math.Max(bt, y + ovB);
    }

    // The figures parent p takes when its child `child` goes from the old to the new figures and the siblings after it move by dy. False, with why, when this layout
    // cannot say.
    private bool ShiftedFigures(BoxTree boxes, FragmentTree t, int p, int child, in Rect cOldRect, in Rect cNewRect, in Rect cOldOv, in Rect cNewOv, double cOldBase, double cNewBase, double dy,
        double pw, double pOldH, double pNewH, in ComputedValues pv, byte bars, out Rect newOv, out double newBase, out string? why)
    {
        why = null;
        Rect ovOld = t.OverflowOf(p);
        newOv = ovOld;
        newBase = t.BaselineOf(p);
        if (pv.SkipsContents)
        {
            // Its overflow is its own box whatever it holds; a change of height is left to full layout, as the box is not sized by its children.
            why = dy == 0 && pNewH == pOldH ? null : "outer size: a box that skips its contents is not sized by them";
            return why is null;
        }

        bool scroll = pv.IsScrollContainer || bars != 0;
        // A box that clips on neither side leaves its overflow where it was when the child only gets another place inside it.
        // CSS2 section 10.7: the height stays content plus the change only where the content, not the minimum height, gives it before and after.
        // Quirks sections 3.6 and 3.7: the root and body boxes may be taller than their content, so their heights do not follow from it.
        if (_quirks && pNewH != pOldH && (t.BoxOf(p) == 0 || boxes.ParentOf(t.BoxOf(p)) == 0))
        {
            newOv = default;
            newBase = 0;
            why = "outer size: the root or body of a quirks page may fill the viewport";
            return false;
        }

        if (pNewH != pOldH && HasMinHeight(in pv))
        {
            double least = LeastHeight(boxes, t, p, in pv);
            if (!(pOldH > least && pNewH > least))
            {
                newOv = default;
                newBase = 0;
                why = "outer size: the minimum height of a box above may decide its height";
                return false;
            }
        }

        double ol = 0, ot = 0, orr = pw, ob = pOldH, nl = 0, nt = 0, nr = pw, nb = pNewH;
        // The child's old and new contributions first: when the box has nothing but the box itself and the new one stays inside what it had, nothing else is read.
        double cl = double.PositiveInfinity, ct = double.PositiveInfinity, cr = double.NegativeInfinity, cb = double.NegativeInfinity;
        double nl2 = double.PositiveInfinity, nt2 = double.PositiveInfinity, nr2 = double.NegativeInfinity, nb2 = double.NegativeInfinity;
        Contribution(boxes, t, child, cOldRect.X, cOldRect.Y, cOldRect.Width, cOldRect.Height, in cOldOv, ref cl, ref ct, ref cr, ref cb);
        Contribution(boxes, t, child, cNewRect.X, cNewRect.Y, cNewRect.Width, cNewRect.Height, in cNewOv, ref nl2, ref nt2, ref nr2, ref nb2);
        bool boxOnlyOld = ovOld.X == 0 && ovOld.Y == 0 && ovOld.Right == pw && ovOld.Bottom == pOldH;
        if (!scroll && dy == 0 && pNewH == pOldH && boxOnlyOld && nl2 >= 0 && nt2 >= 0 && nr2 <= pw && nb2 <= pOldH)
        {
            // The box is all there is to the overflow and the child stays inside it.
            return BaselineFigures(t, p, child, in cOldRect, in cNewRect, cOldBase, cNewBase, dy, out newBase, out why);
        }

        if (!scroll && dy == 0 && pNewH == pOldH && !boxOnlyOld)
        {
            bool insideOld = nl2 >= ovOld.X && nt2 >= ovOld.Y && nr2 <= ovOld.Right && nb2 <= ovOld.Bottom;
            bool oldTouches = cl <= ovOld.X || ct <= ovOld.Y || cr >= ovOld.Right || cb >= ovOld.Bottom;
            if (insideOld && !oldTouches)
            {
                return BaselineFigures(t, p, child, in cOldRect, in cNewRect, cOldBase, cNewBase, dy, out newBase, out why);
            }
        }

        // Every child's contribution, before and after.
        bool after = false;
        for (int s = t.FirstChildOf(p); s >= 0; s = t.NextSiblingOf(s))
        {
            Rect r = t.BorderBoxOf(s);
            Rect ov = t.OverflowOf(s);
            Contribution(boxes, t, s, r.X, r.Y, r.Width, r.Height, in ov, ref ol, ref ot, ref orr, ref ob);
            double nx = r.X, ny = r.Y, nw = r.Width, nh = r.Height;
            Rect nov = ov;
            if (s == child)
            {
                nw = cNewRect.Width;
                nh = cNewRect.Height;
                nov = cNewOv;
                after = true;
            }
            else if (after)
            {
                ny += dy;
            }

            Contribution(boxes, t, s, nx, ny, nw, nh, in nov, ref nl, ref nt, ref nr, ref nb);
        }

        // What a box's overflow holds beyond what its children's figures give (extras) may come from the child that changed; where that child's figure on an edge
        // changed, the extras cannot be carried over.
        bool moved = dy != 0;
        newOv = new Rect(Edge(ovOld.X, ol, nl, 0, 0, true, scroll, BitsDiffer(cl, nl2), out bool okL), Edge(ovOld.Y, ot, nt, 0, 0, true, scroll, moved || BitsDiffer(ct, nt2), out bool okT), 0, 0);
        double eR = Edge(ovOld.Right, orr, nr, pw, pw, false, scroll, BitsDiffer(cr, nr2), out bool okR);
        double eB = Edge(ovOld.Bottom, ob, nb, pOldH, pNewH, false, scroll, moved || BitsDiffer(cb, nb2), out bool okB);
        if (!(okL && okT && okR && okB))
        {
            why = "outer size: the scrollable overflow of a box above does not follow its children";
            return false;
        }

        newOv = new Rect(newOv.X, newOv.Y, eR - newOv.X, eB - newOv.Y);

        // A box with scroll bars that may come or go decides its own width; leave that to the whole layout.
        if (scroll && dy != 0)
        {
            double pad = ovOld.Height, nad = newOv.Height;
            double client = pOldH - t.BorderOf(p).Top - t.BorderOf(p).Bottom;
            if (!SameSide(pad, nad, client))
            {
                why = "outer size: scroll bars of a box above may come or go";
                return false;
            }
        }

        if (p == 0 && dy != 0)
        {
            double vh = _viewportHeightForShift;
            if (vh > 0 && !SameSide(ovOld.Height, newOv.Height, vh))
            {
                why = "outer size: the viewport's scroll bars may come or go";
                return false;
            }
        }

        return BaselineFigures(t, p, child, in cOldRect, in cNewRect, cOldBase, cNewBase, dy, out newBase, out why);
    }

    private double _viewportHeightForShift;

    private static bool HasMinHeight(in ComputedValues v) => v.MinHeight.Kind == LengthKind.Percent || (v.MinHeight.Kind == LengthKind.Px && v.MinHeight.Value != 0);

    // The border-box height the minimum height of an auto-height block in plain block flow comes to, or infinity when it is not known here.
    private double LeastHeight(BoxTree boxes, FragmentTree t, int f, in ComputedValues v)
    {
        Insets border = t.BorderOf(f), padding = t.PaddingOf(f);
        double edges = border.Top + border.Bottom + padding.Top + padding.Bottom;
        double value = v.MinHeight.Value;
        if (v.MinHeight.Kind == LengthKind.Percent)
        {
            int parent = t.ParentOf(f);
            if (_quirks)
            {
                return double.PositiveInfinity;
            }

            if (parent < 0)
            {
                value *= _viewportHeightForShift / 100;
            }
            else
            {
                Box pb = boxes.Make(t.BoxOf(parent));
                if (pb.IsAnonymous)
                {
                    return double.PositiveInfinity;
                }

                // Against a block as tall as its content a percentage minimum is none.
                if (pb.Values.Height.Kind == LengthKind.Auto)
                {
                    return 0;
                }

                Insets pBorder = t.BorderOf(parent), pPadding = t.PaddingOf(parent);
                value *= Math.Max(0, t.HeightOf(parent) - pBorder.Top - pBorder.Bottom - pPadding.Top - pPadding.Bottom) / 100;
            }
        }

        return v.BoxSizing == BoxSizingKind.BorderBox ? Math.Max(value, edges) : value + edges;
    }

    private static bool SameSide(double a, double b, double threshold)
    {
        const double Band = 24;
        int sa = a < threshold - Band ? -1 : a > threshold + Band ? 1 : 0;
        int sb = b < threshold - Band ? -1 : b > threshold + Band ? 1 : 0;
        return sa == sb && sa != 0;
    }

    // One edge of the overflow: min or max of the contributions and the box, plus what the old layout had beyond that rule when it was the content that decided it.
    private static double Edge(double stored, double ruleOld, double ruleNew, double boxOld, double boxNew, bool low, bool extrasAllowed, bool childChanged, out bool ok)
    {
        ok = true;
        if (childChanged && BitsDiffer(stored, ruleOld) && !BitsDiffer(ruleNew, ruleOld))
        {
            ok = false;
            return stored;
        }

        if (BitsDiffer(ruleNew, ruleOld))
        {
            if (!BitsDiffer(stored, ruleOld))
            {
                return ruleNew;
            }

            bool oldContent = low ? ruleOld < boxOld : ruleOld > boxOld;
            bool newContent = low ? ruleNew < boxNew : ruleNew > boxNew;
            if (extrasAllowed && oldContent && newContent)
            {
                return ruleNew + (stored - ruleOld);
            }

            ok = false;
            return stored;
        }

        return stored;
    }

    // The first baseline of a box is the first of its in-flow children that has one, placed where that child is.
    private static bool BaselineFigures(FragmentTree t, int p, int child, in Rect cOldRect, in Rect cNewRect, double cOldBase, double cNewBase, double dy, out double newBase, out string? why)
    {
        why = null;
        double stored = t.BaselineOf(p);
        double oldF = double.NaN, newF = double.NaN;
        bool after = false;
        bool haveOld = false, haveNew = false;
        for (int s = t.FirstChildOf(p); s >= 0 && !(haveOld && haveNew); s = t.NextSiblingOf(s))
        {
            Rect r = t.BorderBoxOf(s);
            double ob = t.BaselineOf(s), nbb = ob;
            double ny = r.Y;
            if (s == child)
            {
                nbb = cNewBase;
                after = true;
            }
            else if (after)
            {
                ny += dy;
            }

            if (!haveOld && !double.IsNaN(ob))
            {
                oldF = r.Y + ob;
                haveOld = true;
            }

            if (!haveNew && !double.IsNaN(nbb))
            {
                newF = ny + nbb;
                haveNew = true;
            }
        }

        newBase = stored;
        if (!BitsDiffer(oldF, newF))
        {
            return true;
        }

        if (!BitsDiffer(oldF, stored) || (double.IsNaN(oldF) && double.IsNaN(stored)))
        {
            newBase = newF;
            return true;
        }

        why = "outer size: the baseline of a box above does not follow its first child";
        return false;
    }
}
