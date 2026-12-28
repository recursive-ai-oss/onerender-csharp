using OneRender.Style;
using OneRender.Tree;

namespace OneRender.Layout;

internal sealed partial class Fragmenter
{
    private bool[] _pBlank = new bool[16];

    /// <summary>Whether page <paramref name="index"/> of the last <see cref="PlanPages"/> is a blank page inserted for a side break.</summary>
    internal bool IsBlankPage(int index) => _pBlank[index];

    /// <summary>The offset in the strip where page <paramref name="index"/> of the last <see cref="PlanPages"/> starts.</summary>
    internal double PageStart(int index) => _pYs[index];

    /// <summary>The offset in the strip where page <paramref name="index"/> of the last <see cref="PlanPages"/> ends.</summary>
    internal double PageEnd(int index) => _pYe[index];

    /// <summary>
    /// Finds the break points of a continuous flow: <paramref name="root"/> is the root fragment, whose children were laid out as one tall
    /// strip at the page content width. Call once, then <see cref="PlanPages"/> any number of times.
    /// </summary>
    internal void BeginPages(FragmentTree tree, int root, CancellationToken ct)
    {
        _pageRoot = root;
        _t = tree;
        _pageCt = ct;
        _repeatLimit = double.PositiveInfinity;
        _avoidLimit = double.PositiveInfinity;
        CollectPages();
    }

    // The flex and grid containers are noted as the flow is collected, for UnfoldPages.
    private void CollectPages()
    {
        _flexCollect = true;
        try
        {
            Collect(_t, _pageRoot, 0, FragmentationKind.Page, false, _pageCt);
            Finish();
        }
        finally
        {
            _flexCollect = false;
        }
    }

    /// <summary>
    /// Lets the flex and grid containers a page break crosses fragment by their own rules (CSS Flexbox 1 §12, CSS Grid 2 §13): their
    /// items break on their own and the container grows by what a break pushes down. The pages must all be <paramref name="pageHeight"/>
    /// tall, because the content is moved to fit those boundaries.
    /// </summary>
    /// <returns>True when the last plan was replaced, so the pages have to be planned again; false when the flow has no such container.</returns>
    internal bool UnfoldPages(FragmentTree tree, double contentWidth, double pageHeight, double stride, bool firstPageRight, int maxPages)
    {
        if (_flexN == 0)
        {
            return false;
        }

        _ufN = 0;
        _ufBN = 0;
        ReadOnlySpan<double> sizes = [pageHeight];
        var input = new PlanInput { Frag = _pageRoot, ColW = contentWidth };
        // Each round collects the whole document again, so the rounds are bounded; a container pushed whole counts as one too.
        for (int round = 0; round < MaxUnfolds; round++)
        {
            _pageCt.ThrowIfCancellationRequested();
            CollectPages();
            PlanPages(contentWidth, sizes, false, firstPageRight, maxPages, stride, out _);
            if (!TryUnfold(tree, ref input, _pageCt))
            {
                return true;
            }
        }

        return true;
    }

    private int _pageRoot;
    private CancellationToken _pageCt;

    /// <summary>
    /// Plans the pages of the flow collected by <see cref="BeginPages"/>. The strip is cut into pages by the rules of CSS Fragmentation 3
    /// §4.1 to §4.5 (forced breaks first, then the latest allowed break, orphans and widows, <c>break-inside</c>), and the plan is
    /// recorded for <see cref="Apply"/>, which lays the pages side by side <paramref name="stride"/> apart.
    /// </summary>
    /// <param name="contentWidth">The page content width in px.</param>
    /// <param name="stride">The distance between the left edges of neighbouring pages in the tree.</param>
    /// <param name="sizes">The content height of page 0, page 1 and so on. With <paramref name="cyclic"/> the last two entries then alternate for every later page.</param>
    /// <param name="cyclic">Whether the last two sizes repeat alternately (the left/right pattern) instead of the last one alone.</param>
    /// <param name="firstPageRight">Whether page 0 is a right-hand page (a left-to-right document); it decides blank pages for side breaks.</param>
    /// <param name="maxPages">The most pages to plan; the last one then takes all the remaining content.</param>
    /// <param name="truncated">Set when <paramref name="maxPages"/> was reached.</param>
    /// <returns>The number of pages.</returns>
    internal int PlanPages(double contentWidth, ReadOnlySpan<double> sizes, bool cyclic, bool firstPageRight, int maxPages, double stride, out bool truncated)
    {
        _nameCursors.Clear();

        // The lowest page decides, so that no page gets a group that is more than a quarter of it.
        double minH = double.PositiveInfinity, maxH = 0;
        for (int i = 0; i < sizes.Length; i++)
        {
            minH = Math.Min(minH, sizes[i]);
            maxH = Math.Max(maxH, sizes[i]);
        }

        _repeatLimit = minH / 4;
        _avoidLimit = maxH;
        if (_tallestRepeated > _repeatLimit + Eps || _shortestNotRepeated <= _repeatLimit + Eps
            || _tallestKept > _avoidLimit + Eps || _shortestTooTall <= _avoidLimit + Eps)
        {
            CollectPages();
        }

        ClearPlans();
        _cyclic = cyclic;
        _sidesOn = true;
        _firstRight = firstPageRight;
        _cap = Math.Clamp(maxPages, 1, MaxFragmentainers);
        if (_planN == _plans.Length)
        {
            Array.Resize(ref _plans, _planN * 2);
        }

        var plan = new PlanRecord
        {
            Frag = 0,
            ContentLeft = 0,
            ContentTop = 0,
            ColW = contentWidth,
            Stride = stride,
            ContentW = contentWidth,
            Rtl = false,
            RowStart = _rowN,
            RowCount = 1,
            SpanStart = _spanN,
            SpanCount = 0,
        };
        var row = new RowRecord { FkStart = _pN, ColBase = 0, H = Math.Max(1, maxH), OutY = 0 };
        truncated = false;
        if (RowHasChildren(0) || _oofEnd > 0)
        {
            double end = RowHasChildren(0) ? Math.Max(0, RowLast(0)) : 0;
            ClearRecord();
            // Absolutely positioned boxes that reach past the flow take the pages they reach (CSS Break 3 §5.1).
            double sliceEnd = Math.Max(end, _oofEnd);
            _inEnd = end;
            // The first page starts at the top of the strip, so the margin above the first box is on the page.
            SliceResult sr = Slice(0, CandidateCount, 0, sliceEnd, sizes, int.MaxValue, true);
            _inEnd = double.PositiveInfinity;
            truncated = sr.Truncated;
            if (_pBlank.Length < _pN + _fkN)
            {
                Array.Resize(ref _pBlank, Math.Max(_pN + _fkN, _pBlank.Length * 2));
            }

            for (int i = 0; i < _fkN; i++)
            {
                if (_pN == _pYs.Length)
                {
                    int n = _pN * 2;
                    Array.Resize(ref _pYs, n);
                    Array.Resize(ref _pYe, n);
                    Array.Resize(ref _pT, n);
                    Array.Resize(ref _pB, n);
                }

                if (_pBlank.Length <= _pN)
                {
                    Array.Resize(ref _pBlank, _pN * 2);
                }

                _pYs[_pN] = _fkYs[i];
                _pYe[_pN] = _fkYe[i];
                _pT[_pN] = _fkT[i];
                _pB[_pN] = _fkB[i];
                _pBlank[_pN] = _fkBlank[i];
                _pN++;
            }

            ClearRecord();
            row.FkCount = sr.Count;
        }

        if (_rowN == _rows.Length)
        {
            Array.Resize(ref _rows, _rowN * 2);
        }

        _rows[_rowN++] = row;
        plan.OutH = maxH;
        plan.Columns = row.FkCount;
        _plans[_planN++] = plan;
        _sidesOn = false;
        _cyclic = false;
        _cap = MaxFragmentainers;
        return row.FkCount;
    }

    /// <summary>
    /// Opens the forced and avoided breaks inside absolutely positioned boxes against the pages of the last plan (CSS Break 3 §5.1: such a
    /// box is fragmented with the pages like in-flow content). The content after each break moves down to the start of the next page and
    /// the box grows by what moved, so the pages are planned again afterwards.
    /// </summary>
    /// <returns>True when something moved.</returns>
    internal bool OpenPageAbsBreaks(FragmentTree tree, CancellationToken ct)
    {
        if (_planN == 0 || BlockEndOffsets)
        {
            return false;
        }

        _t = tree;
        UseBoxes(tree.Boxes);
        ComputeOofExtent(0, 0);
        bool moved = OpenAbsBreaks(0, in _plans[0], ct);
        if (moved)
        {
            ComputeOofExtent(0, 0);
        }

        return moved;
    }

    // For each node PageNameAt has walked: the strip offset asked for and the first child that reached past it, -1 for none.
    private readonly Dictionary<int, (double Y, int Child)> _nameCursors = [];

    /// <summary>
    /// The page name (Paged Media 3 §7.3) of the first in-flow content at or after strip offset <paramref name="y"/>: the used name of the
    /// innermost box reached by always taking the first child that extends past <paramref name="y"/>. Null for <c>auto</c>.
    /// </summary>
    internal string? PageNameAt(FragmentTree tree, int root, double y)
    {
        _t = tree;
        UseBoxes(tree.Boxes);
        int node = root;
        double off = 0;
        string? name = null;
        for (int depth = 0; depth < 100_000; depth++)
        {
            int next = -1;
            double nextOff = off;
            // Pages ask in order: the children that ended above an earlier page need not be looked at again.
            int first = tree.FirstChildOf(node);
            if (_nameCursors.TryGetValue(node, out (double Y, int Child) cursor) && y >= cursor.Y)
            {
                first = cursor.Child;
            }

            for (int c = first; c >= 0; c = tree.NextSiblingOf(c))
            {
                if ((FragmentKind)tree.KindOf(c) != FragmentKind.Box || !InFlowBox(c))
                {
                    continue;
                }

                Rect r = tree.BorderBoxOf(c);
                if (off + r.Bottom > y + Eps)
                {
                    next = c;
                    nextOff = off + r.Y;
                    break;
                }
            }

            _nameCursors[node] = (y, next);
            if (next < 0)
            {
                return name;
            }

            Box b = _boxes.Make(tree.BoxOf(next));
            name = b.Values.PageName;
            // The page value propagates from a box's first child whether or not the box can be cut (an overflow: hidden block still
            // has a first child); a box whose inside is not a block flow (a flex item, a replaced box) ends the search.
            if (IsMono(next, b) && !(b.Values.IsScrollContainer && b.Context is FormattingContext.Block or FormattingContext.FlowRoot))
            {
                return name;
            }

            if (node != root && (b.Values.WritingMode == WritingModeKind.HorizontalTb) != (_boxes.Make(tree.BoxOf(node)).Values.WritingMode == WritingModeKind.HorizontalTb)
                && (_boxes.Make(tree.BoxOf(root)).Values.WritingMode == WritingModeKind.HorizontalTb) != (b.Values.WritingMode == WritingModeKind.HorizontalTb))
            {
                // The names inside a flow orthogonal to the root's are ignored (Paged Media 3 section 7.3).
                return name;
            }

            node = next;
            off = nextOff;
        }

        return name;
    }
}
