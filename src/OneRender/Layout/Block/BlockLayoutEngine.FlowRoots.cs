using OneRender.Style;
using OneRender.Tree;

namespace OneRender.Layout;

// Flow roots: a box whose writing mode lays its content out along other axes than its parent's (CSS Writing Modes 4 §7.3, orthogonal
// flows, and §7.1 for a vertical box in a horizontal one). The parent treats it like a replaced box of a size the content decides;
// its content is laid out in its own frame by a nested run and then turned into the page's axes.
public sealed partial class BlockLayoutEngine
{
    private static bool IsFlowRootContext(FormattingContext c) =>
        c is FormattingContext.Block or FormattingContext.FlowRoot or FormattingContext.Flex or FormattingContext.Grid or FormattingContext.Table or FormattingContext.TableCell or FormattingContext.TableCaption;

    // The inline size of a flow root's containing block, for the percentages on its own margins and padding; NaN when not set.
    private double _pctBasis = double.NaN;

    // The block size of the nearest ancestor scroll container, when it is fixed or bounded: what an orthogonal flow under auto-height boxes
    // may fill (CSS Writing Modes 4 §7.3.1); NaN when none. Other ancestors with a definite height do not count; the containing block's own
    // height is handled by the caller.
    private double AncestorScrollportHeight(int frame)
    {
        for (int k = frame; k >= 0; k--)
        {
            // Only boxes laid out along the page's own axes: the height of a vertical box is a width in its frame.
            if (_frames[k].Box < 0 || _boxes.Make(_frames[k].Box).Values.Frame != FlowFrame.HorizontalTb)
            {
                continue;
            }

            if (!_boxes.Make(_frames[k].Box).Values.IsScrollContainer)
            {
                if (k < frame && _boxes.IsFlowRootBox(_frames[k].Box))
                {
                    // The search does not leave the nested run of an orthogonal root: the height it was given is the length of its own
                    // lines in the page, not room for what is inside it.
                    return double.NaN;
                }

                continue;
            }

            // The block size an orthogonal root was settled on (forced when it is placed) is not a size its style gave it: an auto height
            // stays indefinite for what is inside, whichever of the measuring and placing runs this is.
            double spec = _frames[k].SpecH;
            if (k < frame && _boxes.IsFlowRootBox(_frames[k].Box) && _boxes.Make(_frames[k].Box).Values.Height.Kind == LengthKind.Auto)
            {
                spec = double.NaN;
            }

            if (!double.IsNaN(spec) && (_frames[k].Flags & FrameFlags.PercentHeightIndefinite) == 0 && !SizeContainedAuto(_frames[k].Box))
            {
                return spec;
            }

            // The search ends at the nearest scroll container, definite or not; an auto-height one still bounds what is inside by its
            // maximum height, floored by its minimum.
            double mx = _frames[k].MaxH;
            return double.IsPositiveInfinity(mx) ? double.NaN : Math.Max(mx, _frames[k].MinH);
        }

        return double.NaN;
    }

    // Size containment gives an auto height its contained size (0), which is not a size the box was given: an orthogonal flow inside
    // it is offered only the box's own limits, or else the initial containing block (CSS Writing Modes 4 §7.3.1).
    private bool SizeContainedAuto(int box)
    {
        ref readonly ComputedValues v = ref _boxes.Make(box).Values;
        return v.HasSizeContainment && v.Height.Kind == LengthKind.Auto;
    }

    private double IcbBlock(FlowFrame frame)
    {
        // A document laid out without a viewport height has no line length to fill: its lines are as long as their content.
        double v = frame == FlowFrame.HorizontalTb ? _icbH : _icbW;
        return double.IsNaN(v) ? double.PositiveInfinity : v;
    }

    private static double ClampTo(double v, double min, double max) => Math.Max(min, Math.Min(max, v));

    /// <summary>
    /// The content size in the parent's frame of a flow root (CSS Writing Modes 4 §7.3.1): the root's physical height is the line length
    /// of its content, taken from its own <c>height</c> or else the room the containing block's block axis (or the initial containing
    /// block) leaves, shrunk to fit the content; its physical width is the block size of that content unless it has its own.
    /// </summary>
    /// <summary>The first baseline, in the root's own frame, of the box the last <see cref="MeasureFlowRoot"/> laid out (NaN when it has none).</summary>
    private double _measuredRootBaseline = double.NaN;

    /// <summary>Whether that box had no content at all (so its baseline is synthesized, not read from a line).</summary>
    private bool _measuredRootEmpty;

    /// <summary>The last baseline of that box in its own frame, read only when <see cref="_measureRootLast"/> is set (NaN otherwise or when it has none).</summary>
    private double _measuredRootLastBaseline = double.NaN;

    private bool _measureRootLast;

    /// <summary>Whether the box is a flow root whose block axis is the other way round from its container's (an orthogonal flow, CSS Writing Modes 4 section 7.3).</summary>
    private static bool IsOrthogonalFlowRoot(Box b) =>
        b.Kind == BoxKind.Container && b.Values.IsFlowRoot && (b.Values.Frame == FlowFrame.HorizontalTb) != (b.Values.OwnFrame == FlowFrame.HorizontalTb) && IsFlowRootContext(b.Context);

    /// <summary>The physical width of an orthogonal flow root from its lines alone: its specified width is ignored (it is the root's block size).</summary>
    private double OrthogonalContentWidth(Box root, double line = double.NaN)
    {
        int saved = _contentBlockRoot;
        double savedLine = _orthoLine;
        _contentBlockRoot = root.Index;
        _orthoLine = line;
        try
        {
            return OrthogonalContentWidthCore(root);
        }
        finally
        {
            _contentBlockRoot = saved;
            _orthoLine = savedLine;
        }
    }

    // The content-box line length (the height of a vertical box) a content measurement fills when the style leaves it auto: a stretched flex
    // item's cross size is definite, so percentages inside it resolve against it (Flexbox 1 §9.8).
    private double _orthoLine = double.NaN;

    private int _contentBlockRoot = -1;

    private double OrthogonalContentWidthCore(Box root)
    {
        ref readonly ComputedValues rv = ref root.Values;
        Fragment under = _out.Count == 0 ? default : _out.Root;
        MeasureFlowRoot(root, under, in rv, double.NaN, double.NaN, PlainPadding(in rv), PlainPaddingV(in rv), double.NaN, double.NaN, out double fw, out _, double.NaN, 0, false, true);
        return double.IsFinite(fw) ? Math.Max(0, fw) : 0;
    }

    private void MeasureFlowRoot(Box c, Fragment parent, in ComputedValues v, double containing, double basisH, double ph, double pv, double availContent, double forcedWidth, out double width, out double height, double cap = double.NaN, double pctBasis = double.NaN, bool blockLevel = false, bool contentWidth = false)
    {
        if ((v.Frame == FlowFrame.HorizontalTb) == (v.OwnFrame == FlowFrame.HorizontalTb))
        {
            // The same axes with the other block direction (vertical-lr inline-level boxes among vertical-rl lines): an ordinary box whose
            // sides are only turned over, so its own size rules apply unchanged.
            FragmentMark m2 = parent.IsNull ? _out.MarkRoot() : _out.Mark(parent);
            Fragment r2 = RunFlowRoot(c, parent, double.NaN, double.NaN, containing, basisH, false, blockLevel);
            Rect b2 = r2.IsNull ? default : r2.BorderBox;
            _out.Truncate(m2);
            _frag.DropPlansFrom(m2.Count);
            width = Math.Max(0, b2.Width - ph);
            height = Math.Max(0, b2.Height - pv);
            return;
        }

        bool borderBox = v.BoxSizing == BoxSizingKind.BorderBox;
        // contentWidth asks for the size the lines alone give (the content size suggestion of Flexbox 1 section 4.5), not the specified width.
        double sw = contentWidth ? double.NaN : double.IsNaN(forcedWidth) ? ReplacedLength(v.Width, containing, ph, borderBox, availContent) : Math.Max(0, forcedWidth);
        double sh = ReplacedLengthH(v.Height, basisH, pv, borderBox);
        if (contentWidth && double.IsNaN(sh) && !double.IsNaN(_orthoLine))
        {
            sh = _orthoLine;
        }

        double minW = ReplacedLength(v.MinWidth, containing, ph, borderBox, availContent);
        double maxW = ReplacedLength(v.MaxWidth, containing, ph, borderBox, availContent);
        double minH = ReplacedLengthH(v.MinHeight, basisH, pv, borderBox);
        double maxH = ReplacedLengthH(v.MaxHeight, basisH, pv, borderBox);
        minW = double.IsNaN(minW) ? 0 : minW;
        minH = double.IsNaN(minH) ? 0 : minH;
        maxW = double.IsNaN(maxW) ? double.PositiveInfinity : maxW;
        maxH = double.IsNaN(maxH) ? double.PositiveInfinity : maxH;

        if (c.Index == 0 && double.IsNaN(sh))
        {
            // The root's line length is the initial containing block's (CSS Writing Modes 4 §8.1).
            sh = Math.Max(0, IcbBlock(v.Frame) - pv);
        }

        double availBlock = double.IsNaN(basisH) ? IcbBlock(v.Frame) : basisH;
        if (double.IsNaN(basisH) && !double.IsNaN(cap) && cap < availBlock)
        {
            // CSS Writing Modes 4 §7.3.1: with no definite block size to fill, a maximum on the containing block still bounds the lines.
            availBlock = Math.Max(0, cap);
        }
        bool fixedLine = !double.IsNaN(sh);
        // A table never ends up narrower than its minimum content width (CSS Tables 3 §3.4, "table width"), so its own width resolution
        // decides the line length instead of the forced one.
        bool tableLine = fixedLine && c.Context == FormattingContext.Table;
        FragmentMark mark = parent.IsNull ? _out.MarkRoot() : _out.Mark(parent);
        Fragment r = RunFlowRoot(c, parent, fixedLine && !tableLine ? ClampTo(sh, minH, maxH) + pv : double.NaN, double.NaN, Math.Max(0, availBlock), double.NaN, false, tableLine, double.IsNaN(pctBasis) ? containing : pctBasis);
        double blockExtent = 0, lineExtent = 0;
        _measuredRootBaseline = double.NaN;
        _measuredRootLastBaseline = double.NaN;
        _measuredRootEmpty = true;
        if (!r.IsNull)
        {
            Rect rb = r.BorderBox;
            _measuredRootBaseline = r.Baseline;
            _measuredRootEmpty = r.FirstChild.IsNull;
            _measuredRootLastBaseline = _measureRootLast ? LastBaselineFromFragment(r, rb.Height, true) : double.NaN;
            lineExtent = rb.Width;
            blockExtent = rb.Height;
        }

        _out.Truncate(mark);
        _frag.DropPlansFrom(mark.Count);
        width = ClampTo(double.IsNaN(sw) ? Math.Max(0, blockExtent - ph) : sw, minW, maxW);
        height = c.Context == FormattingContext.Table
            ? Math.Max(0, lineExtent - pv)
            : ClampTo(fixedLine ? sh : Math.Max(0, lineExtent - pv), minH, maxH);
    }

    /// <summary>Lays a flow root's content out in its own frame and returns the root's fragment, still in that frame. A NaN <paramref name="lineBorder"/> shrinks the box to fit <paramref name="containingLine"/>.</summary>
    private Fragment RunFlowRoot(Box c, Fragment parent, double lineBorder, double blockContent, double containingLine, double containingBlock, bool resolve, bool ordinary = false, double pctBasis = double.NaN)
    {
        // Absolute boxes are placed after their own nested run has returned, and may be flow roots with absolute boxes again.
        _relay.Enter();
        try
        {
            return StackRelay.HasRoom
                ? RunFlowRootHere(c, parent, lineBorder, blockContent, containingLine, containingBlock, resolve, ordinary, pctBasis)
                : RunFlowRootFurther(c, parent, lineBorder, blockContent, containingLine, containingBlock, resolve, ordinary, pctBasis);
        }
        finally
        {
            _relay.Leave();
        }
    }

    private Fragment RunFlowRootFurther(Box c, Fragment parent, double lineBorder, double blockContent, double containingLine, double containingBlock, bool resolve, bool ordinary, double pctBasis)
    {
        Fragment result = default;
        if (!_relay.TryRun(() => result = RunFlowRootHere(c, parent, lineBorder, blockContent, containingLine, containingBlock, resolve, ordinary, pctBasis)))
        {
            ReportStackLimit();
        }

        return result;
    }

    private Fragment RunFlowRootHere(Box c, Fragment parent, double lineBorder, double blockContent, double containingLine, double containingBlock, bool resolve, bool ordinary, double pctBasis)
    {
        int absBefore = _absCount, fragBefore = _out.Count;
        Fragment savedParent = _rootParent;
        Fragment savedLast = _lastFragment;
        Insets savedMargins = _lastMargins;
        // The size an outer grid or positioned box settled on is still being read by the caller after this nested run.
        double savedAbsW = _absW, savedAbsH = _absH, savedAbsMl = _absMl, savedAbsMr = _absMr;
        _boxes.UseInnerView(c.Index);
        // A grid being measured by its intrinsic sizes must not leak that mode into a nested root laid out for real.
        int savedGridMode = _gridIntrinsicMode;
        _gridIntrinsicMode = 0;
        if (ordinary)
        {
            // Sized by the box's own width rules.
        }
        else if (double.IsNaN(lineBorder))
        {
            _shrinkNext = true;
        }
        else
        {
            _absForce = true;
            _absW = lineBorder;
            _absMl = 0;
            _absMr = 0;
            _absH = blockContent;
        }

        _pctBasis = pctBasis;
        Fragment r = RunIndependent(c, parent, containingLine, containingBlock, out _);
        _pctBasis = double.NaN;
        _absForce = false;
        _shrinkNext = false;
        if (resolve)
        {
            ResolveAbsolutesFrom(absBefore, fragBefore, c.Index == 0);
        }
        else
        {
            _absCount = absBefore;
        }

        _gridIntrinsicMode = savedGridMode;
        _boxes.UseOuterView(c.Index);
        _rootParent = savedParent;
        _lastFragment = savedLast;
        _lastMargins = savedMargins;
        _absW = savedAbsW;
        _absH = savedAbsH;
        _absMl = savedAbsMl;
        _absMr = savedAbsMr;
        return r;
    }

    /// <summary>Lays out the content of a flow root at the size its parent settled and turns it into the page's axes.</summary>
    private Fragment PlaceFlowRoot(Box c, Fragment parent, in ComputedValues v, double containing, double borderW, double borderH, double contentW, double contentH)
    {
        bool swap = (v.Frame == FlowFrame.HorizontalTb) != (v.OwnFrame == FlowFrame.HorizontalTb);
        int absBefore = _absCount;
        int plansBefore = _frag.PlanCount, fragsBefore = _out.Count;
        Fragment r = RunFlowRoot(c, parent, swap ? borderH : borderW, swap ? contentW : contentH, containing, double.NaN, true, c.Context == FormattingContext.Table && swap);
        if (r.IsNull)
        {
            return _out.AddBox(parent, c, default);
        }

        if (OppositeBlockFlow(v.Frame, v.OwnFrame) && !double.IsNaN(_out.BaselineOf(r.Index)))
        {
            // The box's lines measured their baseline from the block-start side of its own frame; its parent's blocks stack the other way.
            _out.SetBaseline(r, _out.BorderBoxOf(r.Index).Height - _out.BaselineOf(r.Index));
        }

        if (_frag.PlanCount > plansBefore)
        {
            // Columns inside a flow root are cut in the root's own frame, before it is turned into the page's axes: they run along its
            // inline axis, which is the page's vertical one in a vertical mode (Multicol 1 §3, Writing Modes 4 §7).
            for (int i = plansBefore; i < _frag.PlanCount; i++)
            {
                _frag.Apply(_out, i, _token);
            }

            _frag.DropPlansFrom(fragsBefore);
        }

        for (int e = absBefore; v.OwnFrame != FlowFrame.HorizontalTb && e < _absCount; e++)
        {
            // A positioned box waiting for a containing block outside this root keeps the static position it had in the root's frame.
            ref AbsEntry a = ref _abs[e];
            if (a.Parent >= 0 && a.HasArea && !a.StaticInArea && !a.HasGridArea)
            {
                // Grid 2 §10.2, Flexbox §4.1: the static-position area of a box whose containing block lies outside this root is in the root's
                // frame too. The area turns with the root, and its start-to-end fractions follow: the inline axis becomes the page's vertical
                // one and the block axis the horizontal one, running as the frame says.
                var area = new Rect(a.AreaX, a.AreaY, a.AreaW, a.AreaH);
                if (v.OwnFrame != FlowFrame.HorizontalTb && _out.MapStaticArea(r, a.Parent, v.OwnFrame, ref area))
                {
                    a.AreaX = area.X;
                    a.AreaY = area.Y;
                    a.AreaW = area.Width;
                    a.AreaH = area.Height;
                    double inlineFrac = a.FracX, blockFrac = a.FracY;
                    a.FracX = v.OwnFrame == FlowFrame.VerticalRl ? 1 - blockFrac : blockFrac;
                    a.FracY = v.OwnFrame == FlowFrame.SidewaysLr ? 1 - inlineFrac : inlineFrac;
                    a.ParentRtl = false;
                    bool inlineEnd = a.StartRight, blockEnd = a.StartBottom;
                    (a.SafeX, a.SafeY) = (a.SafeY, a.SafeX);
                    a.StartRight = v.OwnFrame == FlowFrame.VerticalRl ? !blockEnd : blockEnd;
                    a.StartBottom = v.OwnFrame == FlowFrame.SidewaysLr ? !inlineEnd : inlineEnd;
                }

                continue;
            }

            if (a.Parent < 0 || a.StaticInArea || a.HasArea || a.HasGridArea)
            {
                continue;
            }

            double sx = a.ParentRtl ? a.StaticEnd : a.StaticStart, sy = a.StaticTop;
            bool right = a.ParentRtl, bottom = a.StaticBottom;
            if (_out.MapStaticPoint(r, a.Parent, v.OwnFrame, ref sx, ref sy, ref right, ref bottom))
            {
                a.StaticStart = a.StaticEnd = sx;
                a.StaticTop = sy;
                a.ParentRtl = right;
                a.StaticBottom = bottom;
            }
        }

        if (c.Index == 0 && _out.DeferRootMap)
        {
            // Paged output cuts the root's flow into pages in its own frame, then turns the pages (PageFragmentation).
            _out.DeferredRootFrame = v.OwnFrame;
            return r;
        }

        _out.MapFlowRoot(r, v.OwnFrame);
        return r;
    }

    /// <summary>Whether two vertical frames stack their blocks in opposite directions (right to left against left to right).</summary>
    internal static bool OppositeBlockFlow(FlowFrame a, FlowFrame b) =>
        a != FlowFrame.HorizontalTb && b != FlowFrame.HorizontalTb && (a == FlowFrame.VerticalRl) != (b == FlowFrame.VerticalRl);
}
