using OneRender.Forms;
using OneRender.Style;
using OneRender.Tree;

namespace OneRender.Layout;

public sealed partial class BlockLayoutEngine
{
    // ---------------------------------------------------------------------------------------------------------------------
    // Layout of a contained subtree (CSS Containment 2 §3.2 in spirit).
    //
    // An edit inside a text field, or inside a box whose outer size the content cannot change, leaves everything outside that box as it
    // was. When every box that changed itself lies below one box B that
    //   - is an independent formatting context with nothing in it that reaches outside (BoxTree hazards),
    //   - has a width the content cannot change (a length, or the default width of a text control) and a height likewise, and
    //   - sits in a plain block flow (or is a flex or grid item with both sizes given),
    // then B is laid out on its own at the width it had and the result replaces the fragments below B's fragment in place. B must come
    // out with the size, baseline, borders, padding and overflow it had; when it does not, or the new fragments do not have the shape of
    // the old ones, nothing is written and the caller lays out the whole page as usual. The work is then the size of B, not of the page.
    // ---------------------------------------------------------------------------------------------------------------------

    private FragmentTree? _mini;
    private int[] _cStamp = [];
    private int _cStampNo;
    private int[] _cWalk = new int[64];

    /// <summary>Whether a change inside a contained box is laid out on that box alone. Off only to compare timings and results in tests.</summary>
    internal static bool ContainedLayoutEnabled { get; set; } = true;

    /// <summary>Whether a contained box that comes out with other fragments than it had is written over the old ones. Off only to compare timings and results in tests.</summary>
    internal static bool ReshapedSpliceEnabled { get; set; } = true;

    /// <summary>Why the last attempt at laying out a contained subtree gave up (a diagnostic for tests and tooling); null after a success.</summary>
    internal string? ContainedRefusal { get; private set; }

    private bool Refuse(string why)
    {
        ContainedRefusal = why;
        return false;
    }

    /// <summary>How many layouts were done on one contained subtree instead of the page (a diagnostic for tests and tooling).</summary>
    internal int ContainedLayouts { get; private set; }

    /// <summary>
    /// Tries to bring <paramref name="output"/> up to date with the changes of <paramref name="boxes"/> by laying out only the subtree they are in.
    /// Returns false, having changed nothing the next layout depends on, when the change does not qualify.
    /// </summary>
    internal bool TryLayoutContained(BoxTree boxes, in LayoutInput input, FragmentTree output, CancellationToken cancellationToken)
    {
        if (!ContainedLayoutEnabled || !input.Reuse || boxes.Root.IsNull || boxes.DirtyCount == 0 || boxes.OwnDirtyCount == 0 || boxes.OwnDirtyOverflow || output.Count == 0)
        {
            return Refuse("the change is not a change of boxes that changed themselves");
        }

        bool same = _memoValid && ReferenceEquals(_memoBoxes, boxes) && _memoEpoch == boxes.Epoch && ReferenceEquals(_memoFonts, input.Fonts)
            && ReferenceEquals(_memoOut, output) && _memoFontVersion == input.Fonts.Catalog.Version && _m.Length >= boxes.Count
            && ReferenceEquals(output.Boxes, boxes) && _minContent.Length >= boxes.Count;
        if (!same)
        {
            return Refuse("the layout before it is not the one this change continues");
        }

        if ((boxes.HazardOf(0) & BoxTree.HazardColumns) != 0)
        {
            return Refuse("the page has columns");
        }

        if (!DirtyIsAccountedFor(boxes))
        {
            return Refuse("something else was marked");
        }

        if (boxes.EnterFrameViews())
        {
            boxes.ExitFrameViews();
            return Refuse("frame views");
        }

        try
        {
            if (TryLayoutTableRows(boxes, in input, output))
            {
                return true;
            }

            // Rows that the table's own path did not take are laid out with the table: as blocks they would miss the column widths, the borders and the spacing.
            if (boxes.StructContainer >= 0 && boxes.Make(boxes.StructContainer).Context is FormattingContext.TableRowGroup or FormattingContext.TableHeaderGroup or FormattingContext.TableFooterGroup)
            {
                return false;
            }

            if (boxes.StructContainer >= 0 && TryLayoutStructural(boxes, in input, output))
            {
                _layoutSerial++;
                return true;
            }

            bool laid = LayoutContained(boxes, in input, output, cancellationToken);
            if (laid)
            {
                _layoutSerial++;
            }

            return laid;
        }
        finally
        {
            boxes.ExitFrameViews();
        }
    }

    // Every dirty box is a box that changed itself or an ancestor of one: nothing was marked for another reason.
    private bool DirtyIsAccountedFor(BoxTree boxes)
    {
        if (_cStamp.Length < boxes.Count)
        {
            _cStamp = new int[boxes.Count + (boxes.Count / 2) + 1];
            _cStampNo = 0;
        }

        if (++_cStampNo == int.MaxValue)
        {
            Array.Clear(_cStamp);
            _cStampNo = 1;
        }

        int marked = 0;
        for (int i = 0; i < boxes.OwnDirtyCount; i++)
        {
            for (int b = boxes.OwnDirtyAt(i); b >= 0 && _cStamp[b] != _cStampNo; b = boxes.ParentOf(b))
            {
                if (!boxes.IsDirty(b))
                {
                    _acctMarked = -1;
                    _acctBox = b;
                    return false;
                }

                _cStamp[b] = _cStampNo;
                marked++;
            }
        }

        _acctMarked = marked;
        _acctDirty = boxes.DirtyCount;
        if (marked == boxes.DirtyCount)
        {
            return true;
        }

        // A box that was dirty and has since left the tree (the paragraph an edit merged into the one before it) has nothing to lay out.
        for (int i = 0; i < boxes.DirtyCount; i++)
        {
            int b = boxes.DirtyAt(i);
            if (_cStamp[b] == _cStampNo)
            {
                continue;
            }

            int top = b;
            for (int guard = 0; boxes.ParentOf(top) >= 0 && guard < 100000; guard++)
            {
                top = boxes.ParentOf(top);
            }

            if (top == 0)
            {
                _acctBox = b;
                return false;
            }

            marked++;
        }

        return marked == boxes.DirtyCount;
    }

    private int _acctMarked, _acctDirty, _acctBox;

    internal string AccountDetail => "marked " + _acctMarked + " of " + _acctDirty + ", box " + _acctBox;

    private bool LayoutContained(BoxTree boxes, in LayoutInput input, FragmentTree output, CancellationToken cancellationToken)
    {
        _boxes = boxes;
        _fonts = input.Fonts;
        _token = cancellationToken;
        _out = output;
        BeginPositioning(boxes, in input);
        // Quirks mode (Quirks Mode Standard §3.5 and §3.4) needs nothing more here: a percentage height inside a box with a length height
        // resolves against that box, whatever lies above it, and a box that is a text control lays out its own inner editor whose boxes carry no
        // percentage height. The strut rule lives in the inline layout, which runs the same below the box as in a full pass.
        // The lowest eligible box that holds every change below it.
        Box b = default;
        int d0 = boxes.OwnDirtyAt(0);
        int climbed = 0;
        for (int p = boxes.OwnDirtyIsChildrenOnly(0) ? d0 : boxes.ParentOf(d0); p > 0 && climbed < 12; p = boxes.ParentOf(p), climbed++)
        {
            if (!HoldsAllChanges(boxes, p))
            {
                continue;
            }

            Box candidate = boxes.Make(p);
            if (IsBoundary(boxes, candidate))
            {
                b = candidate;
                break;
            }
        }

        if (b.IsNull)
        {
            string why = "no boundary box holds the change";
            return TryLayoutShifted(boxes, in input, output) || TryLayoutEach(boxes, in input, output)
                || Refuse(ContainedRefusal is { } r && r.StartsWith("outer size", StringComparison.Ordinal) ? r : why);
        }

        // A block inside the boundary that can take another size on its own is laid out alone, with what lies around it moved, instead of the boundary.
        if (ShiftedLayoutEnabled && TryLayoutShifted(boxes, in input, output, b.Index))
        {
            return true;
        }

        if (!LayoutAlone(boxes, in input, output, b, out FragmentTree mini, out int dst, out bool reshaped))
        {
            string earlier = ContainedRefusal ?? "the layout of the block alone did not come out as it was";
            return TryLayoutShifted(boxes, in input, output) || TryLayoutEach(boxes, in input, output) || Refuse(ContainedRefusal is { } r && r.StartsWith("outer size", StringComparison.Ordinal) ? r : earlier);
        }

        if (reshaped)
        {
            output.SpliceReshaped(mini, dst, Delta);
        }
        else
        {
            output.Splice(mini, dst, Delta);
        }

        // The records of the boxes below B described the tree before; a later layout that does not lay them out again must not copy from them.
        InvalidateRecordsBelow(boxes, b.Index);
        _hits = 0;
        _stores = 0;
        _reuse = false;
        _recording = false;
        ContainedLayouts++;
        ContainedRefusal = null;
        boxes.ClearDirty();
        return true;
    }

    // Lays b out alone into a spare tree and says whether it came out as it was and can be written over fragment dst. Writes nothing.
    private bool LayoutAlone(BoxTree boxes, in LayoutInput input, FragmentTree output, Box b, out FragmentTree mini, out int dst, out bool reshaped)
    {
        mini = null!;
        reshaped = false;
        dst = output.FirstFragmentOfBox(b.Index);
        if (dst < 0 || output.NextOfBoxOf(dst) >= 0 || (FragmentKind)output.KindOf(dst) != FragmentKind.Box || output.BoxOf(dst) != b.Index)
        {
            return Refuse("the boundary has no single fragment");
        }

        // What the box measured before; the layout below must reproduce it.
        Rect oldBox = output.BorderBoxOf(dst);
        bool positioned = IsPositioned(in b.Values);
        bool baselineUnread = positioned || SitsOnItsLineByTheBaselineOfItsText(b);
        double oldBaseline = output.BaselineOf(dst);
        // Something may have sized itself from this box's content widths (a flex item's automatic minimum size, a shrink-to-fit parent);
        // they must come out the same as before.
        double oldMin = _minContent[b.Index], oldMax = _maxContent[b.Index];
        double oldInnerMin = b.Index < _minInner.Length ? _minInner[b.Index] : double.NaN, oldInnerMax = b.Index < _maxInner.Length ? _maxInner[b.Index] : double.NaN;

        // A positioned box is laid out against the containing block the layout before it recorded.
        Rect containing = positioned ? output.ContainingRectOf(dst) : default;
        if (containing.Width < 0)
        {
            return Refuse("the positioned box has no containing block recorded");
        }

        if (!SubtreeAllowsContainment(boxes, b))
        {
            return Refuse("the boundary holds an anchor name or a long paragraph record");
        }

        mini = BeginMiniRun(boxes, in input, b.Index);
        bool ok;
        try
        {
            _absForce = true;
            _absW = oldBox.Width;
            _absMl = 0;
            _absMr = 0;
            _absH = double.NaN;
            if (positioned && PositionedHeightIsGiven(in b.Values))
            {
                Insets border = output.BorderOf(dst), padding = output.PaddingOf(dst);
                _absH = Math.Max(0, oldBox.Height - border.Top - border.Bottom - padding.Top - padding.Bottom);
            }

            Fragment r = RunIndependent(b, default, positioned ? containing.Width : oldBox.Width, positioned ? containing.Height : double.NaN, out _);
            _absForce = false;
            // Only the positioned boxes whose containing block is in here: one left over depends on what lies outside.
            ResolveAbsolutesFrom(0, 0, includeIcb: false);
            ok = !r.IsNull && mini.Count > 0 && _sbTouchedCount == 0 && _absCount == 0 && SameOuterResult(mini, output, dst, oldBox, oldBaseline, ClipsBothAxes(b), baselineUnread)
                && !CollapseChangesTransformedContribution(boxes, output, mini, dst);
            if (!ok)
            {
                ContainedRefusal = (r.IsNull || mini.Count == 0 ? "no result" : null) ?? OuterDifference(mini, output, dst, oldBox, oldBaseline, ClipsBothAxes(b), baselineUnread) ?? (CollapseChangesTransformedContribution(boxes, output, mini, dst) ? "a transformed block gains or loses all its content" : "scrollbars or positioned boxes");
            }
            else
            {
                // The same fragments as before, or other ones (a line more in a text area) that can still be written over the old subtree.
                reshaped = !output.CanSplice(mini, dst);
                // A margin that left the box can have reached its edge even when the box measures what it did.
                ok = !ChildMarginsMayEscape(boxes, output, dst, b) && !EdgeMarginsChanged(boxes, output, dst, mini, b) && (!reshaped || (ReshapedSpliceEnabled && output.CanSpliceReshaped(mini, dst)));
                if (!ok)
                {
                    ContainedRefusal = "the fragments cannot be written over the old ones";
                }
            }
        }
        finally
        {
            _absForce = false;
            _out = output;
        }

        if (ok)
        {
            _out = output;
            ok = SameIntrinsicSizes(b, oldMin, oldMax, oldInnerMin, oldInnerMax);
            if (!ok)
            {
                ContainedRefusal = "the intrinsic sizes of the box changed";
            }
        }

        if (!ok)
        {
            RevertBars(boxes);
        }

        return ok;
    }

    private const int MaxParts = 8;
    private readonly int[] _partRoot = new int[MaxParts];
    private readonly int[] _partDst = new int[MaxParts];
    private readonly FragmentTree?[] _parts = new FragmentTree?[MaxParts];

    // Several changes that no one box holds: each is laid out alone in the lowest box that can be, when all of them come out as they were with
    // the fragments they had. Nothing is written until the last one has.
    private bool TryLayoutEach(BoxTree boxes, in LayoutInput input, FragmentTree output)
    {
        int count = 0;
        for (int i = 0; i < boxes.OwnDirtyCount; i++)
        {
            int d = boxes.OwnDirtyAt(i);
            int found = -1;
            int climbed = 0;
            for (int p = boxes.OwnDirtyIsChildrenOnly(i) ? d : boxes.ParentOf(d); p > 0 && climbed < 12; p = boxes.ParentOf(p), climbed++)
            {
                if (IsBoundary(boxes, boxes.Make(p)))
                {
                    found = p;
                    break;
                }
            }

            // A box that has left the tree has no way up to the root, and finds none here either.
            if (found < 0 || !IsAtOrBelow(boxes, found, 0))
            {
                return false;
            }

            if (_partRoot.AsSpan(0, count).Contains(found))
            {
                continue;
            }

            if (count == MaxParts)
            {
                return false;
            }

            _partRoot[count++] = found;
        }

        // A part inside another part is laid out with it.
        int parts = 0;
        for (int i = 0; i < count; i++)
        {
            bool inside = false;
            for (int j = 0; j < count && !inside; j++)
            {
                inside = i != j && _partRoot[j] >= 0 && IsAtOrBelow(boxes, _partRoot[i], _partRoot[j]);
            }

            if (inside)
            {
                _partRoot[i] = -1;
            }
        }

        for (int i = 0; i < count; i++)
        {
            if (_partRoot[i] >= 0)
            {
                _partRoot[parts++] = _partRoot[i];
            }
        }

        if (parts < 2)
        {
            return false;
        }

        FragmentTree? spare = _mini;
        bool ok = true;
        for (int i = 0; i < parts && ok; i++)
        {
            _mini = _parts[i];
            ok = LayoutAlone(boxes, in input, output, boxes.Make(_partRoot[i]), out FragmentTree mini, out _partDst[i], out bool reshaped) && !reshaped;
            _parts[i] = ok ? mini : _mini;
        }

        _mini = spare;
        if (!ok)
        {
            return false;
        }

        int before = output.Version;
        Delta.Reset(true);
        for (int i = 0; i < parts; i++)
        {
            output.SpliceMore(_parts[i]!, _partDst[i], Delta);
            InvalidateRecordsBelow(boxes, _partRoot[i]);
        }

        output.JoinSplices(before);
        _hits = 0;
        _stores = 0;
        _reuse = false;
        _recording = false;
        ContainedLayouts++;
        ContainedRefusal = null;
        boxes.ClearDirty();
        return true;
    }

    // The state of an ordinary layout pass, for a pass that only writes into the spare tree below one box.
    private FragmentTree BeginMiniRun(BoxTree boxes, in LayoutInput input, int root)
    {
        _mini ??= new FragmentTree(boxes);
        if (!ReferenceEquals(_mini.Boxes, boxes))
        {
            _mini = new FragmentTree(boxes);
        }

        _inMiniRun = true;
        _recording = false;
        _reuse = true;
        _prevTree = null;
        _counter = 0;
        _depth = 0;
        _depthReported = false;
        _sp = 0;
        _pos = _neg = 0;
        _bsp = 0;
        _floatCount = 0;
        _shapeCount = 0;
        _shapeRows = 0;
        _liveCount = 0;
        _defCount = 0;
        _shrinkNext = false;
        _gridDepth = 0;
        _gridIntrinsicMode = 0;
        _tableDepth = 0;
        _tableDepthReported = false;
        _tcActive = false;
        ScrollbarsBegin(boxes, in input);
        ScrollbarsBeginPass(boxes, 0);
        PrepareFlex(boxes.Count);
        InvalidateIntrinsicBelow(boxes, root);
        _out = _mini;
        _mini.Clear();
        LayoutInput icb = ViewportAdjusted(boxes, in input);
        BeginPositioning(boxes, in icb);
        return _mini;
    }

    // Measures the box again where something had measured it before, and says whether it came out the same.
    private bool SameIntrinsicSizes(Box b, double oldMin, double oldMax, double oldInnerMin, double oldInnerMax)
    {
        int i = b.Index;
        if (!double.IsNaN(oldMin) || !double.IsNaN(oldMax))
        {
            _minContent[i] = double.NaN;
            _maxContent[i] = double.NaN;
            ComputeIntrinsic(b);
            if (!SameBits(_minContent[i], oldMin) || !SameBits(_maxContent[i], oldMax))
            {
                return false;
            }
        }

        if (!double.IsNaN(oldInnerMin) || !double.IsNaN(oldInnerMax))
        {
            double outerMin = _minContent[i], outerMax = _maxContent[i];
            _minContent[i] = double.NaN;
            ComputeIntrinsic(b);
            double nMin = _minContent[i], nMax = _maxContent[i];
            _minContent[i] = outerMin;
            _maxContent[i] = outerMax;
            _minInner[i] = nMin;
            _maxInner[i] = nMax;
            if (!SameBits(nMin, oldInnerMin) || !SameBits(nMax, oldInnerMax))
            {
                return false;
            }
        }

        return true;
    }

    private static bool SameBits(double a, double b) => BitConverter.DoubleToInt64Bits(a) == BitConverter.DoubleToInt64Bits(b);

    private void RevertBars(BoxTree boxes)
    {
        for (int i = 0; i < _sbTouchedCount; i++)
        {
            int b = _sbTouched[i];
            boxes.SetBars(b, _sbStart[b]);
        }

        _sbTouchedCount = 0;
        _reuse = false;
    }

    private static bool HoldsAllChanges(BoxTree boxes, int ancestor)
    {
        for (int i = 0; i < boxes.OwnDirtyCount; i++)
        {
            int o = boxes.OwnDirtyAt(i);
            // A box that only gained or lost children is inside itself: the box's own size is what it was.
            bool inside = o == ancestor && boxes.OwnDirtyIsChildrenOnly(i);
            for (int x = boxes.ParentOf(o); x >= 0 && !inside; x = boxes.ParentOf(x))
            {
                if (x == ancestor)
                {
                    inside = true;
                    break;
                }
            }

            if (!inside)
            {
                return false;
            }
        }

        return true;
    }

    // An inline-level text control sits on its line by the baseline its text has, empty or not (the inline layout uses that one, not the one stored on its
    // fragment), so the line, and every box above it, comes out the same when the stored baseline changes with the field gaining its first line.
    private static bool SitsOnItsLineByTheBaselineOfItsText(Box b) =>
        IsTextControl(in b.Values) && b.Level == BoxLevel.Inline && !double.IsNaN(b.Values.InnerBaseline);

    private static bool IsTextControl(in ComputedValues v) => v.Control is ControlKind.TextField or ControlKind.Password or ControlKind.TextArea;

    private static bool PlainLength(Length l) => l.Kind is LengthKind.Px or LengthKind.Auto or LengthKind.None or LengthKind.Percent;

    private static bool IsPositioned(in ComputedValues v) => v.Position is PositionKind.Absolute or PositionKind.Fixed;

    private static bool Stretches(AlignKind a) => a is AlignKind.Auto or AlignKind.Normal or AlignKind.Stretch;

    // CSS Position 3 section 5.3: whether the box's height is settled before its content is laid out.
    private static bool PositionedHeightIsGiven(in ComputedValues v) =>
        v.Height.Kind is LengthKind.Px or LengthKind.Percent
        || (v.Height.Kind == LengthKind.Auto && !v.Top.IsAuto && !v.Bottom.IsAuto && Stretches(v.AlignSelf));

    private static bool PositionedWidthIsGiven(in ComputedValues v) =>
        v.Width.Kind is LengthKind.Px or LengthKind.Percent
        || (v.Width.Kind == LengthKind.Auto && !v.Left.IsAuto && !v.Right.IsAuto && Stretches(v.JustifySelf));

    // An absolutely positioned box takes no room among the boxes around it, so it can be laid out alone when it comes out the size it was: its
    // place follows from that size, its insets and what lies outside it.
    private bool IsPositionedBoundary(BoxTree boxes, Box c)
    {
        if (c.Kind != BoxKind.Container
            || c.Context is not (FormattingContext.Block or FormattingContext.FlowRoot or FormattingContext.Flex or FormattingContext.Grid)
            || (c.Flags & (BoxTraits.Anonymous | BoxTraits.Continuation | BoxTraits.ListItem | BoxTraits.UnsplitBlockInInline | BoxTraits.CombinedText | BoxTraits.OutsideMarker)) != 0
            || !c.NextPiece.IsNull || c.Index == _vpSource || c.Index == 0 || !boxes.HoldsItsContent(c.Index))
        {
            return false;
        }

        ref readonly ComputedValues v = ref c.Values;
        if (v.OwnFrame != FlowFrame.HorizontalTb || v.Frame != v.OwnFrame || v.IsMulticol || IsLineClamp(c, in v) || IsSubgridBox(c)
            || v.Ext.TextBoxTrim != 0 || MarginTrimApplies(c, in v) || v.ContentVisibility != ContentVisibilityKind.Visible || v.AnchorData is not null
            || v.TopLayerOrder != 0 || v.Display.IsListItem || v.AspectRatio > 0 || v.WidthIsIntrinsic || v.HeightIsIntrinsic
            || v.PaddingTop.Kind is not LengthKind.Px || v.PaddingRight.Kind is not LengthKind.Px || v.PaddingBottom.Kind is not LengthKind.Px || v.PaddingLeft.Kind is not LengthKind.Px
            || !PlainLength(v.MinWidth) || !PlainLength(v.MaxWidth) || !PlainLength(v.MinHeight) || !PlainLength(v.MaxHeight)
            || v.Width.Kind is not (LengthKind.Px or LengthKind.Percent or LengthKind.Auto)
            || v.Height.Kind is not (LengthKind.Px or LengthKind.Percent or LengthKind.Auto))
        {
            return false;
        }

        // A width taken from the content is checked by measuring the content again, which needs what it measured before.
        if (!PositionedWidthIsGiven(in v) && (double.IsNaN(_minContent[c.Index]) || double.IsNaN(_maxContent[c.Index])))
        {
            return false;
        }

        return PlainlyFramed(c.Parent);
    }

    // The boxes around a box laid out alone must not lay it out in a way its own frame does not describe.
    private static bool PlainlyFramed(Box parent)
    {
        for (Box a = parent; !a.IsNull; a = a.Parent)
        {
            if (a.Kind != BoxKind.Container)
            {
                continue;
            }

            ref readonly ComputedValues av = ref a.Values;
            if (av.IsMulticol || av.OwnFrame != FlowFrame.HorizontalTb || a.Context >= FormattingContext.Table || av.ContentVisibility != ContentVisibilityKind.Visible || IsLineClamp(a, in av))
            {
                return false;
            }
        }

        return true;
    }

    // Whether the box can be laid out alone and still come out as a full layout would make it.
    private bool IsBoundary(BoxTree boxes, Box c)
    {
        if (c.Kind == BoxKind.Container && IsPositioned(in c.Values))
        {
            return IsPositionedBoundary(boxes, c);
        }

        if (c.Kind != BoxKind.Container || c.Context is not (FormattingContext.Block or FormattingContext.FlowRoot) || !BoxTree.SelfContained(boxes.HazardOf(c.Index))
            || (c.Flags & (BoxTraits.Anonymous | BoxTraits.Continuation | BoxTraits.ListItem | BoxTraits.OutOfFlow | BoxTraits.UnsplitBlockInInline | BoxTraits.CombinedText | BoxTraits.OutsideMarker)) != 0
            || !c.NextPiece.IsNull || c.Index == _vpSource)
        {
            return false;
        }

        ref readonly ComputedValues v = ref c.Values;
        if (v.OwnFrame != FlowFrame.HorizontalTb || v.Frame != v.OwnFrame || v.IsMulticol || IsLineClamp(c, in v)
            || v.Ext.TextBoxTrim != 0 || MarginTrimApplies(c, in v) || v.ContentVisibility != ContentVisibilityKind.Visible || v.AnchorData is not null
            || v.Floating != FloatKind.None || v.Display.IsListItem)
        {
            return false;
        }

        // A padding in percent resolves against a width this layout does not know.
        if (v.PaddingTop.Kind is not LengthKind.Px || v.PaddingRight.Kind is not LengthKind.Px || v.PaddingBottom.Kind is not LengthKind.Px || v.PaddingLeft.Kind is not LengthKind.Px
            || !PlainLength(v.MinWidth) || !PlainLength(v.MaxWidth) || !PlainLength(v.MinHeight) || !PlainLength(v.MaxHeight))
        {
            return false;
        }

        bool control = IsTextControl(in v);
        bool block = c.Level == BoxLevel.Block;
        Box parent = c.Parent;
        while (!parent.IsNull && parent.Kind == BoxKind.Inline)
        {
            parent = parent.Parent;
        }

        if (parent.IsNull || parent.Kind != BoxKind.Container)
        {
            return false;
        }

        bool flexOrGridItem = parent.Context is FormattingContext.Flex or FormattingContext.Grid;
        if (!flexOrGridItem && !EstablishesBfc(c, in v, false))
        {
            return false;
        }

        if (flexOrGridItem)
        {
            if (v.Width.Kind != LengthKind.Px || v.Height.Kind != LengthKind.Px)
            {
                return false;
            }
        }
        else
        {
            if (parent.Context is not (FormattingContext.Block or FormattingContext.FlowRoot))
            {
                return false;
            }

            bool widthFixed = v.Width.Kind is LengthKind.Px or LengthKind.Percent || (v.Width.Kind == LengthKind.Auto && (block || control));
            bool heightFixed = v.Height.Kind == LengthKind.Px || (v.Height.Kind == LengthKind.Auto && control);
            if (!widthFixed || !heightFixed)
            {
                return false;
            }
        }

        return PlainlyFramed(parent);
    }

    // Nothing below the box may be named as an anchor: positioned boxes elsewhere could follow it.
    private bool SubtreeAllowsContainment(BoxTree boxes, Box b)
    {
        int sp = 0;
        int visited = 0;
        _cWalk[sp++] = b.Index;
        while (sp > 0)
        {
            int x = _cWalk[--sp];
            if (++visited > 20000)
            {
                return false;
            }

            if (boxes.KindOf(x) == (byte)BoxKind.Container && boxes.Make(x).Values.AnchorData is not null)
            {
                return false;
            }

            // A long paragraph of preserved lines keeps a record that lets an edit lay out only the lines it touches; the page's own layout uses it.
            if (_hardLines is not null && _hardLines.TryGetValue(x, out HardLineMemo? memo) && memo.Valid)
            {
                return false;
            }

            for (int c = boxes.FirstChildOf(x); c >= 0; c = boxes.NextSiblingOf(c))
            {
                if (sp == _cWalk.Length)
                {
                    Array.Resize(ref _cWalk, sp * 2);
                }

                _cWalk[sp++] = c;
            }
        }

        return true;
    }

    // The caches of intrinsic sizes of the changed boxes at and below the boundary, as the start of an ordinary layout drops those of every dirty box.
    private void InvalidateIntrinsicBelow(BoxTree boxes, int root)
    {
        for (int i = 0; i < boxes.DirtyCount; i++)
        {
            int d = boxes.DirtyAt(i);
            if (!IsAtOrBelow(boxes, d, root))
            {
                continue;
            }

            _minContent[d] = double.NaN;
            _maxContent[d] = double.NaN;
            _textMin[d] = double.NaN;
            if (d < _gridRowLength.Length)
            {
                _gridRowLength[d] = double.NaN;
            }

            if (d < _minInner.Length)
            {
                _minInner[d] = double.NaN;
                _maxInner[d] = double.NaN;
            }
        }

        _isp = 0;
    }

    private void InvalidateRecordsBelow(BoxTree boxes, int root)
    {
        int sp = 0;
        _cWalk[sp++] = root;
        while (sp > 0)
        {
            int x = _cWalk[--sp];
            _m[x].Valid = false;
            for (int c = boxes.FirstChildOf(x); c >= 0; c = boxes.NextSiblingOf(c))
            {
                if (sp == _cWalk.Length)
                {
                    Array.Resize(ref _cWalk, sp * 2);
                }

                _cWalk[sp++] = c;
            }
        }
    }

    private static bool IsAtOrBelow(BoxTree boxes, int box, int root)
    {
        for (int x = box; x >= 0; x = boxes.ParentOf(x))
        {
            if (x == root)
            {
                return true;
            }
        }

        return false;
    }

    // A block with no content and no height collapses through: the full layout attaches it to its parent as it is, and attaches a transformed block with
    // content by the bounding box of its transformed overflow (CSS Transforms 1 section 2). So a transformed block that gains its first child or loses its last
    // one adds something else to the overflow of the boxes above it, which only a full layout works out.
    private static bool CollapseChangesTransformedContribution(BoxTree boxes, FragmentTree published, FragmentTree mini, int dst)
    {
        int box = published.BoxOf(dst);
        return box >= 0 && boxes.Make(box).Values.HasTransform && (mini.FirstChildOf(0) < 0) != (published.FirstChildOf(dst) < 0);
    }

    // The margins of a block's first and last child collapse with its own when nothing separates them (CSS2 section 8.3.1): then what the children are decides where
    // the block sits and how much room it takes around itself, and a block laid out alone does not say. A block of inline content has no such margins; a box that
    // is a block formatting context root, or has padding or a border on both sides, keeps its children's margins inside. Only a layout after a block with a margin left the tree
    // asks: what stood in the old layout is gone, and a margin it held may have reached the edge of this block.
    private static bool ChildMarginsMayEscape(BoxTree boxes, FragmentTree output, int dst, Box b)
    {
        if (!boxes.BlockMarginReleased)
        {
            return false;
        }

        // What the box holds now does not matter: the block whose margin escaped may be what left.
        if (b.Context != FormattingContext.Block)
        {
            return false;
        }

        ref readonly ComputedValues v = ref b.Values;
        if (v.OverflowX != OverflowKind.Visible || v.OverflowY != OverflowKind.Visible || v.Floating != FloatKind.None || v.IsOutOfFlow || v.HasPaintContainment || (v.Contain & ContainParts.Layout) != 0)
        {
            return false;
        }

        Insets border = output.BorderOf(dst), padding = output.PaddingOf(dst);
        return border.Top + padding.Top == 0 || border.Bottom + padding.Bottom == 0;
    }

    // What spills out of a box that clips on both axes (or has layout containment) is not scrollable overflow of its ancestors.
    private static bool ClipsBothAxes(Box c)
    {
        ref readonly ComputedValues v = ref c.Values;
        return (v.OverflowX != OverflowKind.Visible && v.OverflowY != OverflowKind.Visible) || ((v.Contain & ContainParts.Layout) != 0 && v.HasLayoutOrPaintContainment);
    }

    // The box came out the size it was (width was given), with the baseline, borders, padding and overflow it had.
    private static bool SameOuterResult(FragmentTree mini, FragmentTree published, int dst, Rect oldBox, double oldBaseline, bool clips, bool baselineUnread) =>
        OuterDifference(mini, published, dst, oldBox, oldBaseline, clips, baselineUnread) is null;

    private static string? OuterDifference(FragmentTree mini, FragmentTree published, int dst, Rect oldBox, double oldBaseline, bool clips, bool baselineUnread)
    {
        Rect now = mini.BorderBoxOf(0);
        if ((FragmentKind)mini.KindOf(0) != FragmentKind.Box)
        {
            return "root fragment kind";
        }

        if (now.Width != oldBox.Width || now.Height != oldBox.Height)
        {
            return "size " + oldBox.Width + "x" + oldBox.Height + " to " + now.Width + "x" + now.Height;
        }

        if (!baselineUnread && BitConverter.DoubleToInt64Bits(mini.BaselineOf(0)) != BitConverter.DoubleToInt64Bits(oldBaseline))
        {
            return "baseline " + oldBaseline + " to " + mini.BaselineOf(0);
        }

        if (!mini.SameEdgesAs(0, published, dst))
        {
            return "edges or traits";
        }

        return clips || mini.SameOverflowAs(0, published, dst) ? null : "overflow";
    }
}
