using OneRender.Layout;
using OneRender.Style;

namespace OneRender.Tree;

/// <summary>What <see cref="BoxTree.ApplyChanges"/> did.</summary>
internal enum BoxUpdate : byte
{
    /// <summary>Nothing in the change set reached the boxes.</summary>
    None,

    /// <summary>Styles and text were patched into existing boxes; the box structure is unchanged and the touched boxes are marked dirty.</summary>
    Patched,

    /// <summary>Only values that paint reads changed (colors, shadows, opacity, transforms ...): the boxes were patched, nothing is dirty for layout and the display list needs updating.</summary>
    PatchedPaintOnly,

    /// <summary>The boxes were generated again, so box indices and everything keyed by them are new.</summary>
    Rebuilt,
}

public sealed partial class BoxTree
{
    // What makes a subtree not reusable from an earlier layout: its layout leaks into or reads state outside the subtree
    // (floats, out-of-flow positioning, columns) or keeps side tables keyed by fragment (tables).
    internal const byte HazardOutOfFlow = 1;
    internal const byte HazardColumns = 2;
    internal const byte HazardTable = 4;

    // The two below say that what is out of flow reaches outside the subtree; HazardOutOfFlow alone says only that something in it is out of flow.
    // An absolutely positioned box whose containing block lies above the subtree: cleared at a box that is that containing block.
    internal const byte HazardLooseAbsolute = 8;

    // A fixed, anchored or top-layer box: never cleared.
    internal const byte HazardLoose = 16;

    // A float that lines beside the subtree can meet: cleared at a box that starts a block formatting context, which holds its floats.
    internal const byte HazardFloat = 32;

    // A float anywhere in the subtree, contained or not. Laying a box out on its own and moving what lies around it stays off where there is one;
    // copying a subtree from an earlier layout does not mind it.
    internal const byte HazardFloatWithin = 64;

    // An svg with foreignObject content: that content is placed again after every layout, so a copy of it from an earlier one would stay
    // beside the new one. Never cleared.
    internal const byte HazardForeign = 128;

    /// <summary>True when layout of the subtree of a box with these hazards depends on nothing outside it and changes nothing outside it.</summary>
    internal static bool SelfContained(byte hazard) => (hazard & ~HazardOutOfFlow) == 0;

    private const int MaxTouched = 4096;
    private int[] _touched = new int[64];
    private bool[] _touchedByText = new bool[64];
    private int _touchedCount;
    private bool _touchedOverflow = true;

    /// <summary>
    /// True when the list of touched boxes cannot be trusted: the boxes were generated again or more than 4,096 were touched since
    /// <see cref="ClearTouched"/>.
    /// </summary>
    internal bool TouchedOverflow => _touchedOverflow;

    /// <summary>How many boxes had their style or text patched since <see cref="ClearTouched"/> (a box can appear twice).</summary>
    internal int TouchedCount => _touchedCount;

    private bool _touchedExotic;

    /// <summary>True when a style change since the touched list was cleared involved a transform or an effect on either side.</summary>
    internal bool TouchedExotic => _touchedExotic;

    internal int TouchedAt(int i) => _touched[i];

    /// <summary>True when the box at this position of the touched list was touched only because its text changed, not its style: the fragments that look different are the ones layout changed.</summary>
    internal bool TouchedByTextAt(int i) => _touchedByText[i];

    /// <summary>Forgets the touched boxes once paint has used them; the list is trusted again from here.</summary>
    internal void ClearTouched()
    {
        _touchedExotic = false;
        _touchedCount = 0;
        _touchedOverflow = false;
        _otherOverflow = false;
        _regenCount = 0;
    }

    private bool _otherOverflow = true;
    private readonly int[] _regenRoots = new int[16];
    private int _regenCount;

    /// <summary>
    /// True when the touched list cannot be trusted only because the children of some boxes were made again (see <see cref="RegeneratedAt"/>): every other box
    /// changed is in the list.
    /// </summary>
    internal bool TouchedOverflowOnlyByRegeneration => _touchedOverflow && !_otherOverflow && _regenCount > 0;

    /// <summary>How many boxes had their children made again since <see cref="ClearTouched"/>.</summary>
    internal int RegeneratedCount => _regenCount;

    internal int RegeneratedAt(int i) => _regenRoots[i];

    private void NoteRegenerated(int box)
    {
        if (_regenCount == _regenRoots.Length)
        {
            _otherOverflow = true;
            return;
        }

        _regenRoots[_regenCount++] = box;
    }

    // Moves with every box whose style or text is patched, and with every build; ClearTouched leaves it.
    internal int ChangeStamp { get; private set; }

    private void Touch(int box, bool byText = false)
    {
        ChangeStamp++;
        if (_touchedCount == MaxTouched)
        {
            _touchedOverflow = true;
            _otherOverflow = true;
            return;
        }

        if (_touchedCount == _touched.Length)
        {
            Array.Resize(ref _touched, _touchedCount * 2);
            Array.Resize(ref _touchedByText, _touchedCount * 2);
        }

        _touchedByText[_touchedCount] = byText;
        _touched[_touchedCount++] = box;
    }

    private byte[] _dirty = new byte[64];
    private byte[] _hazard = new byte[64];
    private bool[] _usesBlockSize = new bool[64];
    private int[] _dirtyList = new int[64];
    private int _dirtyCount;
    private int _epoch;

    /// <summary>Counts the full builds; layout results kept from an earlier epoch cannot be reused.</summary>
    internal int Epoch => _epoch;

    internal int DirtyCount => _dirtyCount;

    internal int DirtyAt(int i) => _dirtyList[i];

    internal bool IsDirty(int box) => _dirty[box] != 0;

    internal byte HazardOf(int box) => _hazard[box];

    /// <summary>Forgets the dirty marks once layout has used them.</summary>
    internal void ClearDirty()
    {
        for (int i = 0; i < _dirtyCount; i++)
        {
            _dirty[_dirtyList[i]] = 0;
            if (_dirtyList[i] < _changed.Length)
            {
                _changed[_dirtyList[i]] = 0;
            }
        }

        _dirtyCount = 0;
        _ownCount = 0;
        _ownOverflow = false;
        ReachLost = false;
        ForgetStructural();
        BlockMarginReleased = false;
    }

    /// <summary>True when a block box with a vertical margin left the tree since the last layout. Its margin may have collapsed with the margins of the boxes above it, so the
    /// position of a block that held it is not known from the block alone.</summary>
    internal bool BlockMarginReleased { get; private set; }

    // The boxes whose own style, text or children changed, as opposed to the ancestors that are dirty only because something below them is.
    private const int MaxOwnDirty = 64;
    private readonly int[] _ownList = new int[MaxOwnDirty];
    private readonly bool[] _ownChildrenOnly = new bool[MaxOwnDirty];
    private readonly bool[] _ownKeepsFlow = new bool[MaxOwnDirty];
    private int _ownCount;
    private bool _ownOverflow;

    /// <summary>The number of boxes that changed themselves since the last layout; more than a few dozen are not listed (see <see cref="OwnDirtyOverflow"/>).</summary>
    internal int OwnDirtyCount => _ownCount;

    /// <summary>True when more boxes changed than are listed.</summary>
    internal bool OwnDirtyOverflow => _ownOverflow;

    internal int OwnDirtyAt(int i) => _ownList[i];

    /// <summary>True when the box at this position of the list changed only in which children it has (its own style and size are as they were).</summary>
    internal bool OwnDirtyIsChildrenOnly(int i) => _ownChildrenOnly[i];

    /// <summary>
    /// True when the box at this position of the list kept everything that places it among its neighbours (margins, position, float, clear, display, overflow, direction,
    /// writing mode, containment): what changed in its own style can change its size and what is inside it, but not where it sits or what is laid out around it.
    /// </summary>
    internal bool OwnDirtyKeepsFlow(int i) => _ownKeepsFlow[i];

    private void MarkOwn(int box, bool keepsFlow = true)
    {
        MarkOwnOnly(box, false, keepsFlow);
        MarkDirty(box);
    }

    private static bool SameFlowPlacement(in ComputedValues a, in ComputedValues b) =>
        HasTopEdge(in a) == HasTopEdge(in b) && HasBottomEdge(in a) == HasBottomEdge(in b) && (a.Height.Kind == LengthKind.Auto) == (b.Height.Kind == LengthKind.Auto) && a.MinHeight.Equals(b.MinHeight)
        && a.MarginTop.Equals(b.MarginTop) && a.MarginRight.Equals(b.MarginRight) && a.MarginBottom.Equals(b.MarginBottom) && a.MarginLeft.Equals(b.MarginLeft)
        && a.Position == b.Position && a.Floating == b.Floating && a.Clear == b.Clear && a.Display == b.Display
        && a.OverflowX == b.OverflowX && a.OverflowY == b.OverflowY && a.Direction == b.Direction && a.WritingMode == b.WritingMode && a.Contain == b.Contain
        && a.Top.Equals(b.Top) && a.Left.Equals(b.Left) && a.Right.Equals(b.Right) && a.Bottom.Equals(b.Bottom)
        // What the hit index is built from, so that a refreshed index is the one a new build would give.
        && a.ZIndex == b.ZIndex && a.ZIndexAuto == b.ZIndexAuto && a.WillChangeZIndex == b.WillChangeZIndex && a.TopLayerOrder == b.TopLayerOrder && a.HasTransform == b.HasTransform
        && a.CreatesEffectContext == b.CreatesEffectContext && a.HasPaintContainment == b.HasPaintContainment && a.IsScrollContainer == b.IsScrollContainer
        && a.ScrollSnapType == b.ScrollSnapType && a.Control == b.Control && a.ClipPath.Equals(b.ClipPath);

    // Whether anything keeps a child's margin from reaching through this side of the box.
    private static bool HasTopEdge(in ComputedValues v) => v.BorderTopWidth != 0 || v.PaddingTop.Kind != LengthKind.Px || v.PaddingTop.Value != 0;

    private static bool HasBottomEdge(in ComputedValues v) => v.BorderBottomWidth != 0 || v.PaddingBottom.Kind != LengthKind.Px || v.PaddingBottom.Value != 0;

    // Where each change is, for every dirty box and without a limit: 0 dirty only because something below it is, 1 it has other children, 2 it changed itself.
    private byte[] _changed = new byte[64];

    internal byte ChangeOf(int box) => box < _changed.Length ? _changed[box] : (byte)0;

    private void NoteChange(int box, byte what)
    {
        if (box >= _changed.Length)
        {
            Array.Resize(ref _changed, Math.Max(box + 1, _dirty.Length));
        }

        _changed[box] = Math.Max(_changed[box], what);
    }

    private void MarkOwnOnly(int box, bool childrenOnly = false, bool keepsFlow = true)
    {
        NoteChange(box, childrenOnly ? (byte)1 : (byte)2);
        if (_ownCount == MaxOwnDirty)
        {
            _ownOverflow = true;
        }
        else
        {
            _ownChildrenOnly[_ownCount] = childrenOnly;
            _ownKeepsFlow[_ownCount] = keepsFlow;
            _ownList[_ownCount++] = box;
        }
    }

    // The boxes that layout has measured as anchors, and their ancestors: a transform on one of them moves what is anchored to it. Marks are
    // never taken away, so a stale one costs a layout and nothing else.
    private bool[] _holdsAnchor = [];

    internal void NoteAnchor(int box)
    {
        if (box >= _holdsAnchor.Length)
        {
            Array.Resize(ref _holdsAnchor, Math.Max(_count, box + 1));
        }

        for (int b = box; b >= 0; b = _parent[b])
        {
            if (b >= _holdsAnchor.Length)
            {
                // A patch appends boxes, so a parent can come after its child.
                Array.Resize(ref _holdsAnchor, Math.Max(_count, b + 1));
            }

            if (_holdsAnchor[b])
            {
                break;
            }

            _holdsAnchor[b] = true;
        }
    }

    internal bool HoldsAnchor(int box) => box < _holdsAnchor.Length && _holdsAnchor[box];

    /// <summary>Marks a box and its ancestors as having a changed subtree.</summary>
    internal void MarkDirty(int box)
    {
        if (ChangeOf(box) == 0)
        {
            NoteChange(box, 2);
        }

        for (int b = box; b >= 0 && _dirty[b] == 0; b = _parent[b])
        {
            _dirty[b] = 1;
            if (_dirtyCount == _dirtyList.Length)
            {
                Array.Resize(ref _dirtyList, _dirtyList.Length * 2);
            }

            _dirtyList[_dirtyCount++] = b;
        }
    }

    private void PrepareIncremental()
    {
        _epoch++;
        ChangeStamp++;
        _touchedOverflow = true;
        _otherOverflow = true;
        _touchedCount = 0;
        _ownCount = 0;
        _ownOverflow = false;
        if (_dirty.Length < _count)
        {
            int size = Math.Max(_count, _dirty.Length * 2);
            _dirty = new byte[size];
            _hazard = new byte[size];
            _usesBlockSize = new bool[size];
        }

        // The whole array: a build of fewer boxes must not leave a mark behind at an index a later patch hands out again, where it would
        // stop the walk that marks that box's ancestors.
        Array.Clear(_dirty);
        Array.Clear(_changed);
        _dirtyCount = 0;
        ComputeHazards();
    }

    // Bottom-up over the finished tree with an explicit stack.
    private void ComputeHazards()
    {
        if (_count == 0)
        {
            return;
        }

        EnsureStack(_count);
        int sp = 0;
        _stack[sp++] = 0;
        // Pre-order push, then settle in reverse: every child comes after its parent in this order, so a reverse sweep sees children first.
        int n = 1;
        _order[0] = 0;
        while (sp > 0)
        {
            int b = _stack[--sp];
            for (int c = _first[b]; c >= 0; c = _next[c])
            {
                _order[n++] = c;
                _stack[sp++] = c;
            }
        }

        for (int i = n - 1; i >= 0; i--)
        {
            int b = _order[i];
            _hazard[b] = SubtreeHazard(b);
        }
    }

    private int[] _stack = new int[64];
    private int[] _order = new int[64];

    private void EnsureStack(int size)
    {
        if (_stack.Length < size)
        {
            _stack = new int[Math.Max(size, _stack.Length * 2)];
            _order = new int[_stack.Length];
        }
    }

    // The hazards of a box from its own style and those of its children, which are up to date.
    private byte SubtreeHazard(int b)
    {
        byte below = 0;
        for (int c = _first[b]; c >= 0; c = _next[c])
        {
            below |= _hazard[c];
        }

        _usesBlockSize[b] = SubtreeUsesBlockSize(b);
        return (byte)(Held(b, below) | OwnHazard(b));
    }

    /// <summary>
    /// False when no width in the box or below it can depend on a block size from around it, so that another height of a box above it leaves every
    /// content size in it as it was. A text or line break box never does: what its style says is its parent's.
    /// </summary>
    internal bool UsesBlockSizeWithin(int box) => _viewsOn || _usesBlockSize[box];

    /// <summary>Columns, a turned writing mode or a wrapping column, where widths follow from block sizes.</summary>
    internal static bool TurnsOnBlockSize(in ComputedValues v, FormattingContext context)
        => v.IsMulticol || v.Frame != FlowFrame.HorizontalTb || v.OwnFrame != FlowFrame.HorizontalTb
            || (context == FormattingContext.Flex && v.FlexWrap != FlexWrapKind.NoWrap && v.FlexDirection is FlexDirectionKind.Column or FlexDirectionKind.ColumnReverse);

    /// <summary>A percentage or stretched height, or an aspect ratio.</summary>
    internal static bool SizesByBlockSize(in ComputedValues v)
        => NeedsBasis(v.Height) || NeedsBasis(v.MinHeight) || NeedsBasis(v.MaxHeight) || v.AspectRatio > 0;

    private static bool NeedsBasis(Length length) => length.IsPercentage || length.Kind == LengthKind.Stretch;

    private bool SubtreeUsesBlockSize(int b)
    {
        if ((BoxKind)_kind[b] is BoxKind.Text or BoxKind.LineBreak)
        {
            return false;
        }

        for (int c = _first[b]; c >= 0; c = _next[c])
        {
            if (_usesBlockSize[c])
            {
                return true;
            }
        }

        ref readonly ComputedValues v = ref Styled.Styles[new StyleId(_style[b])];
        return TurnsOnBlockSize(in v, (FormattingContext)_ctx[b]) || SizesByBlockSize(in v)
            || ((BoxKind)_kind[b] == BoxKind.Replaced && _parent[b] >= 0 && (FormattingContext)_ctx[_parent[b]] is FormattingContext.Flex or FormattingContext.Grid);
    }

    // A style row can be rewritten under the same id, which leaves the hazards as they were.
    private void UpdateBlockSizeUse(int box)
    {
        for (int b = box; b >= 0; b = _parent[b])
        {
            bool uses = SubtreeUsesBlockSize(b);
            if (_usesBlockSize[b] == uses)
            {
                return;
            }

            _usesBlockSize[b] = uses;
        }
    }

    // What reaches no further out than the box: the absolutely positioned boxes it is the containing block of, and the floats of a formatting context
    // it starts.
    private byte Held(int b, byte below)
    {
        if ((below & HazardLooseAbsolute) != 0 && HoldsAbsolutes(b))
        {
            below = (byte)(below & ~HazardLooseAbsolute);
        }

        if ((below & HazardFloat) != 0 && HoldsFloats(b))
        {
            below = (byte)(below & ~HazardFloat);
        }

        return below;
    }

    /// <summary>
    /// True when nothing below the box reaches outside it, whatever the box itself does: what a positioned box's own layout depends on, its place
    /// among the boxes around it left aside.
    /// </summary>
    internal bool HoldsItsContent(int box) => SelfContained(HazardBelow(box));

    /// <summary>The hazards that what lies in the box leaves it with, the box's own place among the boxes around it left aside.</summary>
    internal byte HazardBelow(int box)
    {
        byte below = 0;
        for (int c = _first[box]; c >= 0; c = _next[c])
        {
            below |= _hazard[c];
        }

        return Held(box, below);
    }

    // Whether the box is sure to start a block formatting context (CSS2 §9.4.1), going by less than layout does: missing one only means that less is
    // copied. The root and the body are left out of the scroll containers, since their overflow goes to the viewport.
    private bool HoldsFloats(int b)
    {
        if (b == 0)
        {
            return true;
        }

        if ((BoxKind)_kind[b] != BoxKind.Container)
        {
            return false;
        }

        if ((FormattingContext)_ctx[b] is FormattingContext.FlowRoot or FormattingContext.Flex or FormattingContext.Grid or FormattingContext.TableCell or FormattingContext.TableCaption
            || IsFlexOrGridItem(b))
        {
            return true;
        }

        ref readonly ComputedValues v = ref Styled.Styles[new StyleId(_style[b])];
        return v.Floating != FloatKind.None || v.Position is PositionKind.Absolute or PositionKind.Fixed
            || (v.IsScrollContainer && _parent[b] >= 0 && _parent[_parent[b]] >= 0);
    }

    // Whether the box is the containing block of the absolutely positioned boxes below it (CSS Position 3 section 2.1, Transforms 1 section 2), as layout
    // decides it. Inline boxes and table parts are left out: the hazard is then cleared at a block around them.
    private bool HoldsAbsolutes(int b)
    {
        if ((BoxKind)_kind[b] != BoxKind.Container
            || (FormattingContext)_ctx[b] is not (FormattingContext.Block or FormattingContext.FlowRoot or FormattingContext.Flex or FormattingContext.Grid))
        {
            return false;
        }

        ref readonly ComputedValues v = ref Styled.Styles[new StyleId(_style[b])];
        return v.Position != PositionKind.Static || v.WillChangePosition || v.CreatesTransformContext || (v.CreatesFilterContainingBlock && b != 0);
    }

    private byte OwnHazard(int b)
    {
        BoxKind kind = (BoxKind)_kind[b];
        if (kind is not (BoxKind.Container or BoxKind.Replaced or BoxKind.Inline))
        {
            return 0;
        }

        ref readonly ComputedValues v = ref Styled.Styles[new StyleId(_style[b])];
        byte h = 0;
        // float does not apply to a flex or grid item (CSS Flexbox 1 section 3, CSS Grid 2 section 6): it floats beside nothing outside the box.
        if (v.Position == PositionKind.Fixed)
        {
            h |= HazardOutOfFlow | HazardLoose;
        }
        else if (v.Floating != FloatKind.None && !IsFlexOrGridItem(b))
        {
            h |= HazardFloat | HazardFloatWithin;
        }
        else if (v.Position == PositionKind.Absolute)
        {
            // An anchored box is placed by boxes elsewhere, and a box in the top layer by the viewport.
            h |= (byte)(HazardOutOfFlow | (v.AnchorData is null && v.TopLayerOrder == 0 ? HazardLooseAbsolute : HazardLoose));
        }

        // The only replaced boxes with boxes of their own inside.
        if (kind == BoxKind.Replaced && FirstChildOf(b) >= 0)
        {
            h |= HazardForeign;
        }

        if (v.IsMulticol)
        {
            h |= HazardColumns;
        }

        if ((FormattingContext)_ctx[b] >= FormattingContext.Table)
        {
            h |= HazardTable;
        }

        return h;
    }

    private bool IsFlexOrGridItem(int b)
    {
        int p = _parent[b];
        return p >= 0 && (BoxKind)_kind[p] == BoxKind.Container && (FormattingContext)_ctx[p] is FormattingContext.Flex or FormattingContext.Grid;
    }

    // The part of a style that decides which boxes exist and how they are wrapped and flagged (BoxTree.Build reads exactly these).
    private static bool ReachesOtherBoxes(in ComputedValues a, in ComputedValues b) =>
        a.MixBlendMode != b.MixBlendMode || a.Isolate != b.Isolate || a.TransformStyle != b.TransformStyle || !a.Perspective.Equals(b.Perspective)
        || !a.BackdropFilter.IsNone || !b.BackdropFilter.IsNone;

    internal static bool SameStructure(in ComputedValues a, in ComputedValues b) =>
        a.Display == b.Display
        && a.IsOutOfFlow == b.IsOutOfFlow
        && a.WhiteSpaceCollapse == b.WhiteSpaceCollapse
        && a.ListStylePosition == b.ListStylePosition;

    /// <summary>
    /// Brings the boxes up to date with the styled tree's pending changes. A change that cannot alter which boxes exist is patched
    /// into place and the affected boxes and their ancestors are marked dirty; any other change generates the boxes again.
    /// </summary>
    internal BoxUpdate ApplyChanges(CancellationToken cancellationToken = default)
    {
        StyledTree st = Styled;
        ForgetStructural();
        // Past the usual length of the list, patching box by box costs more than generating them all.
        if (_count == 0 || st.PendingOverflowed || st.PendingCount > StyledTree.MaxPendingChanges)
        {
            Build(cancellationToken);
            return BoxUpdate.Rebuilt;
        }

        EnsureNodeTables(st);
        int n = st.PendingCount;
        // Which edits change the boxes that exist: nodes inserted, removed or moved, text that appears or disappears, and styles that
        // change what is generated. Only a change to the root's own structure generates everything again.
        bool structural = false;
        for (int k = 0; HasRuby && k < n; k++)
        {
            // Ruby layout regroups the boxes of a ruby container and gives them styles of their own, which patching in place would undo.
            int pn = st.PendingNode(k);
            int pbox = pn < _nodeBox.Length ? _nodeBox[pn] : -1;
            if (pbox < 0)
            {
                int parent = st.ParentOf(pn);
                pbox = parent >= 0 && parent < _nodeBox.Length ? _nodeBox[parent] : -1;
            }

            if (InRuby(pbox))
            {
                Build(cancellationToken);
                return BoxUpdate.Rebuilt;
            }
        }

        for (int k = 0; k < n; k++)
        {
            NodeChanges kinds = st.PendingKinds(k);
            if ((kinds & (NodeChanges.TextStructure | NodeChanges.Added | NodeChanges.Removed)) != 0 && !structural && !MakesNoBox(st.PendingNode(k)))
            {
                structural = true;
            }

            if ((kinds & NodeChanges.Style) != 0)
            {
                int node = st.PendingNode(k);
                if (!SameStructure(in st.Styles[st.OldStyleOf(node)], in st.Styles[st.StyleOf(node)]))
                {
                    if (node == 0)
                    {
                        Build(cancellationToken);
                        return BoxUpdate.Rebuilt;
                    }

                    structural |= !MakesNoBox(node);
                }
            }
        }

        bool layoutAny = false, paintAny = false;
        for (int k = 0; k < n; k++)
        {
            NodeChanges kinds = st.PendingKinds(k);
            int node = st.PendingNode(k);
            int principal = _nodeBox[node];
            if (principal < 0 || IsDead(st, node))
            {
                continue;
            }

            if ((kinds & NodeChanges.Style) != 0)
            {
                StyleId sid = st.StyleOf(node);
                bool layout = !ComputedValues.DiffersOnlyInPaint(in st.Styles[st.OldStyleOf(node)], in st.Styles[sid]);
                // The painter writes a box's own transform and effect scopes again with its items, and declines when they do not come out as they stand. Blending,
                // isolation, backdrop filters and 3D decide how other boxes are painted, so a change to one of those is left to a full paint.
                if (ReachesOtherBoxes(in st.Styles[st.OldStyleOf(node)], in st.Styles[sid]))
                {
                    _touchedExotic = true;
                }

                // A box can hold another row than the node had before this change, one an animation gave it: what it was laid out with counts too.
                layout |= _style[principal] != st.OldStyleOf(node).Index && !ComputedValues.DiffersOnlyInPaint(in st.Styles[new StyleId(_style[principal])], in st.Styles[sid]);

                for (int b = principal; b >= 0; b = _nextPiece[b])
                {
                    PatchStyle(b, sid, layout);
                }

                layoutAny |= layout;
                paintAny = true;
            }

            if ((kinds & (NodeChanges.Text | NodeChanges.Replaced)) != 0)
            {
                for (int b = principal; b >= 0; b = _nextPiece[b])
                {
                    Touch(b, (kinds & NodeChanges.Text) != 0 && (kinds & NodeChanges.Replaced) == 0);
                    MarkOwn(b);
                }

                layoutAny = true;
            }
        }

        if (structural)
        {
            if (!Restructure(cancellationToken))
            {
                Build(cancellationToken);
                return BoxUpdate.Rebuilt;
            }

            return BoxUpdate.Patched;
        }

        return layoutAny ? BoxUpdate.Patched : paintAny ? BoxUpdate.PatchedPaintOnly : BoxUpdate.None;
    }

    // Whether what happened to a node can neither add a box nor take one away: it has none, nothing below it has one, and it is not rendered
    // now (CSS Display 3 §2.5: a display: none element and its descendants generate no boxes), as with a script or a style sheet that is
    // inserted. A list of children that changed needs no look of its own: each child that came or went is in the change set itself.
    // Run-ins are left out: whether one joins the block after it depends on what stands between them.
    private bool MakesNoBox(int node)
    {
        StyledTree st = Styled;
        if (_runInSeen || node == 0)
        {
            return false;
        }

        bool removed = IsDead(st, node), covered = false;
        if (removed)
        {
            // Text taken out that had no box (collapsed white space, or inside what is hidden) leaves the others as they are.
            if (st.KindOf(node) == (byte)StyledNodeKind.Element && !st.Styles[st.StyleOf(node)].Display.IsNone)
            {
                return false;
            }
        }
        else
        {
            bool hidden = false;
            for (int a = node; a >= 0; a = st.ParentOf(a))
            {
                hidden |= st.KindOf(a) == (byte)StyledNodeKind.Element && st.Styles[st.StyleOf(a)].Display.IsNone;
                covered |= a != node && (st.KindsOf(a) & NodeChanges.Added) != 0;
            }

            if (!hidden)
            {
                return false;
            }
        }

        if (node < _nodeBox.Length && _nodeBox[node] >= 0)
        {
            return false;
        }

        // Under a node that is new to where it stands, the walk from that node looks at all of it once.
        if (covered)
        {
            return true;
        }

        EnsureStack(st.Capacity);
        int sp = 0;
        _stack[sp++] = node;
        while (sp > 0)
        {
            for (int c = st.FirstChildOf(_stack[--sp]); c >= 0; c = st.NextSiblingOf(c))
            {
                if (c < _nodeBox.Length && _nodeBox[c] >= 0)
                {
                    return false;
                }

                _stack[sp++] = c;
            }
        }

        return true;
    }

    /// <summary>
    /// Brings the boxes up to date after style rows were rewritten in place (an animation tick): the boxes of the given nodes keep their
    /// style ids, whose content changed. Anonymous boxes below them take their parents' values again, hazards are recomputed, and with
    /// <paramref name="layout"/> the boxes are marked for layout.
    /// </summary>
    /// <param name="nodes">Styled node indices whose rows changed.</param>
    /// <param name="layout">True when a property that affects layout changed.</param>
    internal void ApplyAnimatedRows(ReadOnlySpan<int> nodes, bool layout)
    {
        foreach (int node in nodes)
        {
            if ((uint)node >= (uint)_nodeBox.Length)
            {
                continue;
            }

            // The node's current style: the same row the box held while the animation ran, or the row a script animation gave the element
            // after the boxes were made.
            StyleId current = Styled.StyleOf(node);
            for (int b = _nodeBox[node]; b >= 0; b = _nextPiece[b])
            {
                PatchStyle(b, current, layout);
            }
        }
    }

    // Text paints from its own box's values, which follow an ancestor's inherited color, font and visibility; the text boxes below a box whose
    // style changed are touched with it, wherever their fragments end up.
    private void TouchTextBelow(int root)
    {
        EnsureStack(_count);
        int sp = 0;
        _stack[sp++] = root;
        while (sp > 0 && _touchedCount < MaxTouched)
        {
            int p = _stack[--sp];
            for (int c = _first[p]; c >= 0; c = _next[c])
            {
                if (_kind[c] == (byte)BoxKind.Text)
                {
                    Touch(c);
                }
                else
                {
                    _stack[sp++] = c;
                }
            }
        }

        if (sp > 0)
        {
            _touchedOverflow = true;
            _otherOverflow = true;
        }
    }

    private void PatchStyle(int box, StyleId sid, bool layout)
    {
        Touch(box);
        TouchTextBelow(box);
        bool keepsFlow = true;
        if (_style[box] != sid.Index)
        {
            keepsFlow = SameFlowPlacement(in Styled.Styles[new StyleId(_style[box])], in Styled.Styles[sid]);
            _style[box] = sid.Index;
            UpdateHazard(box);
        }

        // Also for a row that was rewritten in place, as an animation does.
        DropBarsNotAllowed(box);
        UpdateBlockSizeUse(box);
        if (layout)
        {
            MarkOwn(box, keepsFlow);
        }

        RefreshAnonymousBelow(box, layout);
    }

    // Layout writes the bars of the scroll containers it looks at. A box whose new style cannot have a bar, or a bar on one of the two sides, is not
    // looked at for it, so the bar of the old style goes here; a fresh page never had it (CSS Overflow 3 §3).
    private void DropBarsNotAllowed(int box)
    {
        byte bars = _bars[box];
        if (bars == 0)
        {
            return;
        }

        ref readonly ComputedValues v = ref Styled.Styles[new StyleId(_style[box])];
        byte may = ScrollbarBits.Applies(in v)
            ? ScrollbarBits.Physical(ScrollbarBits.Desired(v.OverflowX, v.OverflowY, ScrollbarBits.Width(in v), ScrollbarBits.Height(in v), true, true), in v)
            : (byte)0;
        _bars[box] = (byte)(bars & may);
    }

    /// <summary>
    /// True when, since the last layout, something that reached outside a box stopped doing so. What the boxes around it could scroll to
    /// still counts where it was, so none of them may be laid out alone.
    /// </summary>
    internal bool ReachLost { get; private set; }

    private void NoteHazard(int box, byte hazard)
    {
        ReachLost |= (_hazard[box] & ~hazard & (HazardLooseAbsolute | HazardLoose | HazardFloat)) != 0;
        _hazard[box] = hazard;
    }

    private void UpdateHazard(int box)
    {
        for (int b = box; b >= 0; b = _parent[b])
        {
            bool uses = _usesBlockSize[b];
            byte h = SubtreeHazard(b);
            if (_hazard[b] == h && _usesBlockSize[b] == uses)
            {
                return;
            }

            NoteHazard(b, h);
        }
    }

    // Anonymous boxes take their style from their parent box; when the parent's style changes theirs follow.
    private void RefreshAnonymousBelow(int root, bool layout)
    {
        EnsureStack(_count);
        int sp = 0;
        _stack[sp++] = root;
        while (sp > 0)
        {
            int p = _stack[--sp];
            for (int c = _first[p]; c >= 0; c = _next[c])
            {
                if (_node[c] >= 0)
                {
                    // The generated string of a ::before, ::after or ::marker is a box of the same node, in the same style.
                    if (_node[c] == _node[p] && (BoxKind)_kind[c] == BoxKind.Text && _style[c] != _style[p])
                    {
                        Touch(c);
                        _style[c] = _style[p];
                        if (layout)
                        {
                            MarkOwn(c);
                        }
                    }

                    continue;
                }

                DisplayType display = Styled.Styles[new StyleId(_style[c])].Display;
                StyleId ns = Styled.Styles.GetAnonymous(new StyleId(_style[p]), display);
                if (ns.Index != _style[c])
                {
                    Touch(c);
                    _style[c] = ns.Index;
                    UpdateBlockSizeUse(c);
                    DropBarsNotAllowed(c);
                    if (layout)
                    {
                        MarkOwn(c);
                    }
                }

                _stack[sp++] = c;
            }
        }
    }
}
