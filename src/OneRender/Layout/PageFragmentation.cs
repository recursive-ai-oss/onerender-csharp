using OneRender.Style;
using OneRender.Tree;

namespace OneRender.Layout;

/// <summary>
/// Cuts a laid-out flow into pages. The document is laid out once as a single tall strip at the page's content width (a viewport of
/// that width), and <see cref="Paginate(FragmentTree, double, double, CancellationToken)"/> then rewrites the fragment tree: the root's children become one page fragment per
/// page, each holding the pieces of the boxes that fall on it. Pages sit side by side in the tree's coordinate space, so one
/// <see cref="Painting.DisplayList"/> holds the whole document and a backend draws one region per page.
/// </summary>
public static class PageFragmentation
{
    /// <summary>
    /// Fragments the flow of <paramref name="tree"/> into pages of <paramref name="pageHeight"/> px.
    /// </summary>
    /// <param name="tree">A laid-out tree whose root was laid out at the page content width. It is rewritten in place and must not be paginated twice.</param>
    /// <param name="pageWidth">The content width in px (the width the document was laid out at).</param>
    /// <param name="pageHeight">The content height of a page in px, at least 1.</param>
    /// <param name="cancellationToken">Checked every few hundred fragments.</param>
    /// <returns>The number of pages, at least 1. Page <c>i</c> occupies the region starting at x = <see cref="PageStride"/>(<paramref name="pageWidth"/>) · <c>i</c>, y = 0, of size <paramref name="pageWidth"/> × <paramref name="pageHeight"/>.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="tree"/> is null.</exception>
    /// <exception cref="ArgumentOutOfRangeException">A size is not finite or below 1.</exception>
    /// <exception cref="OperationCanceledException">Cancelled.</exception>
    public static int Paginate(FragmentTree tree, double pageWidth, double pageHeight, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(tree);
        if (!(pageWidth >= 1) || !double.IsFinite(pageWidth))
        {
            throw new ArgumentOutOfRangeException(nameof(pageWidth));
        }

        if (!(pageHeight >= 1) || !double.IsFinite(pageHeight))
        {
            throw new ArgumentOutOfRangeException(nameof(pageHeight));
        }

        if (tree.Count == 0)
        {
            return 1;
        }

        var fragmenter = new Fragmenter();
        fragmenter.BeginPages(tree, 0, cancellationToken);
        double[] sizes = [pageHeight];
        int pages = fragmenter.PlanPages(pageWidth, sizes, false, true, Fragmenter.MaxFragmentainers, PageStride(pageWidth), out _);
        if (pages > 0)
        {
            fragmenter.Apply(tree, 0, cancellationToken);
        }

        return Math.Max(1, pages);
    }

    /// <summary>
    /// Cuts the flow into pages whose sizes depend on the page's position (first, left, right), name and blankness, as <paramref name="sizer"/>
    /// says. Page names can change a page's height, and the page names depend on where the pages break, so the plan is repeated (at most
    /// four times) until every page has the height its own name asks for; a flow that does not settle keeps the last plan.
    /// </summary>
    internal static PaginationResult Paginate(FragmentTree tree, double contentWidth, IPageSizer sizer, bool firstPageRight, int maxPages, CancellationToken cancellationToken, bool verticalRoot = false, double strideWidth = 0)
    {
        var fragmenter = new Fragmenter { BlockEndOffsets = verticalRoot };
        if (tree.Count == 0)
        {
            return new PaginationResult(1, [false], [null], false, null);
        }

        fragmenter.BeginPages(tree, 0, cancellationToken);
        double stride = PageStride(Math.Max(contentWidth, strideWidth));
        string?[] names = [];
        bool[] blank = [];
        int pages = 0;
        bool truncated = false;
        for (int round = 0; round < 2; round++)
        {
            for (int attempt = 0; attempt < 4; attempt++)
            {
                // Explicit sizes for the pages known so far, then the first/left/right pattern repeats from the last two.
                // The page after the last known one continues the last page's name (a named page runs on until another name starts), so a
                // box that needs one more page than the last plan had finds a page of its own size there.
                int n = Math.Max(3, pages + 1);
                double[] sizes = new double[n];
                for (int i = 0; i < n; i++)
                {
                    string? name = i < names.Length ? names[i] : names.Length > 0 ? names[^1] : null;
                    sizes[i] = sizer.ContentHeight(i, name, i < blank.Length && blank[i]);
                }

                pages = fragmenter.PlanPages(contentWidth, sizes, true, firstPageRight, maxPages, stride, out truncated);
                names = new string?[pages];
                blank = new bool[pages];
                bool settled = true;
                for (int i = 0; i < pages; i++)
                {
                    if ((i & 63) == 0)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                    }

                    blank[i] = fragmenter.IsBlankPage(i);
                    names[i] = blank[i] ? null : fragmenter.PageNameAt(tree, 0, fragmenter.PageStart(i));
                }

                for (int i = 0; i < pages && settled; i++)
                {
                    double want = sizer.ContentHeight(i, names[i], blank[i]);
                    double used = i < n ? sizes[i] : sizes[n - 2 + ((i - n) & 1)];
                    settled = Math.Abs(want - used) < 0.01;
                }

                if (settled)
                {
                    break;
                }
            }

            // Boxes with breaks of their own (absolutely positioned ones) move their later content to the next page, which can add pages.
            if (round == 0 && fragmenter.OpenPageAbsBreaks(tree, cancellationToken))
            {
                // The breaks were collected where the content stood before it moved.
                fragmenter = new Fragmenter { BlockEndOffsets = verticalRoot };
                fragmenter.BeginPages(tree, 0, cancellationToken);
                continue;
            }

            break;
        }

        // Flex and grid containers fragment by their own rules where every page has one size; their content moves down, which adds pages.
        if (!verticalRoot && !truncated && pages > 0 && UniformPages(sizer, names, blank, contentWidth, out double pageHeight)
            && fragmenter.UnfoldPages(tree, contentWidth, pageHeight, stride, firstPageRight, maxPages))
        {
            pages = fragmenter.PlanPages(contentWidth, [pageHeight], false, firstPageRight, maxPages, stride, out truncated);
            names = new string?[pages];
            blank = new bool[pages];
            for (int i = 0; i < pages; i++)
            {
                if ((i & 63) == 0)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                }

                blank[i] = fragmenter.IsBlankPage(i);
                names[i] = blank[i] ? null : fragmenter.PageNameAt(tree, 0, fragmenter.PageStart(i));
            }
        }

        double[]? widths = null;
        if (!verticalRoot)
        {
            // Paged Media 3 section 7: a page that is not as wide as the layout gets a page fragment of its own width.
            for (int i = 0; i < pages; i++)
            {
                if (Math.Abs(sizer.ContentWidth(i, names[i], blank[i]) - contentWidth) > 0.01)
                {
                    widths = new double[pages];
                    break;
                }
            }

            if (widths is not null)
            {
                for (int i = 0; i < pages; i++)
                {
                    widths[i] = sizer.ContentWidth(i, names[i], blank[i]);
                }
            }
        }

        fragmenter.PageWidths = widths;
        if (pages > 0)
        {
            fragmenter.Apply(tree, 0, cancellationToken);
        }

        if (pages == 0)
        {
            // Nothing to place (a frameset, say): one empty page, with its per-page arrays to match the count.
            names = [null];
            blank = [false];
        }

        return new PaginationResult(Math.Max(1, pages), blank, names, truncated, widths) { Limited = fragmenter.PieceLimitHit, ContentPages = fragmenter.ContentPages };
    }

    // Named and first pages can have sizes of their own, and content moved for one size would break wrongly on another.
    private static bool UniformPages(IPageSizer sizer, string?[] names, bool[] blank, double contentWidth, out double height)
    {
        height = sizer.ContentHeight(0, names[0], blank[0]);
        for (int i = 0; i < names.Length; i++)
        {
            if (Math.Abs(sizer.ContentHeight(i, names[i], blank[i]) - height) > 0.01 || Math.Abs(sizer.ContentWidth(i, names[i], blank[i]) - contentWidth) > 0.01)
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>
    /// Cuts a document whose root element is vertical (laid out with its flow unturned, see <see cref="FragmentTree.DeferredRootFrame"/>).
    /// Its blocks stack along the pages' horizontal axis, so it is cut like a horizontal flow in its own frame (lines of the page's height,
    /// pages of the page's width as block size) and then turned into the page's axes; each page then sits at x = i · stride like any other.
    /// </summary>
    internal static PaginationResult PaginateVertical(FragmentTree tree, FlowFrame frame, double contentWidth, IPageSizer sizer, bool firstPageRight, int maxPages, CancellationToken cancellationToken)
    {
        BoxTree boxes = tree.Boxes;
        boxes.EnterFrameViews();
        try
        {
            Fragment root = tree.Root;
            Rect physical = tree.BorderBoxOf(0);
            // The root's line length (its physical height) is the pages' content height; its block extent is what gets cut.
            tree.SetBorderBox(root, new Rect(physical.X, physical.Y, physical.Height, physical.Width));
            PaginationResult result = Paginate(tree, physical.Height, sizer, firstPageRight, maxPages, cancellationToken, true);
            // Every page is as long (in the frame's block direction) as its page area is wide, whatever its content filled.
            int page = 0;
            for (int c = tree.FirstChildOf(0); c >= 0; c = tree.NextSiblingOf(c))
            {
                if ((FragmentKind)tree.KindOf(c) == FragmentKind.Column)
                {
                    Rect lr = tree.BorderBoxOf(c);
                    double block = page < result.PageCount ? sizer.ContentHeight(page, result.Names[page], result.Blank[page]) : contentWidth;
                    tree.SetBorderBox(tree.Make(c), new Rect(lr.X, lr.Y, physical.Height, block));
                    page++;
                }
            }

            tree.MapFlowRoot(root, frame);
            // The pages sit side by side from the root's own origin; a right-to-left root had been placed against the right edge of the canvas.
            tree.SetBorderBox(root, new Rect(0, physical.Y, contentWidth, physical.Height));
            double stride = PageStride(contentWidth);
            int i = 0;
            for (int c = tree.FirstChildOf(0); c >= 0; c = tree.NextSiblingOf(c), i++)
            {
                if ((FragmentKind)tree.KindOf(c) != FragmentKind.Column)
                {
                    i--;
                    continue;
                }

                // A page is as wide as its page area (the block size it was cut to) and as tall as the root's lines.
                double pageWidth = i < result.PageCount ? sizer.ContentHeight(i, result.Names[i], result.Blank[i]) : contentWidth;
                tree.SetBorderBox(tree.Make(c), new Rect(i * stride, 0, pageWidth, physical.Height));
            }

            return result;
        }
        finally
        {
            boxes.ExitFrameViews();
        }
    }

    /// <summary>The distance between the left edges of two neighbouring pages in the tree's space: the page width plus half again, so content that overflows a page sideways does not reach the next page's region; a whole number of px, so the page regions begin on pixel boundaries and edges snap the same way on every page.</summary>
    /// <param name="pageWidth">The content width in px.</param>
    /// <returns>The stride in px.</returns>
    public static double PageStride(double pageWidth) => Math.Ceiling(pageWidth * 1.5);
}


/// <summary>Answers how tall the content area of a page is, for the page planner.</summary>
internal interface IPageSizer
{
    /// <summary>The content height in px of page <paramref name="index"/> (0-based), given its page name (null for none) and whether it is a blank page inserted for a side break.</summary>
    double ContentHeight(int index, string? name, bool blank);

    /// <summary>The content width in px of page <paramref name="index"/>, with the same arguments as <see cref="ContentHeight"/>.</summary>
    double ContentWidth(int index, string? name, bool blank);
}

/// <summary>What <see cref="PageFragmentation.Paginate(FragmentTree, double, IPageSizer, bool, int, CancellationToken, bool, double)"/> decided.</summary>
internal sealed class PaginationResult
{
    public PaginationResult(int count, bool[] blank, string?[] names, bool truncated, double[]? widths)
    {
        Widths = widths;
        PageCount = count;
        Blank = blank;
        Names = names;
        Truncated = truncated;
    }

    /// <summary>The number of pages, at least 1.</summary>
    public int PageCount { get; }

    /// <summary>Per page: a blank page inserted so a <c>left</c>/<c>right</c>/<c>recto</c>/<c>verso</c> break lands on the right side.</summary>
    public bool[] Blank { get; }

    /// <summary>Per page: the page name of its first content, or null.</summary>
    public string?[] Names { get; }

    /// <summary>Per page: the content width, or null when every page is as wide as the layout.</summary>
    public double[]? Widths { get; }

    /// <summary>True when the page limit stopped the planning; the last page then holds all the remaining content.</summary>
    public bool Truncated { get; }

    /// <summary>True when the limit on page fragments or on copies of fixed boxes was reached.</summary>
    public bool Limited { get; init; }

    /// <summary>The pages on which content of the document's own starts (0 for one page); limits that grow with a document use it.</summary>
    public int ContentPages { get; init; }
}
