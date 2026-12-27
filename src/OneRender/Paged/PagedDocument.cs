using System.Globalization;
using System.Text;
using OneRender.Layout;
using OneRender.Painting;
using OneRender.Style;
using OneRender.Text;
using OneRender.Tree;
using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Css;

namespace OneRender.Paged;

/// <summary>What <see cref="PagedDocument.Create"/> needs to turn HTML into pages.</summary>
public sealed class PagedOptions
{
    /// <summary>Creates options with the required font provider.</summary>
    /// <param name="fonts">Chooses the faces text is shaped with.</param>
    /// <exception cref="ArgumentNullException"><paramref name="fonts"/> is null.</exception>
    public PagedOptions(IFontProvider fonts)
    {
        ArgumentNullException.ThrowIfNull(fonts);
        Fonts = fonts;
    }

    /// <summary>Chooses the faces text is shaped with.</summary>
    public IFontProvider Fonts { get; }

    /// <summary>The page size and margins where no <c>@page</c> rule says otherwise. Default <see cref="PageGeometry.A4"/>.</summary>
    public PageGeometry DefaultPage { get; init; } = PageGeometry.A4;

    /// <summary>The address the document is deemed to have; relative references resolve against it. Null for none.</summary>
    public string? BaseUrl { get; init; }

    /// <summary>Returns the bytes of a style sheet, font file or image for an absolute address, or null. The engine never fetches anything.</summary>
    public Func<string, byte[]?>? Resources { get; init; }

    /// <summary>Tells the engine the natural size of replaced content such as images; null means unknown.</summary>
    public IResourceResolver? Replaced { get; init; }

    /// <summary>Supplies the images when painting; null means every image is missing.</summary>
    public IImageSource? Images { get; init; }

    /// <summary>The layout to run; null uses the engine's default.</summary>
    public ILayoutEngine? Layout { get; init; }

    /// <summary>
    /// Whether the document is rendered as if scripting were enabled. Default true: a <c>canvas</c> is a replaced element sized by its <c>width</c> and
    /// <c>height</c> attributes (the engine draws no canvas content). False renders it as with scripting disabled (HTML §15.4.2): a <c>canvas</c> is an
    /// unknown inline element and its fallback content is shown.
    /// </summary>
    public bool ScriptingEnabled { get; init; } = true;

    /// <summary>
    /// Whether the host runs the document's scripts. Default false, as the engine runs none: a <c>noscript</c> element is drawn like any other,
    /// so the fallback content of a page that expects scripts shows. True makes <c>noscript</c> <c>display: none !important</c> (HTML §15.3.1).
    /// </summary>
    public bool HostRunsScripts { get; init; }

    /// <summary>
    /// The width in CSS px of the unprintable edge of the sheet, which <c>page-margin-safety</c> (CSS Paged Media 3 section 7.6) reserves in the
    /// margins on the sheet's edges. Default 0: the property then changes nothing. Not finite or negative means 0; capped at 14,400, and on
    /// each sheet at a quarter of its shorter side.
    /// </summary>
    public double SafePrintableInset { get; init; }

    /// <summary>The values the host gives <c>env()</c> in the document (CSS Environment Variables 1), such as the safe-area insets. The default is the engine's own.</summary>
    public EnvironmentValues Environment { get; init; } = EnvironmentValues.Default;

    /// <summary>The most pages produced, 1 to 100,000. Past it the rest of the content stays on the last page and <see cref="PagedDocument.Truncated"/> is set. Default 100,000.</summary>
    public int MaxPages { get; init; } = 100_000;
}

/// <summary>One page of a <see cref="PagedDocument"/>.</summary>
/// <param name="Number">The 1-based page number (blank pages count).</param>
/// <param name="Geometry">The page size and margins that apply to it.</param>
/// <param name="IsBlank">True for a page inserted so a <c>left</c>/<c>right</c>/<c>recto</c>/<c>verso</c> break lands on the right side.</param>
/// <param name="Name">The page name from the <c>page</c> property, or null.</param>
/// <param name="IsRight">True for a right-hand page.</param>
/// <param name="ContentRegion">The part of the content display list that is this page's page area, in CSS px.</param>
public readonly record struct PageInfo(int Number, PageGeometry Geometry, bool IsBlank, string? Name, bool IsRight, RectF ContentRegion);

/// <summary>Where an element that a link can point to starts.</summary>
/// <param name="Name">The element's <c>id</c>.</param>
/// <param name="PageIndex">The 0-based page it starts on.</param>
/// <param name="Y">Its distance below the top of the page area in CSS px.</param>
public readonly record struct PageDestination(string Name, int PageIndex, double Y);

/// <summary>
/// A document laid out as pages (CSS Paged Media 3, CSS Fragmentation 3, CSS GCPM 3). The content is laid out once at the page area's
/// width and cut into pages by the block fragmenter; <c>@page</c> rules give each page its size and margins and the page-margin boxes
/// their content, which is drawn as a separate layer per page. Page numbers, <c>string()</c> and <c>target-counter()</c> are resolved by
/// laying the document out again with the numbers the first layout found, at most three times.
/// </summary>
/// <remarks>
/// The content display list holds every page side by side (page <c>i</c> starts at x = <c>i</c> · <see cref="Stride"/>); a backend draws
/// each <see cref="PageInfo.ContentRegion"/> inside the page's margins and then, or before, the page layer from
/// <see cref="GetPageLayer"/>. Not thread-safe.
/// </remarks>
public sealed partial class PagedDocument
{
    private readonly PagedOptions _options;
    private readonly PageRuleSet _rules;
    private readonly PageInfo[] _pages;
    private readonly List<PageDestination> _destinations = [];
    private readonly List<Diagnostic> _diagnostics = [];
    private readonly Dictionary<string, List<StringEntry>> _strings = new(StringComparer.Ordinal);
    private readonly Dictionary<string, List<StringEntry>> _running = new(StringComparer.Ordinal);
    private string _authorCss = string.Empty;
    private readonly Dictionary<string, ContentList> _contentCache = new(StringComparer.Ordinal);
    private readonly Dictionary<string, DisplayList> _layerCache = new(StringComparer.Ordinal);
    private readonly Dictionary<PageStyle, int> _styleIds = new(ReferenceEqualityComparer.Instance);
    private readonly string _rootCss;
    private readonly string _canvasCss;
    private readonly string _fontFaceCss;
    private readonly bool _firstRight;
    private readonly double _contentWidth;
    private readonly double _strideWidth;

    private struct StringEntry
    {
        public int Page;
        public bool AtTop;
        public string Value;
    }

    private PagedDocument(PagedOptions options, HtmlPage content, DocumentStyles styles, PageRuleSet rules, PageInfo[] pages, bool truncated, bool firstRight, double contentWidth, double strideWidth)
    {
        _options = options;
        Content = content;
        _rules = rules;
        _pages = pages;
        Truncated = truncated;
        _firstRight = firstRight;
        _contentWidth = contentWidth;
        _strideWidth = strideWidth;
        _fontFaceCss = CollectFontFaces(styles);
        _rootCss = RootCss(content, styles);
        _canvasCss = CanvasCss(content, styles);
        if (GeneratedContent.MentionsRunning(styles))
        {
            // Running elements are laid out in the page layers, which need the sheets that style them.
            var css = new StringBuilder();
            foreach (StyleSheetInfo info in styles.Sheets)
            {
                if (info.Origin == StyleOrigin.Author && css.Length < (1 << 20))
                {
                    css.Append(info.Sheet.Text).Append('\n');
                }
            }

            _authorCss = css.ToString().Replace("</", "<\\/", StringComparison.Ordinal);
        }
    }

    private static readonly string[] BackgroundProperties = ["background-color", "background-image", "background-repeat", "background-position", "background-size", "background-origin", "background-attachment"];

    // CSS Backgrounds 3 section 2.11.2: the root's background, or the body's when the root has none, paints the canvas. On paper that is the
    // page box too, over the page context's own background; read once like the root's text properties.
    private static string CanvasCss(HtmlPage content, DocumentStyles styles)
    {
        Node root = content.Document.DocumentElement;
        if (root.IsNull)
        {
            return "";
        }

        ComputedStyle source = styles.GetStyle(root);
        if (!HasBackground(source))
        {
            Node body = default;
            for (Node c = root.FirstChild; !c.IsNull; c = c.NextSibling)
            {
                if (c.IsElement && c.TagName.Equals("body", StringComparison.OrdinalIgnoreCase))
                {
                    body = c;
                    break;
                }
            }

            if (body.IsNull || !HasBackground(styles.GetStyle(body)))
            {
                return "";
            }

            source = styles.GetStyle(body);
        }

        var sb = new StringBuilder();
        foreach (string p in BackgroundProperties)
        {
            string v = source.GetPropertyValue(p);
            if (v.Length > 0 && v.Length < 2048)
            {
                sb.Append(p).Append(':').Append(Attr(v)).Append(';');
            }
        }

        return sb.ToString();
    }

    private static bool HasBackground(ComputedStyle s)
    {
        string image = s.GetPropertyValue("background-image");
        string color = s.GetPropertyValue("background-color");
        return (image.Length > 0 && !image.Equals("none", StringComparison.OrdinalIgnoreCase)) || (color.Length > 0 && !color.Equals("transparent", StringComparison.OrdinalIgnoreCase) && !color.Replace(" ", string.Empty, StringComparison.Ordinal).EndsWith(",0)", StringComparison.Ordinal));
    }

    // The root's text properties, which the margin boxes inherit; read once so the cascade does not have to stay in memory.
    private static string RootCss(HtmlPage content, DocumentStyles styles)
    {
        Node root = content.Document.DocumentElement;
        if (root.IsNull)
        {
            return "";
        }

        ComputedStyle rs = styles.GetStyle(root);
        var sb = new StringBuilder();
        foreach (string p in InheritedRootProperties)
        {
            string v = rs.GetPropertyValue(p);
            if (v.Length > 0 && v.Length < 512)
            {
                sb.Append(p).Append(':').Append(Attr(v)).Append(';');
            }
        }

        return sb.ToString();
    }

    /// <summary>The laid-out content: its fragment tree has one page fragment per page, side by side.</summary>
    public HtmlPage Content { get; }

    /// <summary>The number of pages, at least 1.</summary>
    public int PageCount => _pages.Length;

    /// <summary>The distance between the left edges of neighbouring pages in the content's space, in CSS px.</summary>
    public double Stride => PageFragmentation.PageStride(_strideWidth);

    /// <summary>True when <see cref="PagedOptions.MaxPages"/> was reached; the last page then holds all the remaining content.</summary>
    public bool Truncated { get; }

    /// <summary>The elements that a link in the document points to with <c>#id</c>, and where they start.</summary>
    public IReadOnlyList<PageDestination> Destinations => _destinations;

    /// <summary>What the layout, the page rules and the page layers approximated or left out.</summary>
    public IReadOnlyList<Diagnostic> Diagnostics => _diagnostics;

    /// <summary>The page at the 0-based <paramref name="index"/>.</summary>
    /// <param name="index">0 to <see cref="PageCount"/> − 1.</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="index"/> is out of range.</exception>
    public PageInfo GetPage(int index)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(index);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(index, _pages.Length);
        return _pages[index];
    }

    /// <summary>
    /// Parses <paramref name="html"/>, cascades it for print media, lays it out and cuts it into pages.
    /// </summary>
    /// <param name="html">The document source, decoded to text.</param>
    /// <param name="options">Fonts, page defaults and resource hooks.</param>
    /// <param name="cancellationToken">Cancels the work.</param>
    /// <returns>The paged document.</returns>
    /// <exception cref="ArgumentNullException">An argument is null.</exception>
    /// <exception cref="ArgumentOutOfRangeException">The default page or <see cref="PagedOptions.MaxPages"/> is out of range.</exception>
    /// <exception cref="OperationCanceledException">Cancelled.</exception>
    public static PagedDocument Create(string html, PagedOptions options, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(html);
        ArgumentNullException.ThrowIfNull(options);
        PageGeometry def = options.DefaultPage;
        if (!(def.ContentWidth >= 1) || !(def.ContentHeight >= 1) || !double.IsFinite(def.Width) || !double.IsFinite(def.Height) || def.Width > 14400 || def.Height > 14400)
        {
            throw new ArgumentOutOfRangeException(nameof(options), "The default page must leave a page area of at least 1 px and be at most 14,400 px.");
        }

        ArgumentOutOfRangeException.ThrowIfLessThan(options.MaxPages, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(options.MaxPages, 100_000);
        Document doc = Document.Parse(html, null, cancellationToken);
        HtmlPageOptions Layout(double w, double h) => new(options.Fonts)
        {
            ViewportWidth = w,
            ViewportHeight = h,
            BaseUrl = options.BaseUrl,
            StylesheetBytes = options.Resources,
            Replaced = options.Replaced,
            Images = options.Images,
            DevicePixelRatio = 1,
            Layout = options.Layout,
            ScriptingEnabled = options.ScriptingEnabled,
            HostRunsScripts = options.HostRunsScripts,
            Environment = options.Environment,
            PrintMedia = true,
            DeferRootFlowMap = true,
            // Media queries see the default page area, not the size an @page rule picks, so a rule that sets the size cannot change
            // which rules apply to it (the way shipping browsers evaluate width and height in print).
            MediaWidth = options.DefaultPage.ContentWidth,
            MediaHeight = options.DefaultPage.ContentHeight,
        };

        HtmlPageOptions layoutOptions = Layout(def.ContentWidth, def.ContentHeight);
        DocumentStyles styles = HtmlPage.CreateStyles(doc, layoutOptions, cancellationToken);
        Node root = doc.DocumentElement;
        double em = 16;
        bool rtl = false;
        bool rootHidden = false;
        string writingMode = "horizontal-tb";
        if (!root.IsNull)
        {
            ComputedStyle rs = styles.GetStyle(root);
            rootHidden = rs.GetPropertyValue("display").Equals("none", StringComparison.OrdinalIgnoreCase);
            writingMode = rs.GetPropertyValue("writing-mode");
            string fs = rs.GetPropertyValue("font-size");
            if (fs.EndsWith("px", StringComparison.Ordinal) && double.TryParse(fs.AsSpan(0, fs.Length - 2), NumberStyles.Float, CultureInfo.InvariantCulture, out double fpx) && fpx > 0)
            {
                em = fpx;
            }

            rtl = rs.GetPropertyValue("direction").Equals("rtl", StringComparison.OrdinalIgnoreCase);
        }

        if (writingMode.Length == 0)
        {
            writingMode = "horizontal-tb";
        }

        PageRuleSet rules = PageRuleSet.Parse(styles, styles.Context.Media, def, em, options.SafePrintableInset, cancellationToken);
        rules.WritingMode = writingMode;
        rules.Rtl = rtl;
        bool firstRight = !rtl;
        PageStyle first = rules.Resolve(null, 0, firstRight, false);
        double cw = first.Geometry.ContentWidth, ch = first.Geometry.ContentHeight;
        if (Math.Abs(cw - def.ContentWidth) > 0.01 || Math.Abs(ch - def.ContentHeight) > 0.01)
        {
            // Media queries and viewport units see the page area of the first page.
            layoutOptions = Layout(cw, ch);
            styles = HtmlPage.CreateStyles(doc, layoutOptions, cancellationToken);
            rules = PageRuleSet.Parse(styles, styles.Context.Media, def, em, options.SafePrintableInset, cancellationToken);
            rules.WritingMode = writingMode;
            rules.Rtl = rtl;
        }

        var refs = new ReferenceTable();
        var sizer = new RuleSizer(rules, firstRight);
        HtmlPage page = null!;
        PaginationResult pr = null!;
        double strideWidth = cw;
        double stride = PageFragmentation.PageStride(strideWidth);
        bool unstable = false;
        double[]? deltas = null;
        bool restarted = false;
        const int MaxPasses = 4;
        for (int pass = 0; pass < MaxPasses; pass++)
        {
            refs.NeedsPages = false;
            layoutOptions.PageWidthDeltas = deltas;
            page = HtmlPage.BuildFromStyles(doc, styles, layoutOptions, refs, cancellationToken);
            FlowFrame rootFrame = page.Fragments.DeferredRootFrame;
            bool horizontal = rootFrame == FlowFrame.HorizontalTb;
            stride = PageFragmentation.PageStride(strideWidth);
            pr = horizontal
                ? PageFragmentation.Paginate(page.Fragments, cw, sizer, firstRight, options.MaxPages, cancellationToken, false, strideWidth)
                : PageFragmentation.PaginateVertical(page.Fragments, rootFrame, cw, new RuleSizer(rules, firstRight, true), firstRight, options.MaxPages, cancellationToken);
            bool depends = page.UsedPageReferences || refs.NeedsPages;

            // Media queries and viewport units see the first page's area. Its name is only known once the flow is cut (it is the name of the
            // first content), so a first page of another size than the guess made from the unnamed page lays the document out again.
            if (!restarted && pr.Names[0] is not null)
            {
                PageGeometry g0 = rules.Resolve(pr.Names[0], 0, firstRight, pr.Blank[0]).Geometry;
                if (Math.Abs(g0.ContentWidth - cw) > 0.01 || Math.Abs(g0.ContentHeight - ch) > 0.01)
                {
                    restarted = true;
                    cw = g0.ContentWidth;
                    ch = g0.ContentHeight;
                    layoutOptions = Layout(cw, ch);
                    styles = HtmlPage.CreateStyles(doc, layoutOptions, cancellationToken);
                    rules = PageRuleSet.Parse(styles, styles.Context.Media, def, em, options.SafePrintableInset, cancellationToken);
                    rules.WritingMode = writingMode;
                    rules.Rtl = rtl;
                    sizer = new RuleSizer(rules, firstRight);
                    deltas = null;
                    strideWidth = cw;
                    pass = -1;
                    continue;
                }
            }

            // Paged Media 3 section 7: the blocks that start on a page of another width are laid out at that page's width, which moves the
            // page breaks, so the widths are settled by laying out again.
            double[]? next = horizontal ? WidthDeltas(page.Fragments, pr.Widths, cw) : null;
            bool layoutChanged = !SameDeltas(deltas, next);
            if (pr.Widths is { } pageWidths)
            {
                foreach (double pw in pageWidths)
                {
                    if (pw > strideWidth + 0.01)
                    {
                        strideWidth = pw;
                        layoutChanged = true;
                    }
                }
            }

            deltas = next;
            if (!depends && !layoutChanged)
            {
                break;
            }

            bool changed = depends && UpdateTargets(refs, page, pr.PageCount, stride);
            if (pass > 0 && !changed && !layoutChanged)
            {
                unstable = false;
                break;
            }

            unstable = pass == MaxPasses - 1 && changed;
        }

        stride = PageFragmentation.PageStride(strideWidth);
        var pages = new PageInfo[pr.PageCount];
        for (int i = 0; i < pages.Length; i++)
        {
            bool right = IsRightPage(i, firstRight);
            PageStyle ps = rules.Resolve(pr.Names[i], i, right, pr.Blank[i]);
            double regionW = pr.Widths is { } ws && i < ws.Length ? ws[i] : cw;
            pages[i] = new PageInfo(i + 1, ps.Geometry, pr.Blank[i], pr.Names[i], right, new RectF((float)(i * stride), 0, (float)regionW, (float)ps.Geometry.ContentHeight));
        }

        if (page.Fragments.DeferredRootFrame == FlowFrame.HorizontalTb)
        {
            var heights = new double[pages.Length];
            for (int i = 0; i < heights.Length; i++)
            {
                heights[i] = pages[i].Geometry.ContentHeight;
            }

            page.Fragments.PageAreaHeights = heights;
        }

        var result = new PagedDocument(options, page, styles, rules, pages, pr.Truncated, firstRight, cw, strideWidth);
        result._rootHidden = rootHidden;
        result._fragmentsLimited = pr.Limited;
        result.ContentPages = pr.ContentPages;
        if (!root.IsNull)
        {
            foreach (KeyValuePair<string, int> kv in ParseRootCounters(styles.GetStyle(root).GetPropertyValue("counter-reset")))
            {
                result.DocumentCounters[kv.Key] = kv.Value;
            }
        }

        result.Finish(refs, stride, unstable, cancellationToken);
        return result;
    }

    // Paged Media 3 section 3.2 with CSS Display 3 section 2.5: a root element with display: none leaves nothing to print, so the page
    // boxes paint no background, border or margin content either.
    private bool _rootHidden;
    private bool _fragmentsLimited;

    // The pages on which content of the document's own starts (0 for one page).
    internal int ContentPages { get; private set; }

    // The counters the root element resets (the document's counters when the pages begin); names alone start at 0.
    private static Dictionary<string, int> ParseRootCounters(string raw)
    {
        var map = new Dictionary<string, int>(StringComparer.Ordinal);
        string[] parts = raw.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        for (int i = 0; i < parts.Length && map.Count < 64; i++)
        {
            string name = parts[i];
            if (name.Equals("none", StringComparison.OrdinalIgnoreCase) || name.Equals("page", StringComparison.OrdinalIgnoreCase) || name.Equals("pages", StringComparison.OrdinalIgnoreCase) || int.TryParse(name, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out _))
            {
                continue;
            }

            int value = 0;
            if (i + 1 < parts.Length && int.TryParse(parts[i + 1], NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out int n))
            {
                value = n;
                i++;
            }

            map[name] = value;
        }

        return map;
    }

    private static bool IsRightPage(int index, bool firstRight) => ((index & 1) == 0) == firstRight;

    // For a vertical root the pages are cut along their width, which is the block size there.
    private sealed class RuleSizer(PageRuleSet rules, bool firstRight, bool vertical = false) : IPageSizer
    {
        public double ContentHeight(int index, string? name, bool blank)
        {
            PageGeometry g = rules.Resolve(name, index, IsRightPage(index, firstRight), blank).Geometry;
            return vertical ? g.ContentWidth : g.ContentHeight;
        }

        public double ContentWidth(int index, string? name, bool blank) => rules.Resolve(name, index, IsRightPage(index, firstRight), blank).Geometry.ContentWidth;
    }

    private static bool SameDeltas(double[]? a, double[]? b)
    {
        if (a is null || b is null)
        {
            return a is null && b is null;
        }

        if (a.Length != b.Length)
        {
            return false;
        }

        for (int i = 0; i < a.Length; i++)
        {
            if (double.IsNaN(a[i]) != double.IsNaN(b[i]) || Math.Abs(a[i] - b[i]) > 0.01)
            {
                return false;
            }
        }

        return true;
    }

    // For each box in the first two levels below a page (the body and its children), the width its start page adds to the
    // layout width (NaN for the other boxes); null when every page is as wide as the layout. The first page a box appears on is the one it starts on.
    private static double[]? WidthDeltas(FragmentTree tree, double[]? widths, double cw)
    {
        if (widths is null)
        {
            return null;
        }

        var deltas = new double[tree.Boxes.Count];
        Array.Fill(deltas, double.NaN);
        var seen = new bool[deltas.Length];
        bool any = false;
        int page = 0;
        for (int c = tree.FirstChildOf(0); c >= 0; c = tree.NextSiblingOf(c))
        {
            if ((FragmentKind)tree.KindOf(c) != FragmentKind.Column)
            {
                continue;
            }

            double delta = (page < widths.Length ? widths[page] : cw) - cw;
            MarkStarts(tree, c, 2, delta, deltas, seen, ref any);
            page++;
        }

        return any ? deltas : null;
    }

    private static void MarkStarts(FragmentTree tree, int parent, int depth, double delta, double[] deltas, bool[] seen, ref bool any)
    {
        for (int c = tree.FirstChildOf(parent); c >= 0; c = tree.NextSiblingOf(c))
        {
            if ((FragmentKind)tree.KindOf(c) != FragmentKind.Box)
            {
                continue;
            }

            int box = tree.BoxOf(c);
            if (box >= 0 && box < deltas.Length && !seen[box])
            {
                seen[box] = true;
                deltas[box] = delta;
                any |= delta != 0;
            }

            if (depth > 1)
            {
                MarkStarts(tree, c, depth - 1, delta, deltas, seen, ref any);
            }
        }
    }

    // The page each id'd element starts on (1-based), for target-counter(); true when any of them, or the page count, changed.
    private static bool UpdateTargets(ReferenceTable refs, HtmlPage page, int pageCount, double stride)
    {
        bool changed = refs.Pages != pageCount;
        refs.Pages = pageCount;
        foreach (ReferenceTable.Target t in refs.Targets.Values)
        {
            int p = 0;
            if (page.Fragments.TryGetFirstBorderBox(t.Element, out Rect r))
            {
                p = Math.Clamp((int)Math.Floor((r.X + 0.5) / stride), 0, pageCount - 1) + 1;
            }

            if (p != t.Page)
            {
                t.Page = p;
                changed = true;
            }
        }

        return changed;
    }

    private void Finish(ReferenceTable refs, double stride, bool unstable, CancellationToken ct)
    {
        _diagnostics.AddRange(Content.Styled.Diagnostics.Items);
        _diagnostics.AddRange(_rules.Diagnostics.Items);
        if (Truncated)
        {
            _diagnostics.Add(new Diagnostic(DiagnosticKind.LimitExceeded, "the document needs more than " + _options.MaxPages + " pages; the rest of the content is on the last page"));
        }

        if (_fragmentsLimited)
        {
            _diagnostics.Add(new Diagnostic(DiagnosticKind.LimitExceeded, "too many page fragments; some boxes are not cut or are not repeated on every page"));
        }

        if (unstable)
        {
            _diagnostics.Add(new Diagnostic(DiagnosticKind.Unsupported, "page numbers in the content did not settle after three layouts; the last ones are used"));
        }

        for (int i = 0; i < _pages.Length; i++)
        {
            if (Math.Abs(_pages[i].Geometry.ContentWidth - _pages[i].ContentRegion.Width) > 0.5)
            {
                _diagnostics.Add(new Diagnostic(DiagnosticKind.Unsupported, "page " + (i + 1) + " has a page area " + CssNumber(_pages[i].Geometry.ContentWidth) + " px wide but the content is laid out at " + CssNumber(_pages[i].ContentRegion.Width) + " px; it is cut or padded to fit"));
                break;
            }
        }

        // string-set assignments by the page they land on.
        foreach (StringSetEvent e in refs.StringSets)
        {
            if (!Content.Fragments.TryGetFirstBorderBox(e.Element, out Rect r))
            {
                continue;
            }

            int p = Math.Clamp((int)Math.Floor((r.X + 0.5) / stride), 0, _pages.Length - 1);
            if (!_strings.TryGetValue(e.Name, out List<StringEntry>? list))
            {
                list = [];
                _strings[e.Name] = list;
            }

            list.Add(new StringEntry { Page = p, AtTop = r.Y < 1, Value = e.Value });
        }

        CollectRunning(refs, stride, ct);
        CollectDestinations(stride, ct);
    }

    // GCPM 3 section 3.2: each running element is assigned to the page where it would have appeared in the flow. It generates no box, so
    // that is the page (and whether the top) of the next box that follows it in document order, or the last page when none does.
    private void CollectRunning(ReferenceTable refs, double stride, CancellationToken ct)
    {
        if (refs.Running.Count == 0)
        {
            return;
        }

        foreach (RunningEvent e in refs.Running)
        {
            ct.ThrowIfCancellationRequested();
            int page = _pages.Length - 1;
            bool atTop = false;
            Node n = e.Element;
            for (int step = 0; step < 20_000; step++)
            {
                n = n.NextInDocumentOrder(default);
                if (n.IsNull)
                {
                    break;
                }

                if (n.IsElement && !e.Element.Contains(n) && Content.Fragments.TryGetFirstBorderBox(n, out Rect r))
                {
                    page = Math.Clamp((int)Math.Floor((r.X + 0.5) / stride), 0, _pages.Length - 1);
                    atTop = r.Y < 1;
                    break;
                }
            }

            string? markup = RunningMarkup.Serialize(e.Element);
            if (markup is null)
            {
                _diagnostics.Add(new Diagnostic(DiagnosticKind.LimitExceeded, "running element '" + e.Name + "' has more than " + RunningMarkup.MaxNodes + " nodes or is too large; it is not used"));
                continue;
            }

            if (!_running.TryGetValue(e.Name, out List<StringEntry>? list))
            {
                list = [];
                _running[e.Name] = list;
            }

            list.Add(new StringEntry { Page = page, AtTop = atTop, Value = markup });
        }
    }

    // Elements that "#id" links point to, with the page and offset where each starts.
    private void CollectDestinations(double stride, CancellationToken ct)
    {
        Document doc = Content.Document;
        Node root = doc.DocumentElement;
        if (root.IsNull)
        {
            return;
        }

        var wanted = new HashSet<string>(StringComparer.Ordinal);
        var stack = new Stack<Node>();
        stack.Push(root);
        int visited = 0;
        while (stack.Count > 0)
        {
            if ((++visited & 1023) == 0)
            {
                ct.ThrowIfCancellationRequested();
            }

            Node n = stack.Pop();
            if (n.IsElement && n.LocalName is "a" or "area")
            {
                string? href = n.GetAttribute("href");
                if (href is { Length: > 1 } && href[0] == '#' && wanted.Count < 100_000)
                {
                    wanted.Add(Uri.UnescapeDataString(href[1..]));
                }
            }

            for (Node c = n.FirstChild; !c.IsNull; c = c.NextSibling)
            {
                if (c.IsElement)
                {
                    stack.Push(c);
                }
            }
        }

        foreach (string id in wanted)
        {
            Node target = doc.GetElementById(id);
            if (target.IsNull || !Content.Fragments.TryGetFirstBorderBox(target, out Rect r))
            {
                continue;
            }

            int p = Math.Clamp((int)Math.Floor((r.X + 0.5) / stride), 0, _pages.Length - 1);
            _destinations.Add(new PageDestination(id, p, Math.Max(0, r.Y)));
        }

        _destinations.Sort(static (a, b) =>
        {
            int d = a.PageIndex.CompareTo(b.PageIndex);
            return d != 0 ? d : string.CompareOrdinal(a.Name, b.Name);
        });
    }

    private static string CssNumber(double v) => v.ToString("0.##", CultureInfo.InvariantCulture);

    /// <summary>Paints the content of every page into <paramref name="list"/>, which is cleared first.</summary>
    /// <param name="list">The list to fill; page <c>i</c> lies in <see cref="PageInfo.ContentRegion"/>.</param>
    /// <param name="painter">A painter to reuse; null makes a new one.</param>
    /// <param name="tags">Whether the list carries semantic tag scopes (for tagged PDF).</param>
    /// <param name="cancellationToken">Cancels the painting.</param>
    /// <exception cref="ArgumentNullException"><paramref name="list"/> is null.</exception>
    public void PaintContent(DisplayList list, Painter? painter = null, bool tags = false, CancellationToken cancellationToken = default) =>
        PaintContent(list, 0, painter, tags, cancellationToken);

    /// <summary>Paints the content of every page into <paramref name="list"/>, which is cleared first, shifted left by <paramref name="originX"/> px.</summary>
    /// <param name="list">The list to fill.</param>
    /// <param name="originX">The content-space x that becomes x = 0 of the list, so a backend with a narrower surface can draw the pages from one on (page <c>i</c> starts at <see cref="PageInfo.ContentRegion"/> x minus this). 0 paints in content space.</param>
    /// <param name="painter">A painter to reuse; null makes a new one.</param>
    /// <param name="tags">Whether the list carries semantic tag scopes (for tagged PDF).</param>
    /// <param name="cancellationToken">Cancels the painting.</param>
    /// <exception cref="ArgumentNullException"><paramref name="list"/> is null.</exception>
    public void PaintContent(DisplayList list, double originX, Painter? painter = null, bool tags = false, CancellationToken cancellationToken = default) =>
        PaintContent(list, originX, 0, painter, tags, cancellationToken);

    /// <summary>Paints the content of every page into <paramref name="list"/>, which is cleared first, shifted left by <paramref name="originX"/> px and up by <paramref name="originY"/> px.</summary>
    /// <param name="list">The list to fill.</param>
    /// <param name="originX">The content-space x that becomes x = 0 of the list. 0 paints in content space.</param>
    /// <param name="originY">The content-space y that becomes y = 0 of the list, so a page whose content starts at a fractional offset (a margin of 2 cm) can be drawn there. 0 paints in content space.</param>
    /// <param name="painter">A painter to reuse; null makes a new one.</param>
    /// <param name="tags">Whether the list carries semantic tag scopes (for tagged PDF).</param>
    /// <param name="cancellationToken">Cancels the painting.</param>
    /// <exception cref="ArgumentNullException"><paramref name="list"/> is null.</exception>
    public void PaintContent(DisplayList list, double originX, double originY, Painter? painter = null, bool tags = false, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(list);
        var areas = new RectF[_pages.Length];
        for (int i = 0; i < areas.Length; i++)
        {
            areas[i] = _pages[i].ContentRegion;
        }

        (painter ?? new Painter()).Paint(
            Content.Fragments,
            list,
            new PaintOptions(_contentWidth, _pages[0].Geometry.ContentHeight)
            {
                OriginX = originX,
                OriginY = originY,
                PageAreas = areas,
                Scroll = Content.Scroll,
                Images = _options.Images,
                Fonts = _options.Fonts,
                DevicePixelRatio = 1,
                Tags = tags,
                BaseUrl = _options.BaseUrl,
                Frames = Content.NestedFrames,
            },
            cancellationToken);
    }

    // @font-face rules of the document, as text, so the page layers can use the same web fonts.
    private static string CollectFontFaces(DocumentStyles styles)
    {
        var sb = new StringBuilder();
        var stack = new Stack<IEnumerator<CssNode>>();
        foreach (StyleSheetInfo info in styles.Sheets)
        {
            if (info.Origin == StyleOrigin.UserAgent)
            {
                continue;
            }

            stack.Push(((IEnumerable<CssNode>)info.Sheet.Rules).GetEnumerator());
            while (stack.Count > 0)
            {
                IEnumerator<CssNode> rules = stack.Peek();
                if (!rules.MoveNext())
                {
                    rules.Dispose();
                    stack.Pop();
                    continue;
                }

                CssNode node = rules.Current;
                if (node.Kind != CssNodeKind.AtRule)
                {
                    continue;
                }

                if (node.AtRuleKind == AtRuleKind.FontFace && sb.Length < (1 << 18))
                {
                    sb.Append(node.Raw).Append('\n');
                }
                else if (node.HasBlock && stack.Count < 8 && (node.AtRuleKind == AtRuleKind.Layer || (node.AtRuleKind == AtRuleKind.Supports && HtmlPage.SupportsHolds(node))))
                {
                    stack.Push(node.Rules.GetEnumerator());
                }
            }
        }

        return sb.ToString();
    }
}
