using OneRender.Style;
using OneRender.Tree;

namespace OneRender.Layout;

internal sealed partial class Fragmenter
{
    // Upper bound on the children moved while lifting spanners out of the blocks around them, so a hostile document cannot make the
    // rewrite quadratic.
    private const int MaxLiftMoves = 4_000_000;
    private const int MaxLiftDepth = 1_000;

    private int[] _lsPath = new int[32];
    private int[] _lsIter = new int[32];
    private double[] _lsTop = new double[32];
    private double[] _lsLeft = new double[32];
    private int[] _lsPiece = new int[32];
    private int _liftMoves;

    // For a continuation piece a spanner cut off: how far below the original block's top the piece starts, in strip coordinates.
    private double[]? _liftShift;
    private bool _liftUsed;

    // Entries of fragments that are not continuation pieces are never read: the trait is set only by LiftOne (and cleared with the fragment).
    private double LiftShiftOf(int fragment) =>
        _liftShift is { } a && fragment < a.Length && ((FragmentTraits)_t.TraitsOf(fragment) & FragmentTraits.BlockContinuesBefore) != 0 ? a[fragment] : 0;

    /// <summary>
    /// Whether a block is one that a <c>column-span: all</c> descendant escapes through (Multicol 1 §6.1): an in-flow block container
    /// that starts no formatting context of its own and is not itself a multi-column container, so the spanner still belongs to the
    /// multi-column container around them. Layout and the fragmenter use this one test, so the width a spanner was laid out with matches
    /// the place it is lifted to.
    /// </summary>
    internal static bool SpanPasses(Box b)
    {
        if (b.Kind != BoxKind.Container || b.Context != FormattingContext.Block || b.Level != BoxLevel.Block || (b.Flags & BoxTraits.OutOfFlow) != 0)
        {
            return false;
        }

        ref readonly ComputedValues v = ref b.Values;
        if (v.Floating != FloatKind.None || v.Position is PositionKind.Absolute or PositionKind.Fixed || v.IsMulticol || v.IsScrollContainer
            || v.HasLayoutOrPaintContainment || v.IsQueryContainer || v.CreatesTransformContext || v.CreatesFilterContainingBlock || v.AlignContent != AlignKind.Normal || v.Ext.BlockStepSize > 0
            || v.Display.Outside != OuterDisplay.Block)
        {
            return false;
        }

        return b.Parent.IsNull || b.Parent.Values.WritingMode == v.WritingMode;
    }

    private static bool IsSpannerBox(Box b) =>
        b.Kind == BoxKind.Container && b.Level == BoxLevel.Block && (b.Flags & BoxTraits.OutOfFlow) == 0 && (b.Values.ColumnSpan == ColumnSpanKind.All || IsColumnedLegend(b));

    // HTML section 15.3.13: a fieldset's rendered legend sits in its border, outside the content its columns hold, so it spans them.
    internal static bool IsColumnedLegend(Box b) =>
        b.Values.Control == OneRender.Forms.ControlKind.Legend && !b.Parent.IsNull && b.Parent.Values.Control == OneRender.Forms.ControlKind.Fieldset && b.Parent.Values.IsMulticol;

    /// <summary>
    /// Multicol 1 §6.1: a <c>column-span: all</c> box inside blocks that are themselves in the container's flow splits those blocks. The
    /// strip is rewritten so that each such spanner becomes a child of the container, between two pieces of every block around it (the
    /// part before it, and a continuation that starts after it), which is the shape top-level spanners already have.
    /// </summary>
    private double LiftSpanners(FragmentTree tree, int root)
    {
        _t = tree;
        UseBoxes(tree.Boxes);
        _liftMoves = 0;
        _liftPending = 0;
        int child = tree.FirstChildOf(root), prev = -1;
        while (child >= 0)
        {
            int next = tree.NextSiblingOf(child);
            if (_liftPending != 0)
            {
                Rect sr = tree.BorderBoxOf(child);
                tree.SetRaw(child, new Rect(sr.X, sr.Y + _liftPending, sr.Width, sr.Height), tree.BorderOf(child), tree.PaddingOf(child));
            }

            int cur = child;
            bool lifted = false;
            while (_liftMoves < MaxLiftMoves && FindNestedSpanner(cur, out int depth, out int spanner))
            {
                int after = LiftOne(root, depth, spanner);
                if (IsEmptyPiece(cur))
                {
                    // Nothing precedes the spanner in this block: the part before it would only make an empty column.
                    tree.UnlinkChild(root, prev, cur);
                }

                prev = spanner;
                cur = after;
                lifted = true;
            }

            if (lifted && IsEmptyPiece(cur))
            {
                tree.UnlinkChild(root, prev, cur);
            }
            else
            {
                prev = cur;
            }

            child = next;
        }

        return _liftPending + MakeRoomForOverflow(tree, root);
    }

    // Spanners that content of the row before them overflows into, with their top margins: that row reaches down to the margin.
    private readonly List<(int Frag, double Margin)> _overflownSpanners = [];
    private readonly List<(int Frag, double Top)> _extentStack = [];

    private bool RowOverflowsInto(int spanner, out double margin)
    {
        foreach ((int f, double m) in _overflownSpanners)
        {
            if (f == spanner)
            {
                margin = m;
                return true;
            }
        }

        margin = 0;
        return false;
    }

    /// <summary>
    /// Multicol 1 section 6.1: the columns before a spanner hold all the content before it, also what overflows a block of a set height
    /// (CSS Break 3 section 5.1). The strip is rewritten so that the spanner and what follows start below that overflow.
    /// </summary>
    private double MakeRoomForOverflow(FragmentTree tree, int root)
    {
        _overflownSpanners.Clear();
        bool any = false;
        for (int c = tree.FirstChildOf(root); c >= 0 && !any; c = tree.NextSiblingOf(c))
        {
            any = (FragmentKind)tree.KindOf(c) == FragmentKind.Box && tree.BoxOf(c) >= 0 && IsSpannerBox(_boxes.Make(tree.BoxOf(c)));
        }

        if (!any)
        {
            return 0;
        }

        double added = 0, reach = double.NegativeInfinity, boxes = double.NegativeInfinity, moved = double.NaN;
        for (int c = tree.FirstChildOf(root); c >= 0; c = tree.NextSiblingOf(c))
        {
            Rect r = tree.BorderBoxOf(c);
            // The rest of a block the spanner split starts at the spanner's end and moves with it; what comes after flows on from the
            // block's own end, and moves by what overflowed it.
            bool continuation = !double.IsNaN(moved) && ((FragmentTraits)tree.TraitsOf(c) & FragmentTraits.BlockContinuesBefore) != 0;
            double delta = continuation ? moved : added;
            moved = double.NaN;
            if (delta > 0)
            {
                r = new Rect(r.X, r.Y + delta, r.Width, r.Height);
                tree.SetRaw(c, r, tree.BorderOf(c), tree.PaddingOf(c));
            }

            Box b = (FragmentKind)tree.KindOf(c) == FragmentKind.Box && tree.BoxOf(c) >= 0 ? _boxes.Make(tree.BoxOf(c)) : default;
            if (!b.IsNull && IsSpannerBox(b))
            {
                Length m = b.Values.MarginTop;
                double margin = MarginPxOf(in m, r.Width);
                double before = added;
                if (reach > boxes + Eps)
                {
                    // The spanner starts below the overflow; what follows it moves by as much as the overflow reaches past the flow.
                    double shift = Math.Max(0, reach + margin - r.Y);
                    moved = before + shift;
                    if (shift > 0)
                    {
                        tree.SetRaw(c, new Rect(r.X, r.Y + shift, r.Width, r.Height), tree.BorderOf(c), tree.PaddingOf(c));
                    }

                    added += reach - boxes;

                    _overflownSpanners.Add((c, margin));
                }

                reach = boxes = double.NegativeInfinity;
            }
            else if (b.IsNull || (b.Flags & BoxTraits.OutOfFlow) == 0)
            {
                boxes = Math.Max(boxes, r.Bottom);
                reach = Math.Max(reach, ContentReach(tree, c, r.Y));
            }
        }

        return added;
    }

    // The lowest bottom of the box at frag and of the in-flow content that overflows it visibly.
    private double ContentReach(FragmentTree tree, int frag, double top)
    {
        double reach = top + tree.BorderBoxOf(frag).Height;
        _extentStack.Clear();
        _extentStack.Add((frag, top));
        while (_extentStack.Count > 0)
        {
            (int f, double y) = _extentStack[^1];
            _extentStack.RemoveAt(_extentStack.Count - 1);
            if ((FragmentKind)tree.KindOf(f) != FragmentKind.Box || tree.BoxOf(f) < 0)
            {
                continue;
            }

            ref readonly ComputedValues v = ref _boxes.Make(tree.BoxOf(f)).Values;
            if (v.IsScrollContainer || v.HasLayoutOrPaintContainment || v.IsMulticol)
            {
                continue;
            }

            for (int g = tree.FirstChildOf(f); g >= 0; g = tree.NextSiblingOf(g))
            {
                if ((FragmentKind)tree.KindOf(g) == FragmentKind.Box && tree.BoxOf(g) >= 0 && (_boxes.Make(tree.BoxOf(g)).Flags & BoxTraits.OutOfFlow) != 0)
                {
                    continue;
                }

                Rect r = tree.BorderBoxOf(g);
                reach = Math.Max(reach, y + r.Bottom);
                _extentStack.Add((g, y + r.Y));
            }
        }

        return reach;
    }

    private bool IsEmptyPiece(int piece)
    {
        Rect r = _t.BorderBoxOf(piece);
        Insets b = _t.BorderOf(piece), p = _t.PaddingOf(piece);
        // A piece that holds only a positioned box still has to stay: the box is cut into the columns of its row.
        return r.Height <= Eps && b.Top + b.Bottom + p.Top + p.Bottom <= Eps && _t.FirstChildOf(piece) < 0;
    }

    // Finds the first spanner below root child cur reached through blocks a spanner passes: _lsPath[0..depth] is the chain of blocks from
    // cur down to the spanner's parent.
    private bool FindNestedSpanner(int cur, out int depth, out int spanner)
    {
        depth = 0;
        spanner = -1;
        if ((FragmentKind)_t.KindOf(cur) != FragmentKind.Box)
        {
            return false;
        }

        Box top = _boxes.Make(_t.BoxOf(cur));
        if (top.IsNull || !SpanPasses(top) || top.Values.ColumnSpan == ColumnSpanKind.All)
        {
            return false;
        }

        int d = 0, steps = 0;
        _lsPath[0] = cur;
        _lsIter[0] = _t.FirstChildOf(cur);
        while (d >= 0)
        {
            int c = _lsIter[d];
            if (c < 0)
            {
                d--;
                continue;
            }

            _lsIter[d] = _t.NextSiblingOf(c);
            if (++steps > 4_000_000)
            {
                return false;
            }

            if ((FragmentKind)_t.KindOf(c) != FragmentKind.Box)
            {
                continue;
            }

            Box b = _boxes.Make(_t.BoxOf(c));
            if (b.IsNull)
            {
                continue;
            }

            if (IsSpannerBox(b))
            {
                depth = d;
                spanner = c;
                return true;
            }

            if (SpanPasses(b) && d + 1 < MaxLiftDepth)
            {
                d++;
                if (d == _lsPath.Length)
                {
                    Array.Resize(ref _lsPath, d * 2);
                    Array.Resize(ref _lsIter, d * 2);
                }

                _lsPath[d] = c;
                _lsIter[d] = _t.FirstChildOf(c);
            }
        }

        return false;
    }

    private static double MarginPxOf(in Length m, double basis)
    {
        double v = m.Kind switch
        {
            LengthKind.Px => m.Value,
            LengthKind.Percent => m.Resolve(basis),
            _ => 0,
        };
        return double.IsNaN(v) || double.IsInfinity(v) ? 0 : v;
    }

    private bool[] _lsGiven = new bool[32];
    private double _liftPending;

    // Splits the blocks _lsPath[0..depth] around the spanner and moves it to the root; returns the continuation of the outermost block,
    // which may hold more spanners.
    private int LiftOne(int root, int depth, int spanner)
    {
        int n = depth + 1;
        if (_lsTop.Length < n)
        {
            Array.Resize(ref _lsTop, n * 2);
            Array.Resize(ref _lsLeft, n * 2);
            Array.Resize(ref _lsPiece, n * 2);
        }

        if (_lsGiven.Length < n)
        {
            Array.Resize(ref _lsGiven, n * 2);
        }

        double top = 0, left = 0;
        for (int i = 0; i < n; i++)
        {
            Rect r = _t.BorderBoxOf(_lsPath[i]);
            top += r.Y;
            left += r.X;
            _lsTop[i] = top;
            _lsLeft[i] = left;
            _lsGiven[i] = _boxes.Make(_t.BoxOf(_lsPath[i])).Values.Height.Kind != LengthKind.Auto;
        }

        Rect sr = _t.BorderBoxOf(spanner);
        double topS = _lsTop[depth] + sr.Y, botS = topS + sr.Height;
        Box sb = _boxes.Make(_t.BoxOf(spanner));
        double basis = _t.BorderBoxOf(_lsPath[0]).Width;
        Length marginTop = sb.Values.MarginTop, marginBottom = sb.Values.MarginBottom;
        double cutTop = Math.Max(_lsTop[depth], topS - Math.Max(0, MarginPxOf(in marginTop, basis)));
        double cutBot = botS + Math.Max(0, MarginPxOf(in marginBottom, basis));
        double spanX = _lsLeft[depth] + sr.X;

        // A block of a given height shares it among its pieces and the spanner takes none of it (Multicol 1 section 6.1), so what
        // follows the block moves down by the spanner's room; an auto block is as tall as the content it holds, which the strip
        // already counted around the spanner.
        bool anyGiven = false;
        for (int i = 0; i < n; i++)
        {
            anyGiven |= _lsGiven[i];
        }

        double extra = anyGiven ? cutBot - cutTop : 0;
        bool givenBelow = false;
        // The part of each block before the spanner ends at its top margin edge; the continuation starts below its bottom margin edge.
        for (int i = n - 1; i >= 0; i--)
        {
            int a = _lsPath[i];
            Box ab = _boxes.Make(_t.BoxOf(a));
            bool clone = ab.Values.BoxDecorationBreak == BoxDecorationBreakKind.Clone;
            Rect ar = _t.BorderBoxOf(a);
            double origBot = _lsTop[i] + ar.Height;
            Insets border = _t.BorderOf(a), pad = _t.PaddingOf(a);
            double beforeH = Math.Max(0, cutTop - _lsTop[i]);
            if (_lsGiven[i])
            {
                beforeH = Math.Min(beforeH, ar.Height);
            }

            double afterH = _lsGiven[i] ? Math.Max(0, ar.Height - beforeH) : Math.Max(0, origBot + (givenBelow ? extra : 0) - cutBot);
            givenBelow |= _lsGiven[i];
            var pr = new Rect(ar.X, i == 0 ? cutBot : 0, ar.Width, afterH);
            int piece = _t.NewPiece(a, a, pr);
            EnsureFragments(_t.Count + 16);
            _t.SetRaw(piece, pr, new Insets(clone ? border.Top : 0, border.Right, border.Bottom, border.Left), new Insets(clone ? pad.Top : 0, pad.Right, pad.Bottom, pad.Left));
            var traits = (FragmentTraits)_t.TraitsOf(piece);
            _t.SetKindFlag(piece, traits | FragmentTraits.BlockContinuesBefore);
            _lsPiece[i] = piece;
            if (_liftShift is null || _liftShift.Length < _t.Count + 16)
            {
                Array.Resize(ref _liftShift, Math.Max(_t.Count + 16, (_liftShift?.Length ?? 0) * 2));
            }

            _liftShift[piece] = cutBot - (_lsTop[i] - _liftShift[a]);
            _liftUsed = true;

            var br = new Rect(ar.X, ar.Y, ar.Width, beforeH);
            _t.SetRaw(a, br, new Insets(border.Top, border.Right, clone ? border.Bottom : 0, border.Left), new Insets(pad.Top, pad.Right, clone ? pad.Bottom : 0, pad.Left));
            _t.SetKindFlag(a, (FragmentTraits)_t.TraitsOf(a) | FragmentTraits.BlockContinuesAfter);
            _t.SetOverflowRaw(a, new Rect(0, 0, br.Width, br.Height));
        }

        // What follows the spanner in its parent, and what follows each block in its own parent, moves to the continuation.
        int upper = spanner;
        givenBelow = false;
        for (int i = n - 1; i >= 0; i--)
        {
            int a = _lsPath[i];
            int tail = _t.TruncateAfter(a, upper);
            if (i == n - 1)
            {
                _t.RemoveLastChild(a, spanner);
            }
            else
            {
                _t.AppendChild(_lsPiece[i], _lsPiece[i + 1]);
            }

            double shift = cutBot - _lsTop[i] - (givenBelow ? extra : 0);
            while (tail >= 0)
            {
                int next = _t.NextSiblingOf(tail);
                Rect cr = _t.BorderBoxOf(tail);
                _t.SetRaw(tail, new Rect(cr.X, cr.Y - shift, cr.Width, cr.Height), _t.BorderOf(tail), _t.PaddingOf(tail));
                _t.AppendChild(_lsPiece[i], tail);
                _liftMoves++;
                tail = next;
            }

            givenBelow |= _lsGiven[i];
            upper = a;
        }

        _liftPending += extra;
        _t.SetRaw(spanner, new Rect(spanX, topS, sr.Width, sr.Height), _t.BorderOf(spanner), _t.PaddingOf(spanner));
        _t.InsertAfter(_lsPath[0], spanner);
        _t.InsertAfter(spanner, _lsPiece[0]);
        return _lsPiece[0];
    }
}
