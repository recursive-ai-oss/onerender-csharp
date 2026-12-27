using System.IO;
using OneRender.Image;
using OneRender.Layout;
using OneRender.Paged;
using OneRender.Painting;
using OneRender.Text;

namespace OneRender.Pdf;

/// <summary>Options for <see cref="HtmlPdf"/>.</summary>
public sealed class HtmlPdfOptions
{
    /// <summary>Page size and margins. Default <see cref="PdfPageSetup.A4"/>.</summary>
    public PdfPageSetup Page { get; init; } = PdfPageSetup.A4;

    /// <summary>
    /// How the file is written. When <see cref="PdfOutputOptions.Title"/> is null the document's <c>&lt;title&gt;</c> is used, and when
    /// <see cref="PdfOutputOptions.Language"/> is null the <c>lang</c> attribute of the root element.
    /// </summary>
    public PdfOutputOptions Output { get; init; } = new();

    /// <summary>The address the document is deemed to have, for resolving relative references. Default none.</summary>
    public string? BaseUrl { get; init; }

    /// <summary>
    /// Supplies the bytes of a style sheet, a font file or an image by absolute address, or null when the host does not have it. The
    /// renderer never fetches anything. Default none.
    /// </summary>
    public Func<string, byte[]?>? Resources { get; init; }

    /// <summary>The fonts to use; null uses the packaged fonts through <see cref="FontProviders.ForCurrentThread"/>.</summary>
    public IFontProvider? Fonts { get; init; }

    /// <summary>The layout to run; null uses the engine's default.</summary>
    public ILayoutEngine? Layout { get; init; }

    /// <summary>
    /// Whether the document is rendered as if scripting were enabled. Default true: a <c>canvas</c> is a replaced element sized by its <c>width</c> and
    /// <c>height</c> attributes (the engine draws no canvas content). False renders it as with scripting disabled (HTML §15.4.2): a <c>canvas</c> is an
    /// unknown inline element and its fallback content is shown.
    /// </summary>
    public bool ScriptingEnabled { get; init; } = true;

    /// <summary>
    /// Writes an outline (bookmarks) with one entry per heading, nested by heading level. Default null: no outline. See
    /// <see cref="PdfOutlineOptions"/>.
    /// </summary>
    public PdfOutlineOptions? Outline { get; init; }
}

/// <summary>Which headings become bookmarks when <see cref="HtmlPdfOptions.Outline"/> is set.</summary>
/// <remarks>
/// Entries are the rendered <c>h1</c> to <c>h6</c> elements in document order, titled with their text (white space collapsed, at most 256
/// characters), and go to the place where the heading starts. A heading that is not rendered (<c>display: none</c>) or has no text makes
/// no entry. A level that skips (an <c>h3</c> straight after an <c>h1</c>) nests one step deeper than the entry before it, because an
/// outline cannot skip a level.
/// </remarks>
public sealed class PdfOutlineOptions
{
    /// <summary>The shallowest heading level that makes an entry, 1 to 6. Default 1.</summary>
    public int MinLevel { get; init; } = 1;

    /// <summary>The deepest heading level that makes an entry, 1 to 6. Default 6.</summary>
    public int MaxLevel { get; init; } = 6;

    /// <summary>The most entries written; later headings are left out with a diagnostic. Default 10,000.</summary>
    public int MaxEntries { get; init; } = 10_000;

    internal void Validate()
    {
        if (MinLevel < 1 || MinLevel > 6)
        {
            throw new ArgumentOutOfRangeException(nameof(MinLevel), "The heading level must be 1 to 6.");
        }

        if (MaxLevel < MinLevel || MaxLevel > 6)
        {
            throw new ArgumentOutOfRangeException(nameof(MaxLevel), "The deepest level must be 1 to 6 and not above the shallowest.");
        }

        if (MaxEntries < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(MaxEntries));
        }
    }
}

/// <summary>What <see cref="HtmlPdf.ToPdf(string, Stream, HtmlPdfOptions, CancellationToken)"/> did.</summary>
/// <param name="PageCount">The number of pages written.</param>
/// <param name="Diagnostics">What the layout, painter and writer approximated or left out.</param>
public sealed record HtmlPdfResult(int PageCount, IReadOnlyList<Diagnostic> Diagnostics);

/// <summary>
/// The happy path: HTML in, a tagged PDF out, in one call. It is built only on the public low level (<see cref="HtmlPage"/>,
/// <see cref="PageFragmentation"/>, <see cref="Painter"/>, <see cref="DisplayListPdfWriter"/>); a caller who needs control uses those.
/// </summary>
/// <remarks>
/// The document is laid out for print media and cut into pages as <see cref="PagedDocument"/> does: <c>@page</c> rules give the page size
/// and margins (<see cref="HtmlPdfOptions.Page"/> is the default where no rule does), page-margin boxes carry running headers, footers and
/// page numbers, and links to <c>#id</c> become links to the page where the element starts.
/// </remarks>
public static class HtmlPdf
{
    /// <summary>Renders <paramref name="html"/> to PDF, writing to <paramref name="output"/> page by page.</summary>
    /// <param name="html">The document source, decoded to text.</param>
    /// <param name="output">Where the PDF goes. Closed afterwards unless <see cref="PdfOutputOptions.LeaveOpen"/> is set.</param>
    /// <param name="options">Page, output and hooks; null for the defaults.</param>
    /// <param name="cancellationToken">Cancels the render; the output is then incomplete.</param>
    /// <returns>The page count and the diagnostics.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="html"/> or <paramref name="output"/> is null.</exception>
    /// <exception cref="ArgumentOutOfRangeException">The page setup or an option is out of range.</exception>
    /// <exception cref="PdfRenderException">A limit is reached or a requested profile's rules are broken.</exception>
    /// <exception cref="OperationCanceledException">Cancelled.</exception>
    public static HtmlPdfResult ToPdf(string html, Stream output, HtmlPdfOptions? options = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(html);
        ArgumentNullException.ThrowIfNull(output);
        options ??= new HtmlPdfOptions();
        PdfPageSetup setup = options.Page;
        setup.Validate();
        options.Outline?.Validate();

        var images = new ImageStore(options.Resources ?? (static _ => null), options.BaseUrl) { MaxDecodedBytes = options.Output.MaxDecodedImageBytes, Private = true }; // a data: address needs no host
        var pagedOptions = new PagedOptions(options.Fonts ?? FontProviders.ForCurrentThread())
        {
            DefaultPage = new PageGeometry(setup.Width, setup.Height, setup.MarginTop, setup.MarginRight, setup.MarginBottom, setup.MarginLeft),
            Images = images,
            Replaced = images,
            BaseUrl = options.BaseUrl,
            Resources = options.Resources,
            Layout = options.Layout,
            ScriptingEnabled = options.ScriptingEnabled,
            MaxPages = Math.Min(options.Output.MaxPages, 100_000),
        };
        PagedDocument doc = PagedDocument.Create(html, pagedOptions, cancellationToken);
        if (doc.Truncated)
        {
            throw new PdfRenderException("The document would have more than " + options.Output.MaxPages + " pages.");
        }

        var list = new DisplayList();
        var diagnostics = new List<Diagnostic>();
        CompactHeap(doc.PageCount);
        PdfOutputOptions o;
        try
        {
            o = PaintAll(doc, list, options, diagnostics, cancellationToken);
        }
        catch (DisplayListLimitException ex)
        {
            throw new PdfRenderException("The document is too large to draw: " + ex.Message, ex);
        }

        CompactHeap(doc.PageCount);
        using var writer = new DisplayListPdfWriter(output, o, images);
        var names = new List<string>(doc.Destinations.Count);
        foreach (PageDestination d in doc.Destinations)
        {
            names.Add(d.Name);
        }

        writer.DeclareDestinations(names);
        writer.UnchangingList = list;
        writer.ContentPages = doc.ContentPages;
        int next = 0;
        for (int i = 0; i < doc.PageCount; i++)
        {
            PageInfo p = doc.GetPage(i);
            PageGeometry g = p.Geometry;
            // A page-orientation in the document's @page turns that page; otherwise the page option's turn applies (ISO 32000-2 7.7.3.3 /Rotate).
            var ps = new PdfPageSetup(g.Width, g.Height, g.MarginTop, g.MarginRight, g.MarginBottom, g.MarginLeft) { Rotation = g.Rotation != 0 ? g.Rotation : setup.Rotation };
            writer.AddPage(list, ps, p.ContentRegion, doc.GetPageLayer(i, cancellationToken), cancellationToken);
            for (; next < doc.Destinations.Count && doc.Destinations[next].PageIndex == i; next++)
            {
                writer.AddDestination(doc.Destinations[next].Name, i, ps, doc.Destinations[next].Y);
            }
        }

        if (options.Outline is not null)
        {
            WriteOutline(doc, writer, options.Outline, diagnostics, cancellationToken);
        }

        writer.Finish(cancellationToken);
        diagnostics.AddRange(writer.Diagnostics.Items);
        return new HtmlPdfResult(doc.PageCount, diagnostics);
    }

    private static void WriteOutline(PagedDocument doc, DisplayListPdfWriter writer, PdfOutlineOptions outline, List<Diagnostic> diagnostics, CancellationToken cancellationToken)
    {
        RecursiveAI.OneHtml.Node root = doc.Content.Document.DocumentElement;
        if (root.IsNull)
        {
            return;
        }

        double stride = doc.Stride;
        var levels = new List<int>(8);
        var text = new System.Text.StringBuilder();
        int written = 0;
        int visited = 0;
        foreach (RecursiveAI.OneHtml.Node n in root.DescendantElements)
        {
            if ((++visited & 1023) == 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
            }

            string name = n.LocalName;
            if (name.Length != 2 || name[0] != 'h' || name[1] < '1' || name[1] > '6')
            {
                continue;
            }

            int level = name[1] - '0';
            if (level < outline.MinLevel || level > outline.MaxLevel || !doc.Content.Fragments.TryGetFirstBorderBox(n, out Rect r))
            {
                continue;
            }

            string title = CollapseText(n.TextContent, text);
            if (title.Length == 0)
            {
                continue;
            }

            if (written >= outline.MaxEntries)
            {
                diagnostics.Add(new Diagnostic(DiagnosticKind.LimitExceeded, "The outline stops at " + outline.MaxEntries + " headings."));
                break;
            }

            while (levels.Count > 0 && levels[^1] >= level)
            {
                levels.RemoveAt(levels.Count - 1);
            }

            int depth = levels.Count;
            levels.Add(level);
            int page = Math.Clamp((int)Math.Floor((r.X + 0.5) / stride), 0, doc.PageCount - 1);
            PageGeometry g = doc.GetPage(page).Geometry;
            var ps = new PdfPageSetup(g.Width, g.Height, g.MarginTop, g.MarginRight, g.MarginBottom, g.MarginLeft);
            writer.AddBookmark(title, depth, page, ps, Math.Max(0, r.Y));
            written++;
        }
    }

    private static string CollapseText(string? value, System.Text.StringBuilder sb)
    {
        sb.Clear();
        if (value is null)
        {
            return string.Empty;
        }

        bool space = false;
        foreach (char c in value)
        {
            if (c is ' ' or '\t' or '\n' or '\r' or '\f' or '\u00A0')
            {
                space = sb.Length > 0;
                continue;
            }

            if (sb.Length >= 256)
            {
                break;
            }

            if (char.IsControl(c))
            {
                continue;
            }

            if (space)
            {
                sb.Append(' ');
                space = false;
            }

            sb.Append(c);
        }

        return sb.ToString();
    }

    // A long document builds hundreds of megabytes of trees and then lists in turn; collecting between the phases keeps the working
    // set near what is live instead of letting the generations grow to several times that. In the background: the process is the
    // host's, and stopping all of it can take seconds.
    private static void CompactHeap(int pages)
    {
        if (pages >= LargeDocumentPages)
        {
            ImageStore.CollectInBackground();
        }
    }

    private const int LargeDocumentPages = 40;

    // The painter holds arrays as large as the fragment tree; keeping it in its own frame lets them go before the pages are written.
    private static PdfOutputOptions PaintAll(PagedDocument doc, DisplayList list, HtmlPdfOptions options, List<Diagnostic> diagnostics, CancellationToken cancellationToken)
    {
        var painter = new Painter();
        doc.PaintContent(list, painter, options.Output.Tagged, cancellationToken);
        diagnostics.AddRange(doc.Diagnostics);
        diagnostics.AddRange(painter.Diagnostics.Items);
        return Complete(options.Output, doc.Content);
    }

    /// <summary>Renders <paramref name="html"/> to PDF bytes.</summary>
    /// <param name="html">The document source, decoded to text.</param>
    /// <param name="options">Page, output and hooks; null for the defaults.</param>
    /// <param name="cancellationToken">Cancels the render.</param>
    /// <returns>The file.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="html"/> is null.</exception>
    /// <exception cref="ArgumentOutOfRangeException">The page setup or an option is out of range.</exception>
    /// <exception cref="PdfRenderException">A limit is reached or a requested profile's rules are broken.</exception>
    /// <exception cref="OperationCanceledException">Cancelled.</exception>
    public static byte[] ToPdf(string html, HtmlPdfOptions? options = null, CancellationToken cancellationToken = default)
    {
        using var ms = new MemoryStream();
        PdfOutputOptions o = options?.Output ?? new PdfOutputOptions();
        HtmlPdfOptions inner = options is null
            ? new HtmlPdfOptions { Output = o.WithLeaveOpen() }
            : new HtmlPdfOptions { Page = options.Page, Output = o.WithLeaveOpen(), BaseUrl = options.BaseUrl, Resources = options.Resources, Fonts = options.Fonts, Layout = options.Layout, ScriptingEnabled = options.ScriptingEnabled, Outline = options.Outline };
        ToPdf(html, ms, inner, cancellationToken);
        return ms.ToArray();
    }

    private static PdfOutputOptions Complete(PdfOutputOptions o, HtmlPage page)
    {
        string? title = o.Title;
        string? lang = o.Language;
        RecursiveAI.OneHtml.Node root = page.Document.DocumentElement;
        if (!root.IsNull)
        {
            if (title is null)
            {
                RecursiveAI.OneHtml.Node t = root.QuerySelector("title");
                string? text = t.IsNull ? null : t.TextContent?.Trim();
                title = string.IsNullOrEmpty(text) ? null : text;
            }

            if (lang is null)
            {
                string? l = root.GetAttribute("lang");
                lang = string.IsNullOrWhiteSpace(l) ? null : l.Trim();
            }
        }

        return o.With(title, lang);
    }
}
