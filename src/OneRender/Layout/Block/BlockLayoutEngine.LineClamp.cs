using OneRender.Style;
using OneRender.Tree;

namespace OneRender.Layout;

// CSS Overflow 4 section 5: line-clamp containers. A block container with continue: collapse (or -webkit-legacy on a vertical legacy box)
// is a block formatting context root that shows only the lines up to its clamp point. Everything after the clamp point is visually
// suppressed: it is neither painted nor measured, and does not widen the scrollable overflow, which this engine gets by not laying it out.
//
// The clamp point comes from max-lines. An integer N gives the first clamp opportunity after the Nth line box of the container's own
// block formatting context; auto gives the last opportunity such that the content above it fits the block size the box would have if its
// automatic block size were unbounded. The auto case needs the heights of the lines, so a first pass lays the container out unclamped,
// reads off how many lines fit and throws that layout away; the real pass then clamps by line count like the integer case.
public sealed partial class BlockLayoutEngine
{
    // The box being probed and the content-box block size limit its frame reports; NaN until the probe's frame opens.
    private int _probeBox = -1;
    private double _probeH = double.NaN;

    // Whether the clamp point the last probe found is not right after a line box: a lineless block sits between the last line shown and it.
    private bool _probeNotImmediate;

    // While probing: -1 breaks every line as ordinary breaking does; a positive count (int.MaxValue for all) balances that many lines.
    private int _probeKeep = -1;
    private bool _probeSawBalance;
    private int _lastKeep;

    // Whether the block at frame ni belongs to the probed container's own formatting context, not to an independent one nested in it.
    private bool ProbeFrameOf(int ni)
    {
        for (int k = ni; k >= 0; k--)
        {
            if ((_frames[k].Flags & FrameFlags.Bfc) != 0)
            {
                return _frames[k].Box == _probeBox;
            }
        }

        return false;
    }

    /// <summary>Whether a box is a line-clamp container (CSS Overflow 4 section 5.3 and 5.1.1).</summary>
    internal static bool IsLineClamp(Box c, in ComputedValues v) =>
        c.Kind == BoxKind.Container
        && c.Context is FormattingContext.Block or FormattingContext.FlowRoot
        && !v.IsMulticol
        // -webkit-legacy takes effect only on a vertical legacy box (section 5.1.1).
        && (v.Ext.Continue == 2 || (v.Ext.Continue == 3 && v.Ext.BoxOrientVertical));

    // Whether the frame is a line-clamp container's, whether or not its clamp point is in effect.
    private bool IsLineClampFrame(in Frame t)
    {
        if (t.Box < 0)
        {
            return false;
        }

        Box b = _boxes.Make(t.Box);
        return IsLineClamp(b, in b.Values);
    }

    /// <summary>The lines a line-clamp container may show before its clamp point: its integer max-lines and the lines that fit, or -1 for no limit.</summary>
    private int ClampLimit(Box c, Fragment parent, bool shrink, double containingW, double containingH, out bool fromFit)
    {
        fromFit = false;
        ref readonly ComputedValues v = ref c.Values;
        int limit = v.Ext.MaxLines > 0 ? v.Ext.MaxLines : -1;
        if (v.Ext.MaxLinesAuto && _probeBox != c.Index)
        {
            int fit = ProbeFittingLines(c, parent, shrink, containingW, containingH);
            if (fit >= 0 && (limit < 0 || fit < limit))
            {
                limit = fit;
                fromFit = true;
            }
        }

        return limit;
    }

    private int ProbeFittingLines(Box c, Fragment parent, bool shrink, double containingW, double containingH, bool keptLines = false)
    {
        if (_depth >= MaxReentrancy - 2)
        {
            return -1;
        }

        FragmentMark mark = parent.IsNull ? _out.MarkRoot() : _out.Mark(parent);
        int absBefore = _absCount;
        Fragment savedParent = _rootParent;
        Fragment savedLast = _lastFragment;
        Insets savedMargins = _lastMargins;
        double savedAbsW = _absW, savedAbsH = _absH, savedAbsMl = _absMl, savedAbsMr = _absMr;
        double savedPct = _pctBasis;
        bool savedAbsForce = _absForce;
        int savedPre = _absPre;
        _pctBasis = double.NaN;
        _absForce = false;
        _absPre = -1;
        _trialNesting++;
        int plansBefore = _frag.PlanCount;
        int fit = -1;
        int keep = -1;
        int resKeep = 0;
        for (int pass = 0; pass < 2; pass++)
        {
            _probeBox = c.Index;
            _probeH = double.NaN;
            _probeKeep = keep;
            _probeSawBalance = false;
            _shrinkNext = shrink;
            Fragment r = RunIndependent(c, parent, containingW, containingH, out _);
            int f = -1;
            double limit = _probeH;
            _probeBox = -1;
            _probeH = double.NaN;
            bool saw = _probeSawBalance;
            _probeKeep = -1;
            _probeSawBalance = false;
            bool notImmediate = false;
            if (keptLines)
            {
                // The columns are cut after the whole layout; cut them here so the ones that stay can be counted.
                if (!r.IsNull)
                {
                    for (int i = plansBefore; i < _frag.PlanCount; i++)
                    {
                        _frag.Apply(_out, i, _token);
                    }

                    f = CountColumnLines(r.Index);
                }
            }
            else if (!r.IsNull && !double.IsNaN(limit) && !double.IsPositiveInfinity(limit))
            {
                f = CountFittingLines(r.Index, limit, (c.Values.Ext.TextBoxTrim & 2) != 0, out notImmediate);
            }

            if (pass == 0)
            {
                fit = f;
                _probeNotImmediate = notImmediate;
                if (!saw)
                {
                    break;
                }

                // CSS Overflow 4 section 5.3: the clamp point is chosen first, then the lines before it are balanced, which can change their
                // heights, so the box is measured again with balancing and may be clamped earlier.
                keep = fit < 0 ? int.MaxValue : fit;
                resKeep = keep;
                _out.Truncate(mark);
                MemoTruncate(mark.Count);
                _frag.DropPlansFrom(mark.Count);
                _absCount = absBefore;
            }
            else if (f >= 0 && (fit < 0 || f < fit))
            {
                fit = f;
                _probeNotImmediate = notImmediate;
            }
        }

        _trialNesting--;
        _out.Truncate(mark);
        MemoTruncate(mark.Count);
        _frag.DropPlansFrom(mark.Count);
        _absCount = absBefore;
        _rootParent = savedParent;
        _lastFragment = savedLast;
        _lastMargins = savedMargins;
        _absW = savedAbsW;
        _absH = savedAbsH;
        _absMl = savedAbsMl;
        _absMr = savedAbsMr;
        _pctBasis = savedPct;
        _absForce = savedAbsForce;
        _absPre = savedPre;
        _shrinkNext = false;
        _lastKeep = resKeep;
        return fit;
    }

    // The line boxes in the columns a continue: discard multicol container keeps (its overflow columns are already gone from the tree),
    // or -1 when there are none. They are the lines the container may show, so the last one is where the block ellipsis goes.
    private int CountColumnLines(int root)
    {
        int lines = 0;
        int sp = 0;
        int[] stack = _probeStack;
        for (int col = _out.FirstChildOf(root); col >= 0; col = _out.NextSiblingOf(col))
        {
            if ((FragmentKind)_out.KindOf(col) != FragmentKind.Column)
            {
                continue;
            }

            stack[sp++] = _out.FirstChildOf(col);
            while (sp > 0)
            {
                int f = stack[sp - 1];
                if (f < 0)
                {
                    sp--;
                    continue;
                }

                stack[sp - 1] = _out.NextSiblingOf(f);
                FragmentKind k = (FragmentKind)_out.KindOf(f);
                if (k == FragmentKind.Line)
                {
                    lines++;
                }
                else if (k == FragmentKind.Box && sp < stack.Length)
                {
                    stack[sp++] = _out.FirstChildOf(f);
                }
            }
        }

        return lines > 0 ? lines : -1;
    }

    // The number of leading line boxes of the container's block formatting context that sit above the clamp point, or -1 when there is
    // none (everything fits). The clamp point is the last opportunity, in order, with everything above it within limit of the content top
    // (CSS Overflow 4 section 5.2). The opportunities are after each line box and after each block box, so the lines of a box that is
    // shorter than they are (height: 0) are above the opportunity at its end. Lines inside independent formatting contexts, floats and
    // out-of-flow boxes are skipped.
    private int CountFittingLines(int root, double limit, bool trimEnd, out bool notImmediate)
    {
        notImmediate = false;
        Rect rb = _out.BorderBoxOf(root);
        Insets bd = _out.BorderOf(root), pd = _out.PaddingOf(root);
        double contentTop = bd.Top + pd.Top;
        double pw = Math.Max(0, rb.Width - bd.Left - bd.Right - pd.Left - pd.Right);
        int cachedParent = -1;
        double cachedTrail = 0;
        int lines = 0;
        int best = 0;
        bool over = false;
        int[] stackL = _probeStackL;
        // Explicit stack of (fragment, y of its border-box top relative to the root's border-box top).
        int sp = 0;
        int[] stackF = _probeStack;
        double[] stackY = _probeStackY;
        int[] stackP = _probeStackP;
        stackF[sp] = _out.FirstChildOf(root);
        stackY[sp] = 0;
        stackP[sp] = root;
        stackL[sp] = 0;
        sp++;
        while (sp > 0)
        {
            int f = stackF[sp - 1];
            double y0 = stackY[sp - 1];
            if (f < 0)
            {
                if (sp >= 2)
                {
                    // The end of a block box: an opportunity just after it. The root's own end is not one.
                    int done = stackP[sp - 1];
                    Rect db = _out.BorderBoxOf(done);
                    // An empty block's margins collapse through it into the gap before it, which its position already includes.
                    double ownMargin = db.Height <= 0 && lines == stackL[sp - 1] ? 0 : BlockMarginBottom(done, pw);
                    double after = y0 + db.Height - contentTop + ownMargin + TrailingExtent(stackP, sp - 2, root, pw);
                    if (after <= limit + 0.01)
                    {
                        best = lines;
                        // A box with lines closes right after its last line; one without any is a block between the last line and the clamp point.
                        notImmediate = lines == stackL[sp - 1];
                    }
                    else
                    {
                        over = true;
                    }
                }

                sp--;
                continue;
            }

            stackF[sp - 1] = _out.NextSiblingOf(f);
            FragmentKind k = (FragmentKind)_out.KindOf(f);
            Rect b = _out.BorderBoxOf(f);
            if (k == FragmentKind.Line)
            {
                lines++;
                // CSS Overflow 4 section 5.1: the boxes the line sits in close right after it, so their bottom border, padding and
                // margin must fit as well.
                int parent = stackP[sp - 1];
                if (parent != cachedParent)
                {
                    cachedParent = parent;
                    cachedTrail = TrailingExtent(stackP, sp - 1, root, pw);
                }

                // CSS Inline 3 section 6.2: with text-box-trim: trim-end the last line shown is cut back to its text-box-edge, so the room it needs is less.
                double trimmed = trimEnd ? _out.LineEdgeOf(f).Under : 0;
                if (y0 + b.Y + b.Height - trimmed - contentTop + cachedTrail <= limit + 0.01)
                {
                    best = lines;
                    notImmediate = false;
                }
                else
                {
                    over = true;
                }

                continue;
            }

            if (k != FragmentKind.Box)
            {
                continue;
            }

            Box box = _boxes.Make(_out.BoxOf(f));
            if (box.Kind != BoxKind.Container || EstablishesBfc(box, in box.Values, false) || box.Context != FormattingContext.Block || (box.Flags & BoxTraits.OutOfFlow) != 0)
            {
                if (box.Kind == BoxKind.Container && box.Level == BoxLevel.Block && (box.Flags & BoxTraits.OutOfFlow) == 0 && box.Values.Floating == FloatKind.None && b.Height > 0)
                {
                    // CSS Overflow 4 section 5.1: its lines are skipped, but the end of an in-flow block that holds its own formatting context
                    // is still a clamp opportunity, between two inline formatting contexts and with no line right before it (no ellipsis).
                    double afterBox = y0 + b.Y + b.Height - contentTop + BlockMarginBottom(f, pw) + TrailingExtent(stackP, sp - 1, root, pw);
                    if (afterBox <= limit + 0.01)
                    {
                        best = lines;
                        notImmediate = true;
                    }
                    else
                    {
                        over = true;
                    }
                }

                continue;
            }

            if (sp == stackF.Length)
            {
                // A tree this deep is not probed; the container is laid out unclamped.
                return -1;
            }

            stackF[sp] = _out.FirstChildOf(f);
            stackY[sp] = y0 + b.Y;
            stackP[sp] = f;
            stackL[sp] = lines;
            sp++;
        }

        return over ? best : -1;
    }

    private double BlockMarginBottom(int frag, double pw)
    {
        double mb = MarginPx(_boxes.Make(_out.BoxOf(frag)).Values.MarginBottom, pw);
        return mb > 0 ? mb : 0;
    }

    // The block-size the ancestors below the clamp root add after a clamp point inside them: each one's bottom border and padding, and the bottom
    // margins that collapse together between them (the root is a block formatting context, so its own children's margins stay inside it).
    private double TrailingExtent(int[] parents, int top, int root, double pw)
    {
        double trail = 0, pos = 0, neg = 0;
        for (int k = top; k >= 1; k--)
        {
            int a = parents[k];
            Insets b = _out.BorderOf(a), p = _out.PaddingOf(a);
            double inner = b.Bottom + p.Bottom;
            if (inner > 0)
            {
                trail += pos + neg + inner;
                pos = neg = 0;
            }

            double mb = MarginPx(_boxes.Make(_out.BoxOf(a)).Values.MarginBottom, pw);
            if (mb > 0)
            {
                pos = Math.Max(pos, mb);
            }
            else
            {
                neg = Math.Min(neg, mb);
            }
        }

        return trail + pos + neg;
    }

    private readonly int[] _probeStackP = new int[4096];
    private readonly int[] _probeStackL = new int[4096];
    private readonly int[] _probeStack = new int[4096];
    private readonly double[] _probeStackY = new double[4096];

    // The frame of the line-clamp container whose block formatting context the frame at <paramref name="ni"/> is in, or -1.
    private int ClampFrameOf(int ni)
    {
        for (int k = ni; k >= 0; k--)
        {
            // Compatibility Standard -webkit-line-clamp: a fieldset (and its legend) is skipped; its lines are not counted and not clamped.
            if (_frames[k].Box >= 0 && _boxes.Make(_frames[k].Box).Values.Control == Forms.ControlKind.Fieldset)
            {
                return -1;
            }

            if ((_frames[k].Flags & FrameFlags.Bfc) != 0)
            {
                return _frames[k].Clamp ? k : -1;
            }
        }

        return -1;
    }

    // Whether an in-flow box follows <paramref name="c"/> inside the clamp container: a clamp opportunity sits between c's last line and it.
    private static bool InFlowFollows(Box c, int clampBox, bool needLines = false)
    {
        Box cur = c;
        for (int steps = 0; !cur.IsNull && cur.Index != clampBox && steps < 4096; steps++)
        {
            for (Box s = cur.NextSibling; !s.IsNull; s = s.NextSibling)
            {
                if (s.Kind is BoxKind.Container or BoxKind.Replaced && (s.Flags & BoxTraits.OutOfFlow) == 0)
                {
                    // With max-lines: auto the clamp point is before the next block that has lines; an empty in-flow block between the
                    // last line and the clamp point means the ellipsis does not apply (section 4.2).
                    // An anonymous block with no line (the room after a block-in-inline split, say) is not content: phantom boxes do not
                    // make a clamp opportunity (CSS Inline 3 section 2.2).
                    if (s.IsAnonymous && !BlockHasLines(s))
                    {
                        continue;
                    }

                    return !needLines || BlockHasLines(s);
                }
            }

            cur = cur.Parent;
        }

        return false;
    }

    // The clamp point was reached while the frame at <paramref name="hostFrame"/> was open: everything after it up to the clamp container is
    // visually suppressed, so no more children are laid out. An absolutely positioned box among them is still shown when everything
    // between it and its containing block was laid out (section 5.3.1: it has no visually suppressed box in its containing block chain).
    private void ClampReached(int clampFrame, int hostFrame)
    {
        bool inlineHost = _frames[hostFrame].Box >= 0 && _boxes.Make(_frames[hostFrame].Box).ChildLayout == ChildLayout.Inline;
        for (int j = hostFrame; j >= clampFrame; j--)
        {
            int n = j == hostFrame && inlineHost ? -1 : _frames[j].NextChild;
            while (n >= 0)
            {
                Box b = _boxes.Make(n);
                if ((b.Flags & BoxTraits.OutOfFlow) != 0 && b.Values.Floating == FloatKind.None && b.Values.Position is PositionKind.Absolute or PositionKind.Fixed)
                {
                    QueueAbsolute(j, b);
                }
                else if (b.Kind == BoxKind.Container && ((b.Flags & BoxTraits.OutOfFlow) == 0 || b.Values.Floating != FloatKind.None) && !b.FirstChild.IsNull)
                {
                    QueueAbsolutesInSuppressed(j, b);
                }

                n = b.NextSibling.IsNull ? -1 : b.NextSibling.Index;
            }

            _frames[j].NextChild = -1;
        }
    }

    // An absolutely positioned box inside a visually suppressed block is still shown when its containing block is not suppressed
    // (section 5.3.1): the walk skips the ones whose chain up to the suppressed block holds a positioned box, which is their containing
    // block, and does not enter an absolutely positioned box.
    private void QueueAbsolutesInSuppressed(int frame, Box root)
    {
        Box b = root.FirstChild;
        int visited = 0;
        while (!b.IsNull && visited++ < 1 << 20)
        {
            bool enter = false;
            if ((b.Flags & BoxTraits.OutOfFlow) != 0 && b.Values.Floating == FloatKind.None)
            {
                if (b.Values.Position is PositionKind.Absolute or PositionKind.Fixed && !PositionedBetween(b, root))
                {
                    QueueAbsolute(frame, b);
                }
            }
            else if (b.Kind is BoxKind.Container or BoxKind.Inline)
            {
                enter = !b.FirstChild.IsNull;
            }

            if (enter)
            {
                b = b.FirstChild;
                continue;
            }

            while (true)
            {
                Box n = b.NextSibling;
                if (!n.IsNull)
                {
                    b = n;
                    break;
                }

                b = b.Parent;
                if (b.IsNull || b.Index == root.Index)
                {
                    return;
                }
            }
        }
    }

    // Whether a box from the abspos up to and including <paramref name="root"/> is its containing block: a positioned box for an absolutely
    // positioned one, and for either kind a box with a transform or another property that makes it the containing block of fixed ones.
    private static bool PositionedBetween(Box abs, Box root)
    {
        bool fixedBox = abs.Values.Position == PositionKind.Fixed;
        Box cur = abs.Parent;
        for (int steps = 0; !cur.IsNull && steps < 4096; steps++)
        {
            ref readonly ComputedValues v = ref cur.Values;
            if ((!fixedBox && (v.Position != PositionKind.Static || v.WillChangePosition)) || v.CreatesTransformContext || v.CreatesFilterContainingBlock)
            {
                return true;
            }

            if (cur.Index == root.Index)
            {
                return false;
            }

            cur = cur.Parent;
        }

        return false;
    }

    // Whether a block has anything that makes a line: text that is not collapsible white space, a replaced box or an atomic inline-level box,
    // or a container of another kind (table, flex or grid). Out-of-flow boxes do not.
    private static bool BlockHasLines(Box c)
    {
        Box cur = c;
        for (int visited = 0; visited < 4096; visited++)
        {
            if ((cur.Flags & BoxTraits.OutOfFlow) == 0)
            {
                if (cur.Kind == BoxKind.Text)
                {
                    if (!IsCollapsibleSpace(cur))
                    {
                        return true;
                    }
                }
                else if (cur.Kind == BoxKind.Replaced || (cur.Kind == BoxKind.Container && (cur.Context is not (FormattingContext.Block or FormattingContext.FlowRoot) || cur.Values.Display.IsInlineLevel)))
                {
                    return true;
                }
                else if (cur.Kind is BoxKind.Container or BoxKind.Inline && !cur.FirstChild.IsNull)
                {
                    cur = cur.FirstChild;
                    continue;
                }
            }

            if (cur.Index == c.Index)
            {
                return false; // an empty block: its own siblings are not part of it
            }

            while (cur.NextSibling.IsNull)
            {
                cur = cur.Parent;
                if (cur.IsNull || cur.Index == c.Index)
                {
                    return false;
                }
            }

            cur = cur.NextSibling;
        }

        return true;
    }
}
