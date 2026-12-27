using OneRender.Style;
using OneRender.Tree;

namespace OneRender.Layout;

public sealed partial class BlockLayoutEngine
{
    private double[] _minContent = [];
    private double[] _maxContent = [];
    private IntrinsicFrame[] _istack = new IntrinsicFrame[16];
    private int _isp;

    private struct IntrinsicFrame
    {
        public int Box;
        public int Next;
        public double Min;
        public double Max;

        // The widest direct column-span: all children of a multi-column container, which sit outside the columns (Multicol 1 §6).
        public double SpanMin;
        public double SpanMax;

        // Sum of the max-content contributions of the floats since the last clear.
        public double FloatRun;

        // Flex containers (Flexbox §9.9): 0 for a block container, else the kind of flex container, with the gap and the item count.
        public byte Flex;
        public int Count;
        public double Gap;

        // The main-end margin of the last flex item so far when the container trims it (CSS Box 4 section 3.3), taken off the total at the end.
        public double LastTrim;

        // A balancing container with a minimum line count: where its items' contributions start on the balance stack and how many lines it makes.
        public int BalStart;
        public int Lines;

        // A wrapping column with a definite block size (kind 6): that size, the gap between its lines, and whether an item had no definite main size.
        public double MainLimit;
        public double CrossGap;
        public bool Unknown;
    }

    private int _atomicMeasureDepth;
    private double _atomicCbHeight = double.NaN;
    private double _atomicStretchBasis = double.NaN;

    /// <inheritdoc />
    Fragment IAtomicInlineHost.LayoutAtomic(Box box, Fragment parent, double containingWidth, out Insets margins) =>
        LayoutIndependent(box, parent, containingWidth, _atomicCbHeight, true, out margins);

    /// <inheritdoc />
    double IColumnBaselines.ColumnLastBaseline(Fragment container)
    {
        int plan = _frag.PlanOf(container.Index);
        if (plan < 0)
        {
            return double.NaN;
        }

        PlanRecord pr = _frag.PlanAt(plan);
        double cb = _frag.LastBaseline(_out, in pr);
        return double.IsNaN(cb) ? double.NaN : pr.ContentTop + cb;
    }

    /// <inheritdoc />
    void IAtomicInlineHost.GetAtomicContribution(Box box, out double minContent, out double maxContent)
    {
        // Atomic boxes nest (an inline-block holding text holding an inline-block ...); the measuring recursion is cut at a fixed
        // depth so a hostile tree cannot reach the call stack. Past it an atomic box contributes nothing.
        if (_atomicMeasureDepth >= MaxReentrancy || box.IsNull || !ReferenceEquals(box.Tree, _boxes))
        {
            minContent = maxContent = 0;
            return;
        }

        _atomicMeasureDepth++;
        try
        {
            GetIntrinsic(box, out _, out _);
            Contribution(box, out minContent, out maxContent);
        }
        finally
        {
            _atomicMeasureDepth--;
        }
    }

    /// <inheritdoc />
    void IAtomicInlineHost.QueueAbsolute(Box box, int containingFragment, double staticStart, double staticEnd, double staticTop, bool startAligned)
    {
        ((IAtomicInlineHost)this).QueueAbsolute(box, containingFragment, staticStart, staticEnd, staticTop);
        if (startAligned && _absCount > 0 && _abs[_absCount - 1].Box == box.Index)
        {
            _abs[_absCount - 1].ParentRtl = false;
        }
    }

    // Whether box b comes after box a in tree order. Box indices follow document order only in a fresh build (boxes added by an edit take
    // later indices), so the order is read from the tree itself.
    private bool FollowsInDocument(int a, int b)
    {
        if (a == b)
        {
            return false;
        }

        int da = 0, db = 0;
        for (int n = _boxes.ParentOf(a); n >= 0; n = _boxes.ParentOf(n))
        {
            da++;
        }

        for (int n = _boxes.ParentOf(b); n >= 0; n = _boxes.ParentOf(n))
        {
            db++;
        }

        int x = a, y = b, shallowerA = da < db ? 1 : 0;
        for (; da > db; da--)
        {
            x = _boxes.ParentOf(x);
        }

        for (; db > da; db--)
        {
            y = _boxes.ParentOf(y);
        }

        if (x == y)
        {
            return shallowerA == 1; // an ancestor comes before its descendants
        }

        while (_boxes.ParentOf(x) != _boxes.ParentOf(y))
        {
            x = _boxes.ParentOf(x);
            y = _boxes.ParentOf(y);
        }

        for (int n = _boxes.NextSiblingOf(x); n >= 0; n = _boxes.NextSiblingOf(n))
        {
            if (n == y)
            {
                return true;
            }
        }

        return false;
    }

    /// <inheritdoc />
    void IAtomicInlineHost.QueueAbsolute(Box box, int containingFragment, double staticStart, double staticEnd, double staticTop)
    {
        if (_sp == 0 || _absCount >= MaxAbsolute || box.IsNull)
        {
            return;
        }

        Enqueue(in _frames[_sp - 1], box, staticStart, staticEnd, staticTop);
        // Positioned boxes of the same layer paint in document order (CSS2 Appendix E), which is the order of the fragments. The line that holds
        // this box may have placed floats that come after it in the document before the box was queued; it stands in front of them.
        int placeholder = _abs[_absCount - 1].Frag, container = _out.ParentOf(placeholder), earliest = -1;
        for (int s = _out.PreviousSiblingOf(placeholder); s >= 0; s = _out.PreviousSiblingOf(s))
        {
            int sb = _out.BoxOf(s);
            if (sb < 0 && (FragmentKind)_out.KindOf(s) == FragmentKind.Line)
            {
                continue; // the line holding the box comes after the floats it placed
            }

            if (sb < 0 || _boxes.Make(sb).Values.Floating == FloatKind.None || (_boxes.Make(sb).Flags & BoxTraits.OutOfFlow) == 0 || !FollowsInDocument(box.Index, sb))
            {
                break;
            }

            earliest = s;
        }

        if (earliest >= 0 && _out.LastChildOf(container) == placeholder)
        {
            _out.MoveLastBefore(container, earliest);
        }

        if (containingFragment >= 0)
        {
            _abs[_absCount - 1].Cb = containingFragment;
            // A filter on the inline box holds a fixed box too (Filter Effects 1 section 5): it stays in the page and scrolls with it.
            if (_abs[_absCount - 1].Fixed && _boxes.Make(_out.BoxOf(containingFragment)).Values.CreatesFilterContainingBlockOnInline)
            {
                _abs[_absCount - 1].Fixed = false;
            }
        }
    }

    // Grid items whose rows are fixed lengths: the length their percentage heights resolve against (Grid 2 §6.2), NaN elsewhere.
    private double[] _gridRowLength = [];

    // Makes room for added boxes and keeps what was measured: a new box has nothing yet.
    private void GrowIntrinsicCache(int boxCount)
    {
        int size = Math.Max(boxCount + (boxCount / 8) + 16, _minContent.Length * 2);
        if (_minContent.Length < boxCount)
        {
            Grow(ref _minContent, size);
            Grow(ref _maxContent, size);
            Grow(ref _textMin, size);
            Grow(ref _textMax, size);
            if (_minInner.Length > 0)
            {
                Grow(ref _minInner, size);
                Grow(ref _maxInner, size);
            }
        }

        if (_gridRowLength.Length < boxCount)
        {
            Grow(ref _gridRowLength, _minContent.Length);
        }

        // A grid item's sizes at the other row length and the marks of sizes that were dropped go by box as well; a new box has neither.
        if (_alt.Length < _minContent.Length)
        {
            Array.Resize(ref _alt, _minContent.Length);
            Array.Resize(ref _lost, _minContent.Length);
        }

        static void Grow(ref double[] values, int length)
        {
            if (values.Length < length)
            {
                int had = values.Length;
                Array.Resize(ref values, length);
                Array.Fill(values, double.NaN, had, length - had);
            }
        }
    }

    private void PrepareIntrinsicCache(int boxCount)
    {
        if (_minContent.Length < boxCount)
        {
            // Room to spare, as the records of a layout have: a change that adds a few boxes must still be able to continue from this one.
            int size = Math.Max(boxCount + (boxCount / 8) + 16, _minContent.Length * 2);
            _minContent = new double[size];
            _maxContent = new double[size];
            _textMin = new double[size];
            _textMax = new double[size];
        }

        if (_gridRowLength.Length < boxCount)
        {
            _gridRowLength = new double[Math.Max(boxCount, _minContent.Length)];
        }

        ForgetPercentBases();
        Array.Fill(_gridRowLength, double.NaN);
        Array.Clear(_alt);
        Array.Clear(_lost);
        if (_keepMeasures)
        {
            // The measurements that stay may have come from sizes that are dropped here, and this pass does not ask for those again.
            if (_lost.Length < _minContent.Length)
            {
                Array.Resize(ref _alt, _minContent.Length);
                Array.Resize(ref _lost, _minContent.Length);
            }

            for (int i = 0; i < boxCount; i++)
            {
                _lost[i] = !double.IsNaN(_minContent[i]);
            }
        }

        Array.Fill(_minContent, double.NaN, 0, boxCount);
        Array.Fill(_maxContent, double.NaN, 0, boxCount);
        if (!_keepMeasures)
        {
            Array.Fill(_textMin, double.NaN, 0, boxCount);
        }
        if (_minInner.Length > 0)
        {
            Array.Fill(_minInner, double.NaN);
            Array.Fill(_maxInner, double.NaN);
        }

        _isp = 0;
    }

    /// <summary>
    /// The intrinsic inline sizes of a box's content (CSS Sizing 3 §5): the content-box width it needs when it breaks at every
    /// opportunity (min-content) and when it never breaks (max-content). The sizes are cached per box until the next
    /// <see cref="Layout"/>, so shrink-to-fit, flex and grid can ask repeatedly. Percentages inside the box count as auto; floats
    /// contribute as CSS Sizing 3 §5.2 describes: the min-content size is at least that of the widest float, and consecutive floats (not separated by a <c>clear</c>) add up in the max-content size. Inline-level children are measured by <see cref="IInlineLayout.Measure"/>.
    /// </summary>
    /// <param name="box">A box of the tree last laid out.</param>
    /// <param name="minContent">Receives the min-content width in px.</param>
    /// <param name="maxContent">Receives the max-content width in px.</param>
    public void GetIntrinsicSizes(Box box, out double minContent, out double maxContent)
    {
        if (box.IsNull || !ReferenceEquals(box.Tree, _boxes))
        {
            throw new ArgumentException("The box does not belong to the box tree last laid out.", nameof(box));
        }

        GetIntrinsic(box, out minContent, out maxContent);
    }

    // The sizes of an orthogonal flow root as its own content sees them (its inline axis), apart from the ones its parent sees.
    private double[] _minInner = [], _maxInner = [];

    // The orthogonal flow root whose own inline sizes are being computed (its content seen from inside), or -1.
    private int _innerOrthogonal = -1;

    /// <summary>
    /// The min- and max-content sizes of an orthogonal flow root along its own inline axis (CSS Writing Modes 4 §7.3.1; Sizing 3 §5): for a
    /// vertical box in a horizontal grid they are the heights it needs when its lines break at every opportunity or never, which is what the
    /// rows it sits in contribute. They are not the widths it presents to its parent.
    /// </summary>
    private void GetOrthogonalInner(Box box, out double min, out double max)
    {
        if (_minInner.Length < _minContent.Length)
        {
            _minInner = new double[_minContent.Length];
            _maxInner = new double[_minContent.Length];
            Array.Fill(_minInner, double.NaN);
            Array.Fill(_maxInner, double.NaN);
        }

        if (double.IsNaN(_minInner[box.Index]))
        {
            double outerMin = _minContent[box.Index], outerMax = _maxContent[box.Index];
            int saved = _innerOrthogonal;
            _innerOrthogonal = box.Index;
            _minContent[box.Index] = double.NaN;
            ComputeIntrinsic(box);
            _innerOrthogonal = saved;
            _minInner[box.Index] = _minContent[box.Index];
            _maxInner[box.Index] = _maxContent[box.Index];
            _minContent[box.Index] = outerMin;
            _maxContent[box.Index] = outerMax;
        }

        min = _minInner[box.Index];
        max = _maxInner[box.Index];
    }

    private void GetIntrinsic(Box box, out double min, out double max)
    {
        if (box.Values.OwnFrame == box.Values.Frame && _boxes.IsFlowRootBox(box.Index))
        {
            // Sized from inside (the nested run of a flow root): its content's own inline sizes, not the width it presents outside.
            if (_minInner.Length < _minContent.Length)
            {
                _minInner = new double[_minContent.Length];
                _maxInner = new double[_minContent.Length];
                Array.Fill(_minInner, double.NaN);
                Array.Fill(_maxInner, double.NaN);
            }

            if (double.IsNaN(_minInner[box.Index]))
            {
                double outerMin = _minContent[box.Index], outerMax = _maxContent[box.Index];
                _minContent[box.Index] = double.NaN;
                ComputeIntrinsic(box);
                _minInner[box.Index] = _minContent[box.Index];
                _maxInner[box.Index] = _maxContent[box.Index];
                _minContent[box.Index] = outerMin;
                _maxContent[box.Index] = outerMax;
            }

            min = _minInner[box.Index];
            max = _maxInner[box.Index];
            return;
        }

        if (double.IsNaN(_minContent[box.Index]))
        {
            ComputeIntrinsic(box);
        }

        min = _minContent[box.Index];
        max = _maxContent[box.Index];
    }

    private static bool IsFlowChild(Box c) =>
        c.Kind is BoxKind.Container or BoxKind.Replaced && ((c.Flags & (BoxTraits.OutOfFlow | BoxTraits.OutsideMarker)) == 0 || IsFloat(c));

    private static bool IsFloat(Box c) =>
        c.Kind is BoxKind.Container or BoxKind.Replaced && (c.Flags & BoxTraits.OutOfFlow) != 0 && c.Values.Floating != FloatKind.None;

    /// <summary>Adds a child's contribution to its parent's running sizes (CSS Sizing 3 §5.1 for blocks, §5.2 for floats).</summary>
    private static void Merge(ref IntrinsicFrame parent, Box child, double minC, double maxC)
    {
        if (child.Values.Clear != ClearKind.None)
        {
            parent.Max = Math.Max(parent.Max, parent.FloatRun);
            parent.FloatRun = 0;
        }

        parent.Min = Math.Max(parent.Min, minC);
        if (IsFloat(child))
        {
            parent.FloatRun += maxC;
        }
        else
        {
            parent.Max = Math.Max(parent.Max, maxC);
        }
    }

    private void PushIntrinsic(Box b)
    {
        if (_isp == _istack.Length)
        {
            Array.Resize(ref _istack, _istack.Length * 2);
        }

        _istack[_isp++] = new IntrinsicFrame { Box = b.Index, Next = b.FirstChild.IsNull ? -1 : b.FirstChild.Index, Flex = FlexIntrinsicKind(b, out int balLines, out double mainLimit), Gap = FlexIntrinsicGap(b), Lines = balLines, BalStart = _ibalTop, MainLimit = mainLimit, CrossGap = FlexIntrinsicCrossGap(b) };
    }

    /// <summary>Post-order walk with an explicit stack, so the depth of the tree never reaches the call stack.</summary>
    private void ComputeIntrinsic(Box root)
    {
        _relay.Enter();
        try
        {
            if (StackRelay.HasRoom)
            {
                ComputeIntrinsicHere(root);
            }
            else
            {
                ComputeIntrinsicFurther(root);
            }
        }
        finally
        {
            _relay.Leave();
        }
    }

    private void ComputeIntrinsicFurther(Box root)
    {
        if (!_relay.TryRun(() => ComputeIntrinsicHere(root)))
        {
            _minContent[root.Index] = _maxContent[root.Index] = 0;
            ReportStackLimit();
        }
    }

    private void ComputeIntrinsicHere(Box root)
    {
        if (root.Kind == BoxKind.Container && root.Values.IsFlowRoot && root.Index != _innerOrthogonal && (root.Values.Frame == FlowFrame.HorizontalTb) != (root.Values.OwnFrame == FlowFrame.HorizontalTb) && IsFlowRootContext(root.Context))
        {
            // An orthogonal flow root is as wide as its content is tall (CSS Writing Modes 4 §7.3.1), whatever the room it is given.
            ref readonly ComputedValues rv = ref root.Values;
            Fragment under = _out.Count == 0 ? default : _out.Root;
            // Its line length is the block size of the box it sits in when that is a length (§7.3.1: the available space in the orthogonal
            // flow is the containing block's block size), so text in a fixed-width vertical parent wraps at that width.
            // CSS Sizing 3 §5.2.1: a percentage padding or margin counts as zero in an intrinsic contribution, so it is resolved against 0, not
            // against the line length the nested run happens to use.
            double lineBasis = double.NaN;
            Box lineCb = root.Parent;
            while (!lineCb.IsNull && (lineCb.IsAnonymous || lineCb.Kind == BoxKind.Inline))
            {
                lineCb = lineCb.Parent;
            }

            if (!lineCb.IsNull && !lineCb.Values.HasSizeContainment && DefiniteContentHeight(lineCb, 0, out double lineDh))
            {
                lineBasis = lineDh;
            }

            MeasureFlowRoot(root, under, in rv, double.NaN, lineBasis, PlainPadding(in rv), PlainPaddingV(in rv), double.NaN, double.NaN, out double fw, out _, double.NaN, 0);
            _minContent[root.Index] = _maxContent[root.Index] = double.IsFinite(fw) ? Math.Max(0, fw) : 0;
            return;
        }

        EnterItem(root.Index);
        int baseSp = _isp;
        if (!NeedsDescent(root))
        {
            LeafIntrinsic(root);
            return;
        }

        PushIntrinsic(root);
        while (_isp > baseSp)
        {
            if ((++_counter & 255) == 0)
            {
                _token.ThrowIfCancellationRequested();
            }

            int top = _isp - 1;
            int ci = _istack[top].Next;
            if (ci >= 0)
            {
                Box c = _boxes.Make(ci);
                _istack[top].Next = c.NextSibling.IsNull ? -1 : c.NextSibling.Index;
                bool flexParent = _istack[top].Flex != 0;
                if (!(flexParent ? IsFlexItemBox(c) : IsFlowChild(c)))
                {
                    continue;
                }

                if (double.IsNaN(_minContent[ci]))
                {
                    if (c.Kind == BoxKind.Container && c.Values.IsFlowRoot && (c.Values.Frame == FlowFrame.HorizontalTb) != (c.Values.OwnFrame == FlowFrame.HorizontalTb) && IsFlowRootContext(c.Context))
                    {
                        // An orthogonal child is measured by a nested run of its own, not walked as part of this box's content.
                        ComputeIntrinsic(c);
                    }
                    else if (NeedsDescent(c))
                    {
                        PushIntrinsic(c);
                        continue;
                    }
                    else
                    {
                        LeafIntrinsic(c);
                    }
                }

                Contribution(c, out double a, out double b);
                if (flexParent)
                {
                    MergeFlex(ref _istack[top], c, a, b);
                }
                else if (c.Values.ColumnSpan == ColumnSpanKind.All && c.Kind == BoxKind.Container && c.Level == BoxLevel.Block && _boxes.Make(_istack[top].Box).Values.IsMulticol)
                {
                    // Multicol 1 section 6.1: a spanner is outside the columns, so its width is a floor for the container, not part of the columns' content.
                    _istack[top].SpanMin = Math.Max(_istack[top].SpanMin, a);
                    _istack[top].SpanMax = Math.Max(_istack[top].SpanMax, b);
                }
                else
                {
                    Merge(ref _istack[top], c, a, b);
                }

                continue;
            }

            IntrinsicFrame done = _istack[top];
            if (done.Flex != 0)
            {
                FinishFlexIntrinsic(ref done);
            }

            double dmin = Math.Max(0, done.Min), dmax = Math.Max(0, Math.Max(done.Max, done.FloatRun));
            MulticolIntrinsic(_boxes.Make(done.Box), ref dmin, ref dmax, done.SpanMin, done.SpanMax);
            _minContent[done.Box] = dmin;
            _maxContent[done.Box] = dmax;
            _isp--;
            if (_isp > baseSp)
            {
                Box d = _boxes.Make(done.Box);
                Contribution(d, out double a, out double b);
                if (_istack[_isp - 1].Flex != 0)
                {
                    MergeFlex(ref _istack[_isp - 1], d, a, b);
                }
                else if (d.Values.ColumnSpan == ColumnSpanKind.All && _boxes.Make(_istack[_isp - 1].Box).Values.IsMulticol && d.Kind == BoxKind.Container && d.Level == BoxLevel.Block)
                {
                    ref IntrinsicFrame mf = ref _istack[_isp - 1];
                    mf.SpanMin = Math.Max(mf.SpanMin, a);
                    mf.SpanMax = Math.Max(mf.SpanMax, b);
                }
                else
                {
                    Merge(ref _istack[_isp - 1], d, a, b);
                }
            }
        }
    }

    private static bool NeedsDescent(Box b) => b.Kind == BoxKind.Container && !b.Values.HasInlineSizeContainment && b.ChildLayout == ChildLayout.Block && b.Context is not (FormattingContext.Grid or FormattingContext.Table);

    /// <summary>
    /// CSS Sizing 3 §5.2.1 and CSS2 §10.5: the content height of a box when it is definite without laying anything out: a length, or a
    /// percentage of a containing block whose height is definite in the same way (the initial containing block at the top).
    /// </summary>
    /// <summary>
    /// Quirks §3.5: for a box with a percentage height, the nearest ancestor block container that has a height other than <c>auto</c>
    /// (or is positioned absolutely, or is not a block container), skipping the others. A null box stands for the initial containing block.
    /// </summary>
    private static Box QuirkPercentContainingBlock(Box start, out bool indefinite)
    {
        Box p = start;
        indefinite = false;
        int guard = 0;
        while (!p.IsNull && guard++ < 4096)
        {
            if (p.IsAnonymous || p.Kind == BoxKind.Inline)
            {
                p = p.Parent;
                continue;
            }

            if (p.Context == FormattingContext.TableCell && p.Index != start.Index)
            {
                // Quirks §3.5 leaves what a table cell offers to the user agent: nothing, past a box that only passed it on.
                indefinite = true;
                return p;
            }

            ref readonly ComputedValues pv = ref p.Values;
            bool blockContainer = p.Context is FormattingContext.Block or FormattingContext.FlowRoot;
            if (pv.Height.Kind != LengthKind.Auto || pv.Position is PositionKind.Absolute or PositionKind.Fixed || !blockContainer || KeepsPercentagesInside(in pv))
            {
                return p;
            }

            p = p.Parent;
        }

        return p;
    }

    // The parts of a range input sit inside it, out of the page's sight: a percentage height among them resolves against the parts around it
    // and ends at the input, even one with an auto height (measured from Chrome 156). Passing the input would make its own track, and so
    // the input, as high as the viewport.
    private static bool KeepsPercentagesInside(in ComputedValues v) => v.Control == OneRender.Forms.ControlKind.Range;

    private bool QuirkAppliesTo(in ComputedValues v) =>
        _quirks && v.Height.Kind == LengthKind.Percent && (v.Position is PositionKind.Static or PositionKind.Relative or PositionKind.Sticky);

    // The width a percentage block size of an orthogonal flow root resolves against: that of its containing block, when that is a length.
    private bool OrthogonalPercentBasis(Box b, int depth, out double basis)
    {
        basis = double.NaN;
        if (b.Values.Position == PositionKind.Fixed)
        {
            basis = _icbW;
            return double.IsFinite(basis);
        }

        Box p = b.Parent;
        if (b.Values.Position == PositionKind.Absolute)
        {
            while (!p.IsNull && p.Values.Position == PositionKind.Static)
            {
                p = p.Parent;
            }
        }
        else
        {
            while (!p.IsNull && (p.IsAnonymous || p.Kind == BoxKind.Inline))
            {
                p = p.Parent;
            }
        }

        if (p.IsNull)
        {
            basis = _icbW;
            return double.IsFinite(basis);
        }

        if (!DefiniteContentWidth(p, depth + 1, out double cw))
        {
            return false;
        }

        basis = b.Values.Position == PositionKind.Absolute ? cw + PlainPaddingH(in p.Values) : cw;
        return double.IsFinite(basis);
    }

    private bool DefiniteContentHeight(Box b, int depth, out double content, Length? asked = null)
    {
        content = double.NaN;
        if (depth > 64 || b.IsNull)
        {
            return false;
        }

        ref readonly ComputedValues v = ref b.Values;
        // The minimum or maximum block size resolves against the same basis as the block size itself.
        Length size = asked ?? v.Height;
        double padT = 0, padB = 0;
        if (v.PaddingTop.Kind != LengthKind.Px || v.PaddingBottom.Kind != LengthKind.Px)
        {
            // A percentage padding resolves against the containing block's width (CSS2 §8.4), known only through a chain of lengths.
            if (!ParentContentWidth(b, out double pw))
            {
                return false;
            }

            padT = BlockPad(v.PaddingTop, pw);
            padB = BlockPad(v.PaddingBottom, pw);
        }
        else
        {
            padT = BlockPad(v.PaddingTop, 0);
            padB = BlockPad(v.PaddingBottom, 0);
        }

        double h;
        if (size.Kind == LengthKind.Px)
        {
            h = size.Value;
        }
        else if (size.Kind == LengthKind.Percent && _boxes.IsFlowRootBox(b.Index) && OrthogonalPercentBasis(b, depth, out double orthoBasis))
        {
            // CSS Writing Modes 4 §7.3.1: the block size of an orthogonal root is its physical width, so a percentage on it resolves against
            // the containing block's width, not its height.
            h = size.Resolve(orthoBasis);
        }
        else if (size.Kind == LengthKind.Percent || StretchedByInsets(in v))
        {
            double basis;
            if (v.Position == PositionKind.Fixed)
            {
                basis = _icbH;
            }
            else if (v.Position == PositionKind.Absolute)
            {
                Box anc = b.Parent;
                while (!anc.IsNull && anc.Values.Position == PositionKind.Static)
                {
                    anc = anc.Parent;
                }

                if (anc.IsNull)
                {
                    basis = _icbH;
                }
                else if (DefiniteContentHeight(anc, depth + 1, out double ac))
                {
                    ref readonly ComputedValues av = ref anc.Values;
                    if (!VerticalPadding(anc, out double ancPad))
                    {
                        return false;
                    }

                    basis = ac + ancPad;
                }
                else
                {
                    return false;
                }
            }
            else
            {
                Box p = b.Parent;
                while (!p.IsNull && (p.IsAnonymous || p.Kind == BoxKind.Inline))
                {
                    p = p.Parent;
                }

                if (QuirkAppliesTo(in v))
                {
                    p = QuirkPercentContainingBlock(b.Parent, out bool quirkIndefinite);
                    if (quirkIndefinite)
                    {
                        return false;
                    }
                }

                if (b.Index < _gridRowLength.Length && double.IsFinite(_gridRowLength[b.Index]))
                {
                    basis = _gridRowLength[b.Index];
                }
                else if (p.IsNull)
                {
                    basis = _icbH;
                }
                else if (!p.Values.HasSizeContainment && DefiniteContentHeight(p, depth + 1, out double pc))
                {
                    basis = pc;
                }
                else
                {
                    return false;
                }
            }

            if (!double.IsFinite(basis))
            {
                return false;
            }

            if (size.Kind == LengthKind.Auto)
            {
                // CSS2 §10.6.4: with both insets given, the border box fills what the insets and margins leave, so the content height is definite.
                double room = basis - v.Top.Resolve(basis) - v.Bottom.Resolve(basis) - (v.MarginTop.IsPx ? v.MarginTop.Value : 0) - (v.MarginBottom.IsPx ? v.MarginBottom.Value : 0);
                content = Math.Max(0, room - v.BorderTopWidth - v.BorderBottomWidth - padT - padB);
                return true;
            }

            h = size.Resolve(basis);
        }
        else if (size.Kind == LengthKind.Auto && b.Index < _gridRowLength.Length && double.IsFinite(_gridRowLength[b.Index]))
        {
            // Grid 2 §6.2: a stretched grid item's block size is definite: its area less margins, borders and padding.
            content = Math.Max(0, _gridRowLength[b.Index] - (v.MarginTop.IsPx ? v.MarginTop.Value : 0) - (v.MarginBottom.IsPx ? v.MarginBottom.Value : 0)
                - v.BorderTopWidth - v.BorderBottomWidth - padT - padB);
            return true;
        }
        else if (size.Kind == LengthKind.Auto && v.AspectRatio > 0 && !v.IsScrollContainer && DefiniteContentWidth(b, 0, out double cw)
            && v.PaddingLeft.Kind == LengthKind.Px && v.PaddingRight.Kind == LengthKind.Px)
        {
            // CSS Sizing 4 §5.1: a block size that follows from the preferred aspect ratio and a definite inline size is definite.
            double phr = v.BorderLeftWidth + v.BorderRightWidth + PlainPaddingH(in v);
            double pvr = v.BorderTopWidth + v.BorderBottomWidth + padT + padB;
            bool ratioBox = v.BoxSizing == BoxSizingKind.BorderBox && !v.AspectRatioAuto;
            content = Math.Max(0, ratioBox ? (cw + phr) / v.AspectRatio - pvr : cw / v.AspectRatio);
            return true;
        }
        else if (size.Kind == LengthKind.Auto && StretchedFlexItemHeight(b, depth, in v, padT + padB, out content))
        {
            return true;
        }
        else
        {
            return false;
        }

        content = v.BoxSizing == BoxSizingKind.BorderBox
            ? Math.Max(0, h - v.BorderTopWidth - v.BorderBottomWidth - padT - padB)
            : Math.Max(0, h);
        return true;
    }

    /// <summary>The top and bottom padding of a box, percentages resolved against the width of its containing block when that is known.</summary>
    private bool VerticalPadding(Box b, out double total)
    {
        ref readonly ComputedValues v = ref b.Values;
        total = 0;
        double basis = 0;
        if ((v.PaddingTop.Kind != LengthKind.Px || v.PaddingBottom.Kind != LengthKind.Px) && !ParentContentWidth(b, out basis))
        {
            return false;
        }

        total = BlockPad(v.PaddingTop, basis) + BlockPad(v.PaddingBottom, basis);
        return true;
    }

    /// <summary>The content width of the containing block of <paramref name="b"/> when it follows from lengths alone (a px width, or a percentage of such a width).</summary>
    private bool ParentContentWidth(Box b, out double width, int depth = 0)
    {
        width = double.NaN;
        Box p = b.Parent;
        while (!p.IsNull && (p.IsAnonymous || p.Kind == BoxKind.Inline))
        {
            p = p.Parent;
        }

        return DefiniteContentWidth(p, depth, out width);
    }

    private bool DefiniteContentWidth(Box p, int depth, out double width)
    {
        width = double.NaN;
        if (depth > 64)
        {
            return false;
        }

        if (p.IsNull)
        {
            width = _icbW;
            return double.IsFinite(width);
        }

        ref readonly ComputedValues v = ref p.Values;
        double outer;
        if (v.Width.Kind == LengthKind.Px)
        {
            outer = v.Width.Value;
        }
        else if (v.Width.Kind == LengthKind.Percent && ParentContentWidth(p, out double pw, depth + 1))
        {
            outer = v.Width.Resolve(pw);
        }
        else
        {
            return false;
        }

        if (v.BoxSizing == BoxSizingKind.BorderBox)
        {
            outer -= v.BorderLeftWidth + v.BorderRightWidth + PlainPaddingH(in v);
        }

        width = Math.Max(0, outer);
        return true;
    }

    /// <summary>
    /// Flexbox §9.4 step 11 and §9.8: the item of a single-line row container with a definite height is stretched to it, and a stretched item
    /// counts as definite, so its percentage-height children resolve against what is left of that height.
    /// </summary>
    private bool StretchedFlexItemHeight(Box b, int depth, in ComputedValues v, double padding, out double content)
    {
        content = double.NaN;
        Box p = b.Parent;
        if (p.IsNull || p.Kind != BoxKind.Container || p.Context != FormattingContext.Flex || (b.Flags & BoxTraits.OutOfFlow) != 0)
        {
            return false;
        }

        ref readonly ComputedValues pv = ref p.Values;
        AlignKind a = v.AlignSelf == AlignKind.Auto ? pv.AlignItems : v.AlignSelf;
        if (pv.FlexDirection is not (FlexDirectionKind.Row or FlexDirectionKind.RowReverse) || pv.FlexWrap != FlexWrapKind.NoWrap
            || a is not (AlignKind.Normal or AlignKind.Stretch) || v.MarginTop.Kind != LengthKind.Px || v.MarginBottom.Kind != LengthKind.Px
            || !DefiniteContentHeight(p, depth + 1, out double pc))
        {
            return false;
        }

        content = Math.Max(0, pc - v.MarginTop.Value - v.MarginBottom.Value - v.BorderTopWidth - v.BorderBottomWidth - padding);
        return true;
    }

    /// <summary>An absolutely positioned box with an auto height and both vertical insets given (CSS2 §10.6.4).</summary>
    private static bool StretchedByInsets(in ComputedValues v) =>
        v.Height.Kind == LengthKind.Auto && v.Position is PositionKind.Absolute or PositionKind.Fixed
        && v.Top.Kind is LengthKind.Px or LengthKind.Percent && v.Bottom.Kind is LengthKind.Px or LengthKind.Percent
        && v.MarginTop.Kind is LengthKind.Px or LengthKind.Auto && v.MarginBottom.Kind is LengthKind.Px or LengthKind.Auto;

    // CSS Sizing 4 §5: a text field or textarea whose width is an intrinsic keyword is as wide as the text it holds, not as its default widget.
    private static bool ShowsTextForIntrinsicWidth(in ComputedValues v) =>
        v.Width.Kind is LengthKind.MinContent or LengthKind.MaxContent or LengthKind.FitContent
        && v.Control is Forms.ControlKind.TextField or Forms.ControlKind.Password or Forms.ControlKind.TextArea;

    // CSS Sizing 4 §5.2: the contain-intrinsic size of a contained box, which after auto is the last remembered one while it skips.
    private static double ContainIntrinsic(Box box, in ComputedValues v, bool width) =>
        box.Tree?.Remembered?.Of(box, in v, width) ?? (width ? v.ContainIntrinsicWidth : v.ContainIntrinsicHeight);

    private void LeafIntrinsic(Box b)
    {
        double min = 0, max = 0;
        if (b.Kind == BoxKind.Container && b.Values.HasInlineSizeContainment)
        {
            // CSS Containment 2 §3.1 and CSS Sizing 4 §6: a box with size containment sizes as if it had no content; its width is
            // contain-intrinsic-width, or 0 for none.
            double cw = ContainIntrinsic(b, in b.Values, width: true);
            double cmin = double.IsNaN(cw) ? 0 : cw, cmax = cmin;
            // A multi-column container with no content still has its columns and gaps (Multicol 1 §3). An explicit intrinsic size is that
            // of the whole content box, columns included (CSS Sizing 4 §5.2).
            if (double.IsNaN(cw))
            {
                MulticolIntrinsic(b, ref cmin, ref cmax);
            }

            if (b.Values.Frame == FlowFrame.HorizontalTb && double.IsNaN(cw) && ContainedGridExtent(b, columns: true) is var gw && !double.IsNaN(gw))
            {
                cmin = cmax = gw;
            }

            _minContent[b.Index] = cmin;
            _maxContent[b.Index] = cmax;
            return;
        }

        if (b.Kind == BoxKind.Container && b.Context == FormattingContext.Grid && GridIntrinsicSizes(b, out min, out max))
        {
            _minContent[b.Index] = min;
            _maxContent[b.Index] = max;
            return;
        }

        if (b.Kind == BoxKind.Container && b.Context == FormattingContext.Table && TableIntrinsicSizes(b, out min, out max))
        {
            _minContent[b.Index] = min;
            _maxContent[b.Index] = max;
            return;
        }

        if (b.Kind == BoxKind.Container && !double.IsNaN(b.Values.ControlWidth) && !ShowsTextForIntrinsicWidth(in b.Values))
        {
            // A form control behaves as a replaced element: its widget width is its max-content, and also its min-content unless
            // its width is a percentage (CSS Sizing 3 §5.2.2). The text it shows is clipped, so it adds nothing.
            max = b.Values.ControlWidth;
            min = b.Values.Width.IsPercentage ? 0 : max;
            _minContent[b.Index] = min;
            _maxContent[b.Index] = max;
            return;
        }

        if (b.Kind == BoxKind.Replaced)
        {
            ref readonly ComputedValues v = ref b.Values;
            double ph = PlainPadding(in v);
            double basisH = ReplacedBasisHeight(b);
            if (v.Height.Kind == LengthKind.Percent || v.MaxHeight.Kind == LengthKind.Percent)
            {
                NotePercentBasis(b.Index, basisH);
                if (b.Parent is { IsNull: false, Context: FormattingContext.Grid } grid)
                {
                    // A grid item's basis is its row from the layout before, so the grid's own height says whether that still holds.
                    NotePercentBasis(grid.Index, PercentBasisSignature(grid));
                }
            }

            double pvPlain = v.BorderTopWidth + v.BorderBottomWidth + (v.PaddingTop.IsPx ? Math.Max(0, v.PaddingTop.Value) : 0) + (v.PaddingBottom.IsPx ? Math.Max(0, v.PaddingBottom.Value) : 0);
            ReplacedContentSize(b, in v, double.NaN, basisH, ph, pvPlain, double.NaN, out double w, out _);
            if (v.Width.Kind == LengthKind.Auto && v.Height.Kind == LengthKind.Auto && v.MinWidth.Kind == LengthKind.Auto && v.MaxWidth.Kind == LengthKind.None && StretchedFlexItemHeight(b, 0, in v, pvPlain, out double stretchedH))
            {
                // Flexbox §9.8: a stretched item's cross size is definite, so its natural ratio carries it to the width the container measures.
                double nr = v.AspectRatio > 0 ? v.AspectRatio : NaturalRatioOf(b);
                if (nr > 0 && double.IsFinite(stretchedH))
                {
                    w = stretchedH * nr;
                }
            }

            // A size that did not come out finite must not poison every container that sums or maximizes over this box.
            min = max = double.IsFinite(w) ? Math.Max(0, w) : 0;
            if (max == 0 && v.Width.IsPercentage && double.IsNaN(b.Node.NaturalWidth) && v.OwnFrame == v.Frame && !v.HasSizeContainment)
            {
                // A percentage width cannot be resolved while the container's width is being found, so the box counts as auto, and an auto
                // width with only a ratio takes the 300 px default object width (CSS2 section 10.3.2, CSS Sizing 3 section 5.2.2).
                max = 300;
            }
            if (v.Width.IsPercentage || (v.MaxWidth.IsPercentage && v.Width.Kind == LengthKind.Auto && v.OwnFrame == v.Frame))
            {
                // CSS Sizing 3 §5.2.2: a percentage width or maximum width on a replaced box is zero for its min-content contribution.
                min = 0;
            }
        }
        else if (b.Kind == BoxKind.Container && b.ChildLayout == ChildLayout.Inline)
        {
            MeasureInline(b, out min, out max);
            if (double.IsNaN(min) || min < 0)
            {
                min = 0;
            }

            if (double.IsNaN(max) || max < min)
            {
                max = min;
            }
        }

        MulticolIntrinsic(b, ref min, ref max);
        if (_sbOn && b.Values.Control == Forms.ControlKind.TextArea && b.Values.IsScrollContainer && ShowsTextForIntrinsicWidth(in b.Values))
        {
            // A textarea keeps room for its vertical bar whether or not one shows, so a width as wide as its text includes it.
            min += Forms.FormMetrics.ScrollbarWidth;
            max += Forms.FormMetrics.ScrollbarWidth;
        }

        _minContent[b.Index] = min;
        _maxContent[b.Index] = max;
    }

    // The widths of inline content that holds only text and inline boxes follow from its characters and styles alone. They are kept until
    // the box changes: the sizes of the box around them are dropped again when a grid gives its item a height, and each scrollbar pass
    // starts over.
    private double[] _textMin = [], _textMax = [];

    private void MeasureInline(Box b, out double min, out double max)
    {
        if (!double.IsNaN(_textMin[b.Index]))
        {
            min = _textMin[b.Index];
            max = _textMax[b.Index];
            return;
        }

        _inline.Measure(b, _fonts, out min, out max);
        if (_inline is InlineLayoutEngine { MeasuredTextOnly: true })
        {
            _textMin[b.Index] = min;
            _textMax[b.Index] = max;
        }
    }

    // A scroll container's intrinsic contribution includes its gutters (CSS Overflow 4 §3): the room `overflow: scroll` or
    // `scrollbar-gutter: stable` keeps, and the bar of a box whose content overflowed in the pass before.
    private double FixedPadding(int box, in ComputedValues v) => PlainPadding(in v) + GutterWidth(box, in v);

    // The width of the box's vertical gutters under the bars it has now: a bar that came from the content overflowing is known from
    // the pass before, and layout runs again when it changes.
    private double GutterWidth(int box, in ComputedValues v)
    {
        if (!_sbOn)
        {
            return 0;
        }

        ScrollbarBits.GuttersOf(_boxes, box, in v, out double left, out double right, out _);
        return left + right;
    }

    private static double PlainPaddingH(in ComputedValues v) =>
        (v.PaddingLeft.IsPx ? Math.Max(0, v.PaddingLeft.Value) : 0) + (v.PaddingRight.IsPx ? Math.Max(0, v.PaddingRight.Value) : 0);

    private static double PlainPaddingV(in ComputedValues v) => IgnoresPadding(in v) ? v.BorderTopWidth + v.BorderBottomWidth :
        (v.PaddingTop.IsPx ? Math.Max(0, v.PaddingTop.Value) : 0) + (v.PaddingBottom.IsPx ? Math.Max(0, v.PaddingBottom.Value) : 0)
        + v.BorderTopWidth + v.BorderBottomWidth;

    // CSS2 section 17.6.2: a collapsing table has no padding.
    private static bool IgnoresPadding(in ComputedValues v) => v.BorderCollapse == BorderCollapseKind.Collapse && v.Display.Inside == InnerDisplay.Table;

    private static double PlainPadding(in ComputedValues v) => IgnoresPadding(in v) ? v.BorderLeftWidth + v.BorderRightWidth :
        (v.PaddingLeft.IsPx ? Math.Max(0, v.PaddingLeft.Value) : 0)
        + (v.PaddingRight.IsPx ? Math.Max(0, v.PaddingRight.Value) : 0)
        + v.BorderLeftWidth + v.BorderRightWidth;

    /// <summary>
    /// CSS Sizing 4 §5.1 and §5.2: a definite block size, and a minimum or maximum block size, reach the inline axis through the preferred
    /// aspect ratio. <paramref name="a"/> and <paramref name="b"/> are the content-box min-content and max-content widths to adjust.
    /// </summary>
    private void RatioContribution(Box c, in ComputedValues v, double ph, bool widthAuto, ref double a, ref double b)
    {
        if (!(v.AspectRatio > 0 && c.Kind == BoxKind.Container))
        {
            return;
        }

        if (HasPercentHeights(in v))
        {
            NotePercentBasis(c.Index, PercentBasisSignature(c));
        }

        bool borderBox = v.BoxSizing == BoxSizingKind.BorderBox;
            // CSS Sizing 4 §5.1 and §5.2: a definite block size, and a minimum or maximum block size, reach the inline axis through the preferred
            // aspect ratio (a plain ratio sizes the border box, `auto` the content box).
        double pv = v.BorderTopWidth + v.BorderBottomWidth + BlockPad(v.PaddingTop, 0) + BlockPad(v.PaddingBottom, 0);
        bool box = borderBox && !v.AspectRatioAuto;
        double ratio = v.AspectRatio;
        double ToW(double h) => box ? Math.Max(0, (h + pv) * ratio - ph) : Math.Max(0, h * ratio);
        double Content(double len) => Math.Max(0, borderBox ? len - pv : len);
        double definiteH = double.NaN;
        if (v.Height.Kind == LengthKind.Px)
        {
            definiteH = Content(v.Height.Value);
        }
        else if (v.Height.Kind == LengthKind.Percent && DefiniteContentHeight(c, 0, out double percentH))
        {
            // CSS Sizing 3 §5.2.1: a percentage that resolves against a definite containing block is a definite block size here too.
            definiteH = percentH;
        }

        if (widthAuto && !double.IsNaN(definiteH))
        {
            double rw = ToW(definiteH);
            if (v.IsScrollContainer)
            {
                // A scroll container has no automatic minimum size: its min-content contribution does not hold the ratio width up.
                a = 0;
                b = rw;
            }
            else
            {
                // CSS Sizing 4 §5.2: the automatic minimum size (min-width: auto) is the content's min-content size.
                a = b = v.MinWidth.Kind == LengthKind.CalcSize ? rw : Math.Max(rw, a);
            }
        }

        double limit = double.NaN;
        if (v.MaxHeight.IsPx || (v.MaxHeight.Kind == LengthKind.Percent && DefiniteContentHeight(c, 0, out limit, v.MaxHeight)))
        {
            double mx = ToW(v.MaxHeight.IsPx ? Content(v.MaxHeight.Value) : limit);
            a = Math.Min(a, mx);
            b = Math.Min(b, mx);
        }

        if ((v.MinHeight.IsPx && v.MinHeight.Value > 0) || (v.MinHeight.Kind == LengthKind.Percent && DefiniteContentHeight(c, 0, out limit, v.MinHeight)))
        {
            double mn = ToW(v.MinHeight.IsPx ? Content(v.MinHeight.Value) : limit);
            a = Math.Max(a, mn);
            b = Math.Max(b, mn);
        }
    }

    // The height the percentage heights of a replaced box resolve against while its content sizes are measured, NaN when indefinite.
    private double ReplacedBasisHeight(Box b)
    {
        ref readonly ComputedValues v = ref b.Values;
        // CSS Sizing 3 §5.2.1: a percentage height resolves against a containing block whose height is definite (a specified length).
        double basisH = double.NaN;
        Box cb = b.Parent;
        while (!cb.IsNull && (cb.IsAnonymous || cb.Kind == BoxKind.Inline))
        {
            cb = cb.Parent;
        }

        if (QuirkAppliesTo(in v))
        {
            cb = QuirkPercentContainingBlock(b.Parent, out bool quirkIndefinite);
            if (quirkIndefinite)
            {
                cb = default;
            }
        }

        if (b.Index < _gridRowLength.Length && double.IsFinite(_gridRowLength[b.Index]) && v.Height.Kind == LengthKind.Percent)
        {
            basisH = _gridRowLength[b.Index];
        }
        else if (!cb.IsNull && !cb.Values.HasSizeContainment && cb.Context != FormattingContext.TableCell && DefiniteContentHeight(cb, 0, out double dh))
        {
            basisH = dh;
        }

        if (double.IsNaN(basisH) && v.Height.Kind == LengthKind.Auto && v.MaxHeight.Kind == LengthKind.Percent && !cb.IsNull && !cb.Values.HasSizeContainment
            && cb.Values.Height.Kind == LengthKind.Auto && cb.Values.PaddingTop.IsPx && cb.Values.PaddingBottom.IsPx
            && (cb.Values.MaxHeight.Kind == LengthKind.Px || cb.Values.MaxHeight.Kind == LengthKind.Percent) && cb.Values.BoxSizing == BoxSizingKind.ContentBox)
        {
            // CSS Sizing 3 §5.2.1: a percentage max-height of a replaced element has the container's used height as its basis, and
            // the used height of a container with an auto height and a definite max-height never exceeds that maximum, so the maximum
            // is the cap the ratio carries into the width.
            double cap = double.NaN;
            if (cb.Values.MaxHeight.Kind == LengthKind.Px)
            {
                cap = cb.Values.MaxHeight.Value;
            }
            else
            {
                Box up = cb.Parent;
                while (!up.IsNull && (up.IsAnonymous || up.Kind == BoxKind.Inline))
                {
                    up = up.Parent;
                }

                if (!up.IsNull && !up.Values.HasSizeContainment && DefiniteContentHeight(up, 0, out double upH))
                {
                    cap = cb.Values.MaxHeight.Resolve(upH);
                }
            }

            if (double.IsFinite(cap))
            {
                basisH = cap;
            }
        }

        return basisH;
    }

    // The boxes whose content sizes depend on a height around them (a replaced box with a percentage height, a box whose preferred
    // ratio turns a height into a width), and the height each was last measured with. A change around such a box (a height given to
    // an ancestor) can change its width contribution without touching the box, so the basis is compared again before
    // cached content sizes are used in a later layout.
    private double[] _percentBasis = [];
    private int[] _percentBoxes = [];
    private int _percentCount;

    private void NotePercentBasis(int box, double basis)
    {
        if (box >= _percentBasis.Length)
        {
            int had = _percentBasis.Length;
            Array.Resize(ref _percentBasis, Math.Max(box + 1, _minContent.Length));
            Array.Fill(_percentBasis, double.NegativeInfinity, had, _percentBasis.Length - had);
        }

        if (double.IsNegativeInfinity(_percentBasis[box]))
        {
            if (_percentCount == _percentBoxes.Length)
            {
                Array.Resize(ref _percentBoxes, Math.Max(8, _percentCount * 2));
            }

            _percentBoxes[_percentCount++] = box;
        }

        _percentBasis[box] = basis;
    }

    private void ForgetPercentBases()
    {
        for (int i = 0; i < _percentCount; i++)
        {
            _percentBasis[_percentBoxes[i]] = double.NegativeInfinity;
        }

        _percentCount = 0;
    }

    private static bool HasPercentHeights(in ComputedValues v) =>
        v.Height.Kind == LengthKind.Percent || v.MinHeight.Kind == LengthKind.Percent || v.MaxHeight.Kind == LengthKind.Percent;

    // What the content sizes of a noted box depend on: the basis of its own percentage heights, else its own definite height.
    private double PercentBasisSignature(Box b)
    {
        if (b.Kind == BoxKind.Replaced)
        {
            return ReplacedBasisHeight(b);
        }

        return DefiniteContentHeight(b, 0, out double height, HasPercentHeights(in b.Values) ? new Length(LengthKind.Percent, 100) : null) ? height : double.NaN;
    }

    // Whether a height that noted content sizes depend on changed. A relayout of the changed subtree alone would keep those sizes.
    private bool AnyPercentSizeStale(int boxCount)
    {
        for (int i = 0; i < _percentCount; i++)
        {
            if (IsPercentSizeStale(_percentBoxes[i], boxCount))
            {
                return true;
            }
        }

        return false;
    }

    private bool IsPercentSizeStale(int box, int boxCount)
    {
        if (box >= boxCount)
        {
            return false;
        }

        Box b = _boxes.Make(box);
        return PercentBasisChanged(b)
            || (b.Kind == BoxKind.Replaced && b.Parent is { IsNull: false, Context: FormattingContext.Grid } grid
                && grid.Index < _percentBasis.Length && !double.IsNegativeInfinity(_percentBasis[grid.Index]) && PercentBasisChanged(grid));
    }

    private bool PercentBasisChanged(Box b) =>
        BitConverter.DoubleToInt64Bits(PercentBasisSignature(b)) != BitConverter.DoubleToInt64Bits(_percentBasis[b.Index]);

    private void ForgetStalePercentSizes(int boxCount)
    {
        for (int i = 0; i < _percentCount; i++)
        {
            int box = _percentBoxes[i];
            if (!IsPercentSizeStale(box, boxCount))
            {
                continue;
            }

            for (int x = box; x >= 0; x = _boxes.ParentOf(x))
            {
                ForgetIntrinsic(x);
                ForgetRecord(x);
            }
        }
    }

    /// <summary>
    /// CSS Sizing 3 §5.1: a block-level child contributes its own intrinsic size, or its definite width, plus its margin, border
    /// and padding. Percent margins and paddings and auto margins count as zero.
    /// </summary>
    private void Contribution(Box c, out double minC, out double maxC)
    {
        ref readonly ComputedValues v = ref c.Values;
        double a = _minContent[c.Index], b = _maxContent[c.Index];
        double ph = FixedPadding(c.Index, in v);
        bool borderBox = v.BoxSizing == BoxSizingKind.BorderBox;
        // What a given width holds besides the content: padding and border in the border box, and the scrollbar either way.
        double bar = GutterWidth(c.Index, in v);
        double gutters = borderBox ? 0 : bar;
        Length w = v.Width;
        if (v.ControlInnerPadding > 0 && w.IsPercentage)
        {
            // A percentage width leaves nothing of a control's widget to count toward a minimum, its inset included.
            ph -= v.ControlInnerPadding;
        }

        switch (w.Kind)
        {
            case LengthKind.Px:
                a = b = Math.Max(-bar, borderBox ? w.Value - ph : w.Value - gutters);
                break;
            case LengthKind.MinContent:
                b = a;
                break;
            case LengthKind.MaxContent:
                a = b;
                break;
            case LengthKind.CalcSize:
                CalcSizePair(w.CalcSize!, a, b, ph, borderBox, out a, out b);
                break;
            case LengthKind.FitContentPx:
                // CSS Sizing 3 §5.1: fit-content(L) is min(max-content, max(min-content, L)) for both contributions; a percentage argument
                // is cyclic here, so the width counts as auto (the default branch).
                a = b = Math.Min(b, Math.Max(a, Math.Max(0, borderBox ? w.Value - ph : w.Value - gutters)));
                break;
        }

        if (w.Kind is LengthKind.Auto or LengthKind.MinContent or LengthKind.MaxContent or LengthKind.FitContent)
        {
            RatioContribution(c, in v, ph, w.Kind is LengthKind.Auto or LengthKind.MinContent or LengthKind.MaxContent, ref a, ref b);
        }

        if (v.MaxWidth.IsPx)
        {
            double mx = Math.Max(-bar, borderBox ? v.MaxWidth.Value - ph : v.MaxWidth.Value - gutters);
            a = Math.Min(a, mx);
            b = Math.Min(b, mx);
        }
        else if ((c.Kind == BoxKind.Replaced || v.BrokenImage != 0) && v.MaxWidth.Kind == LengthKind.Percent && v.OwnFrame == v.Frame)
        {
            // CSS Sizing 3 §5.2.2: a compressible replaced box (percentage maximum width) contributes nothing to a min-content size.
            a = 0;
        }

        if (v.MinWidth.IsPx)
        {
            double mn = Math.Max(-bar, borderBox ? v.MinWidth.Value - ph : v.MinWidth.Value - gutters);
            a = Math.Max(a, mn);
            b = Math.Max(b, mn);
        }

        if (v.Display.Inside == InnerDisplay.Table && c.Kind == BoxKind.Container)
        {
            // CSS Tables 3 section 3: a table is never narrower than what its columns need, whatever its width says.
            a = Math.Max(a, _minContent[c.Index]);
            b = Math.Max(a, b);
        }

        if (v.MaxWidth.IsIntrinsicKeyword || v.MinWidth.IsIntrinsicKeyword)
        {
            // CSS Sizing 3 §5.1: min-width and max-width keywords stand for the box's own intrinsic sizes; fit-content is its min-content
            // size for a min-content contribution (nothing available) and its max-content size for a max-content contribution.
            double ia = _minContent[c.Index], ib = _maxContent[c.Index];
            RatioContribution(c, in v, ph, true, ref ia, ref ib);
            if (v.MaxWidth.IsIntrinsicKeyword && v.MaxWidth.Kind != LengthKind.Stretch)
            {
                KeywordBounds(v.MaxWidth, ia, ib, true, out double lo, out double hi);
                a = Math.Min(a, lo);
                b = Math.Min(b, hi);
            }

            if (v.MinWidth.IsIntrinsicKeyword && v.MinWidth.Kind != LengthKind.Stretch)
            {
                KeywordBounds(v.MinWidth, ia, ib, false, out double lo, out double hi);
                a = Math.Max(a, lo);
                b = Math.Max(b, hi);
            }
        }

        if (v.MaxWidth.Kind == LengthKind.CalcSize || v.MinWidth.Kind == LengthKind.CalcSize)
        {
            double ia = _minContent[c.Index], ib = _maxContent[c.Index];
            if (v.MaxWidth.Kind == LengthKind.CalcSize)
            {
                CalcSizePair(v.MaxWidth.CalcSize!, ia, ib, ph, borderBox, out double lo, out double hi);
                a = Math.Min(a, lo);
                b = Math.Min(b, hi);
            }

            if (v.MinWidth.Kind == LengthKind.CalcSize)
            {
                // The automatic minimum is 0, or the min-content size of a box with a preferred ratio (CSS Sizing 4 §5.2).
                double am = v.AspectRatio > 0 ? ia : 0;
                CalcSizePair(v.MinWidth.CalcSize!, am, am, ph, borderBox, out double lo, out double hi);
                a = Math.Max(a, lo);
                b = Math.Max(b, hi);
            }
        }

        double edges = ph + v.MarginLeft.Resolve(0) + v.MarginRight.Resolve(0);
        minC = a + edges;
        maxC = b + edges;
    }

    /// <summary>
    /// calc-size() for the two intrinsic contributions (CSS Values 5): the basis auto, fit-content and stretch stand for the box's min-content size in
    /// the min-content contribution and its max-content size in the max-content one (nothing is available to either); min-content and max-content
    /// stand for themselves; a length is itself (a percentage is cyclic and counts as 0). The results are content-box sizes.
    /// </summary>
    private static void CalcSizePair(CalcSizeValue cs, double minContent, double maxContent, double ph, bool borderBox, out double low, out double high)
    {
        double pad = borderBox ? ph : 0;
        double sa = 0, sb = 0;
        if (!cs.Any)
        {
            Length b = cs.Basis;
            switch (b.Kind)
            {
                case LengthKind.Px:
                    sa = sb = b.Value;
                    break;
                case LengthKind.Percent or LengthKind.Calc:
                    sa = sb = b.Resolve(0);
                    break;
                case LengthKind.CalcSize:
                    CalcSizePair(b.CalcSize!, minContent, maxContent, ph, borderBox, out double l2, out double h2);
                    sa = l2 + pad;
                    sb = h2 + pad;
                    break;
                case LengthKind.MinContent:
                    sa = sb = minContent + pad;
                    break;
                case LengthKind.MaxContent:
                    sa = sb = maxContent + pad;
                    break;
                default:
                    sa = minContent + pad;
                    sb = maxContent + pad;
                    break;
            }
        }

        low = cs.TryEval(sa, 0, out double ra) ? Math.Max(0, ra - pad) : minContent;
        high = cs.TryEval(sb, 0, out double rb) ? Math.Max(0, rb - pad) : maxContent;
    }

    /// <summary>The size an intrinsic sizing keyword gives for a min-content contribution (<paramref name="low"/>) and a max-content contribution (<paramref name="high"/>).</summary>
    private static void KeywordBounds(Length l, double minContent, double maxContent, bool isMaximum, out double low, out double high)
    {
        switch (l.Kind)
        {
            case LengthKind.MinContent:
                low = high = minContent;
                break;
            case LengthKind.MaxContent:
                low = high = maxContent;
                break;
            case LengthKind.FitContentPx:
                // fit-content(L) is min(max-content, max(min-content, L)); a percentage is cyclic here and counts as 0.
                low = high = Math.Min(maxContent, Math.Max(minContent, l.Value));
                break;
            case LengthKind.FitContentPercent:
                // A cyclic percentage acts as the initial value: none for max-width (the clamp leaves the max-content size), 0 for min-width.
                low = high = isMaximum ? maxContent : minContent;
                break;
            default:
                low = minContent;
                high = maxContent;
                break;
        }
    }
}
