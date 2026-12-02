using OnePdf;

namespace OneRender.Pdf.Tests;

/// <summary>The outline made from headings and the link policy.</summary>
public sealed class OutlineAndLinkTests
{
    private const string Chapters = """
        <html lang="en"><head><title>Outline</title><style>h1,h2,h3{margin:0 0 20px}section{break-after:page}</style></head><body>
        <section><h1 id="a">First</h1><p>one</p><h2>Second   level
        heading</h2><p>two</p></section>
        <section><h1>Third</h1><h3>Skipped to three</h3><h2 style="display:none">Hidden</h2><h2></h2><p>x</p></section>
        <section><h2>Starts with two</h2><h1>Back to one</h1></section>
        </body></html>
        """;

    private static void Collect(IReadOnlyList<PdfOutlineItem> items, int depth, List<(int Depth, string Title, int Page)> into)
    {
        // Iterative: the outline is shallow here, but the walk keeps no recursion on input depth.
        var stack = new Stack<(PdfOutlineItem Item, int Depth)>();
        for (int i = items.Count - 1; i >= 0; i--)
        {
            stack.Push((items[i], depth));
        }

        while (stack.Count > 0)
        {
            (PdfOutlineItem item, int d) = stack.Pop();
            into.Add((d, item.Title, item.Destination?.PageIndex ?? -1));
            for (int i = item.Children.Count - 1; i >= 0; i--)
            {
                stack.Push((item.Children[i], d + 1));
            }
        }
    }

    [Fact]
    public void NoOutlineByDefault()
    {
        byte[] pdf = HtmlPdf.ToPdf(Chapters);
        using PdfDocument doc = PdfDocument.Open(pdf);
        Assert.Empty(doc.Outline);
    }

    [Fact]
    public void OutlineFollowsHeadingsAndTheirPages()
    {
        byte[] pdf = HtmlPdf.ToPdf(Chapters, new HtmlPdfOptions { Outline = new PdfOutlineOptions() });
        using PdfDocument doc = PdfDocument.Open(pdf);
        var got = new List<(int Depth, string Title, int Page)>();
        Collect(doc.Outline, 0, got);
        Assert.Equal(
            [
                (0, "First", 0),
                (1, "Second level heading", 0),
                (0, "Third", 1),
                (1, "Skipped to three", 1),
                (1, "Starts with two", 2),
                (0, "Back to one", 2),
            ],
            got);
    }

    [Fact]
    public void OutlineRespectsTheLevelRange()
    {
        byte[] pdf = HtmlPdf.ToPdf(Chapters, new HtmlPdfOptions { Outline = new PdfOutlineOptions { MaxLevel = 1 } });
        using PdfDocument doc = PdfDocument.Open(pdf);
        var got = new List<(int Depth, string Title, int Page)>();
        Collect(doc.Outline, 0, got);
        Assert.Equal([(0, "First", 0), (0, "Third", 1), (0, "Back to one", 2)], got);
    }

    [Fact]
    public void OutlineEntryCountIsBounded()
    {
        var sb = new System.Text.StringBuilder("<html><body>");
        for (int i = 0; i < 30; i++)
        {
            sb.Append("<h1>H").Append(i).Append("</h1>");
        }

        var diagnostics = new List<Diagnostic>();
        using var ms = new MemoryStream();
        HtmlPdfResult r = HtmlPdf.ToPdf(sb.Append("</body></html>").ToString(), ms, new HtmlPdfOptions { Outline = new PdfOutlineOptions { MaxEntries = 10 }, Output = new PdfOutputOptions { LeaveOpen = true } });
        diagnostics.AddRange(r.Diagnostics);
        ms.Position = 0;
        using PdfDocument doc = PdfDocument.Open(ms.ToArray());
        Assert.Equal(10, doc.Outline.Count);
        Assert.Contains(diagnostics, static d => d.Kind == DiagnosticKind.LimitExceeded);
    }

    [Fact]
    public void BadOutlineOptionsAreRefused()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => HtmlPdf.ToPdf("<p>x", new HtmlPdfOptions { Outline = new PdfOutlineOptions { MinLevel = 0 } }));
        Assert.Throws<ArgumentOutOfRangeException>(() => HtmlPdf.ToPdf("<p>x", new HtmlPdfOptions { Outline = new PdfOutlineOptions { MinLevel = 3, MaxLevel = 2 } }));
    }

    private const string Links = """
        <html><body>
        <p><a href="https://example.com/a">web</a> <a href="mailto:x@example.com">mail</a> <a href="javascript:alert(1)">script</a>
        <a href="file:///etc/passwd">file</a> <a href="page2.html">relative</a> <a href="#end">internal</a></p>
        <div style="break-before:page"><h2 id="end">End</h2></div>
        </body></html>
        """;

    private static List<string> LinkTargets(byte[] pdf)
    {
        using PdfDocument doc = PdfDocument.Open(pdf);
        var result = new List<string>();
        foreach (PdfPage page in doc.Pages)
        {
            foreach (PdfAnnotation a in page.Links)
            {
                result.Add(a.Uri ?? ("page " + a.Destination?.PageIndex));
            }
        }

        result.Sort(StringComparer.Ordinal);
        return result;
    }

    [Fact]
    public void LinkPolicyAllKeepsEveryTarget()
    {
        List<string> t = LinkTargets(HtmlPdf.ToPdf(Links));
        Assert.Equal(["file:///etc/passwd", "https://example.com/a", "javascript:alert(1)", "mailto:x@example.com", "page 1", "page2.html"], t);
    }

    [Fact]
    public void LinkPolicyWebDropsOtherSchemesAndRelativeReferences()
    {
        List<string> t = LinkTargets(HtmlPdf.ToPdf(Links, new HtmlPdfOptions { Output = new PdfOutputOptions { Links = PdfLinkPolicy.Web } }));
        Assert.Equal(["https://example.com/a", "mailto:x@example.com", "page 1"], t);
    }

    [Fact]
    public void LinkPolicyInternalOnlyAndNone()
    {
        Assert.Equal(["page 1"], LinkTargets(HtmlPdf.ToPdf(Links, new HtmlPdfOptions { Output = new PdfOutputOptions { Links = PdfLinkPolicy.InternalOnly } })));
        Assert.Empty(LinkTargets(HtmlPdf.ToPdf(Links, new HtmlPdfOptions { Output = new PdfOutputOptions { Links = PdfLinkPolicy.None } })));
    }
}
