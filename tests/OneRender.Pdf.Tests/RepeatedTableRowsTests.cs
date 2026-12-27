using System.Text;
using System.Text.RegularExpressions;
using OnePdf;
using OneRender.Image;
using OneRender.Paged;
using OneRender.Painting;
using OneRender.Pdf;

namespace OneRender.Pdf.Tests;

/// <summary>A table's thead and tfoot repeat on every page it spans, inside the page area (CSS 2 §17.5.2.2, CSS Tables 3 §9.1).</summary>
public class RepeatedTableRowsTests
{
    private const string Page = "@page{size:400px 200px;margin:0}";

    private static string Table() =>
        "<!DOCTYPE html><html lang='en'><head><title>t</title><style>" + Page + "html,body{margin:0}table{border-spacing:0;width:100%}td,th{padding:0;height:20px;font:bold 14px Liberation Sans;color:#000}" +
        "th{background:#fff}</style></head><body><table><thead><tr><th>HEADCELL</th></tr></thead><tbody>" +
        string.Concat(Enumerable.Range(0, 40).Select(i => "<tr><td>row" + i + "</td></tr>")) +
        "</tbody><tfoot><tr><td>FOOTCELL</td></tr></tfoot></table></body></html>";

    private static (List<(string Text, RectF Bounds)> Runs, int Pages, double Stride) PaintList(bool tags)
    {
        var options = new PagedOptions(FontProviders.CreateDefault());
        PagedDocument doc = PagedDocument.Create(Table(), options);
        var list = new DisplayList();
        doc.PaintContent(list, null, tags);
        var runs = new List<(string, RectF)>();
        for (int i = 0; i < list.Count; i++)
        {
            DisplayItem it = list[i];
            if (it.Kind == ItemKind.GlyphRun)
            {
                runs.Add((it.GlyphRun.Text.ToString(), it.RootBounds));
            }
        }

        return (runs, doc.PageCount, doc.Stride);
    }

    // A header and footer that together are taller than the page leave no room for rows beside them: the
    // table takes a number of pages in proportion to its height and what follows it is printed (CSS 2 section 17.5.2.2 lets a browser repeat them).
    [Theory]
    [InlineData(400, 400, 500, "", 7)]
    [InlineData(400, 400, 500, "margin-top:-500px", 5)]
    [InlineData(700, 0, 1300, "", 8)]
    [InlineData(700, 700, 12000, "", 28)]
    public void HeadersTallerThanThePageKeepThePageCountBounded(int head, int foot, int body, string tableStyle, int mostPages)
    {
        string group(string tag, string word, int height) => height == 0 ? "" : $"<{tag}><tr><td style='height:{height}px'>{word}</td></tr></{tag}>";
        string html = "<!DOCTYPE html><html lang='en'><head><title>t</title><style>@page{size:400px 600px;margin:0}body{margin:0;font:14px Liberation Sans}p{height:20px}td{padding:0}</style></head><body>"
            + $"<p>opening</p><table style='{tableStyle}'>" + group("thead", "HEADCELL", head) + group("tfoot", "FOOTCELL", foot) + group("tbody", "BODYCELL", body) + "</table><p>closing</p></body></html>";

        byte[] pdf = HtmlPdf.ToPdf(html);
        using PdfDocument doc = PdfDocument.Open(pdf);
        var text = new StringBuilder();
        foreach (PdfPage page in doc.Pages)
        {
            text.Append(page.ExtractText().Text).Append('\n');
        }

        string all = text.ToString();
        Assert.InRange(doc.Pages.Count, 2, mostPages);
        Assert.Contains("closing", all, StringComparison.Ordinal);
        Assert.Contains("BODYCELL", all, StringComparison.Ordinal);
        Assert.InRange(Regex.Count(all, "HEADCELL"), 0, 3);
        Assert.Single(Regex.Matches(all, "closing"));
    }

    // CSS Tables 3 section 9.1: a group is repeated when it is at most a quarter of the page high.
    [Theory]
    [InlineData(150, 150, true, true)]
    [InlineData(151, 100, false, true)]
    [InlineData(100, 151, true, false)]
    [InlineData(400, 400, false, false)]
    public void OnlyGroupsUpToAQuarterOfThePageRepeat(int head, int foot, bool headRepeats, bool footRepeats)
    {
        List<string> pages = Pages(Sized(head, foot, Rows(60)));

        Assert.True(pages.Count >= 3, "pages: " + pages.Count);
        Assert.Equal(headRepeats ? pages.Count : 1, pages.Count(p => p.Contains("HEADCELL", StringComparison.Ordinal)));
        Assert.Equal(footRepeats ? pages.Count : 1, pages.Count(p => p.Contains("FOOTCELL", StringComparison.Ordinal)));
        Assert.All(Enumerable.Range(0, 60), i => Assert.Single(pages, p => Regex.IsMatch(p, $@"\brow{i}\b")));
    }

    [Fact]
    public void HeaderRepeatsOverARowThatGoesOnFromPageToPage()
    {
        string lines = string.Concat(Enumerable.Range(0, 90).Select(i => $"<div style='height:20px'>row{i}</div>"));
        List<string> pages = Pages(Sized(100, 100, "<tr><td>" + lines + "</td></tr>"));

        Assert.True(pages.Count >= 4, "pages: " + pages.Count);
        Assert.All(pages, p => Assert.Single(Regex.Matches(p, "HEADCELL")));
    }

    [Fact]
    public void NestedTablesLeaveRoomForTheirRows()
    {
        string body = Rows(40);
        for (int i = 0; i < 4; i++)
        {
            body = "<tr><td><table>" + Groups(150, 150) + body + "</tbody></table></td></tr>";
        }

        List<string> pages = Pages(Sized(150, 150, body));

        Assert.InRange(pages.Count, 2, 20);
        Assert.All(Enumerable.Range(0, 40), i => Assert.Single(pages, p => Regex.IsMatch(p, $@"\brow{i}\b")));
    }

    [Theory]
    [InlineData(40, true)]
    [InlineData(120, false)]
    public void ColumnsRepeatOnlyGroupsUpToAQuarterOfTheirHeight(int group, bool repeats)
    {
        string html = Sized(group, group, Rows(24)).Replace("<table>", "<div style='columns:4;column-fill:auto;height:200px'><table>", StringComparison.Ordinal)
            .Replace("<p>closing", "</div><p>closing", StringComparison.Ordinal);
        string all = string.Concat(Pages(html));

        Assert.Equal(repeats, Regex.Count(all, "HEADCELL") > 1);
        Assert.Equal(repeats, Regex.Count(all, "FOOTCELL") > 1);
        Assert.All(Enumerable.Range(0, 24), i => Assert.Matches($@"\brow{i}\b", all));
    }

    // As browsers print: thead and tfoot avoid breaks inside, so one that is told not to is split over pages like other rows and is
    // not repeated; so is a group made with display, which does not avoid them unless told to.
    [Fact]
    public void AHeaderThatDoesNotAvoidBreaksInsideIsSplitAndNotRepeated()
    {
        string html = Sized(100, 100, Rows(60)).Replace("</style>", "thead{break-inside:auto}</style>", StringComparison.Ordinal);
        List<string> pages = Pages(html);

        Assert.Single(pages, p => p.Contains("HEADCELL", StringComparison.Ordinal));
        Assert.Equal(pages.Count, pages.Count(p => p.Contains("FOOTCELL", StringComparison.Ordinal)));

        string tall = Sized(0, 0, Rows(5)).Replace("<thead><tr><td style='height:0px'>HEADCELL</td></tr></thead>",
            "<thead style='break-inside:auto'>" + Rows(40).Replace("row", "head", StringComparison.Ordinal) + "</thead>", StringComparison.Ordinal);
        Assert.Contains("head0", Pages(tall)[0], StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("middle")]
    [InlineData("bottom")]
    public void ARowTallerThanThePageStartsUnderTheHeader(string align)
    {
        string html = Sized(100, 0, "<tr><td style='height:1500px'>tall</td></tr>").Replace("td{padding:0}", "td{padding:0;vertical-align:" + align + "}", StringComparison.Ordinal);
        List<string> pages = Pages(html);

        // Three pages for the row and the header, and at most one more for what is left of them.
        Assert.InRange(pages.Count, 3, 4);
        Assert.Contains("HEADCELL", pages[0], StringComparison.Ordinal);
        Assert.All(pages.Take(3), p => Assert.Contains("HEADCELL", p, StringComparison.Ordinal));
    }

    // Room that is empty in one cell alone is no place to cut: the neighbour has lines there.
    [Theory]
    [InlineData("top")]
    [InlineData("middle")]
    [InlineData("bottom")]
    public void ACellBesideAShortOneKeepsAllItsLines(string align)
    {
        string lines = string.Concat(Enumerable.Range(0, 40).Select(i => $"<div style='height:20px'>row{i}</div>"));
        foreach (int before in new[] { 310, 590 })
        {
            string html = Sized(0, 0, $"<tr><td>{lines}</td><td><div style='height:20px'>short</div></td></tr>")
                .Replace("<thead><tr><td style='height:0px'>HEADCELL</td></tr></thead><tfoot><tr><td style='height:0px'>FOOTCELL</td></tr></tfoot>", "", StringComparison.Ordinal)
                .Replace("td{padding:0}", "td{padding:0;vertical-align:" + align + "}", StringComparison.Ordinal)
                .Replace("<p>opening</p>", $"<div style='height:{before}px'></div>", StringComparison.Ordinal);
            string all = string.Join("\n", Pages(html));

            Assert.All(Enumerable.Range(0, 40), i => Assert.Matches($@"\brow{i}\b", all));
        }
    }

    private static string Rows(int n) => string.Concat(Enumerable.Range(0, n).Select(i => $"<tr><td style='height:20px'>row{i}</td></tr>"));

    private static string Groups(int head, int foot) =>
        $"<thead><tr><td style='height:{head}px'>HEADCELL</td></tr></thead><tfoot><tr><td style='height:{foot}px'>FOOTCELL</td></tr></tfoot><tbody>";

    private static string Sized(int head, int foot, string rows) =>
        "<!DOCTYPE html><html lang='en'><head><title>t</title><style>@page{size:400px 600px;margin:0}body{margin:0;font:14px Liberation Sans}p{height:20px;margin:0}td{padding:0}table{border-spacing:0;width:100%}</style></head><body>"
        + "<p>opening</p><table>" + Groups(head, foot) + rows + "</tbody></table><p>closing</p></body></html>";

    private static List<string> Pages(string html)
    {
        using PdfDocument doc = PdfDocument.Open(HtmlPdf.ToPdf(html));
        return doc.Pages.Select(p => p.ExtractText().Text).ToList();
    }

    [Fact]
    public void RepeatedHeaderAndFooterSitInsideEveryPageArea()
    {
        var (runs, pages, stride) = PaintList(false);
        Assert.True(pages >= 4, "pages: " + pages);
        for (int p = 0; p < pages; p++)
        {
            var onPage = runs.Where(r => (int)(r.Bounds.X / stride + 0.01) == p).ToList();
            if (p > 0)
            {
                (string _, RectF head) = onPage.Single(r => r.Text == "HEADCELL");
                Assert.True(head.Y >= -0.5 && head.Y < 2, "header top on page " + (p + 1) + ": " + head.Y);
                // The first body row follows the header directly.
                (string _, RectF first) = onPage.Where(r => r.Text.StartsWith("row", StringComparison.Ordinal)).OrderBy(r => r.Bounds.Y).First();
                Assert.True(Math.Abs(first.Y - head.Bottom) <= 1.5, "first row " + first.Y + " header bottom " + head.Bottom);
            }

            if (p < pages - 1)
            {
                (string _, RectF foot) = onPage.Single(r => r.Text == "FOOTCELL");
                (string _, RectF last) = onPage.Where(r => r.Text.StartsWith("row", StringComparison.Ordinal)).OrderBy(r => r.Bounds.Y).Last();
                // A text box starts a pixel above its 20 px cell, so the cell ends at foot.Y + 19 and must lie inside the 200 px page.
                Assert.True(foot.Y + 19 <= 200.5, "footer " + foot + " on page " + (p + 1));
                Assert.True(Math.Abs(foot.Y - last.Bottom) <= 1.5, "footer " + foot.Y + " last row bottom " + last.Bottom);
            }
        }
    }

    [Fact]
    public void RasterOfLaterPagesShowsTheRepeatedRows()
    {
        var options = new PagedOptions(FontProviders.CreateDefault());
        PagedDocument doc = PagedDocument.Create(Table(), options);
        var list = new DisplayList();
        doc.PaintContent(list);
        Assert.True(doc.PageCount >= 3);
        int stride = (int)Math.Ceiling(doc.Stride);
        RgbaImage img = DisplayListRasterizer.Render(list, stride * doc.PageCount, 200, new RasterOptions(), default);
        for (int p = 1; p < doc.PageCount - 1; p++)
        {
            // Ink in the top 20 px (the header, whose th text is centred by the HTML default style sheet, so the whole page width is
            // searched) and in the bottom 40 px (the footer follows the last row, within the page).
            Assert.True(Ink(img, p * stride, 0, stride, 20) > 20, "header ink on page " + (p + 1));
            Assert.True(Ink(img, p * stride, 150, 100, 50) > 20, "footer ink on page " + (p + 1));
        }
    }

    private static int Ink(RgbaImage img, int x0, int y0, int w, int h)
    {
        int n = 0;
        for (int y = y0; y < y0 + h; y++)
        {
            for (int x = x0; x < x0 + w; x++)
            {
                int o = ((y * img.Width) + x) * 4;
                if (img.Pixels[o] < 128)
                {
                    n++;
                }
            }
        }

        return n;
    }

    [Fact]
    public void TaggedPdfDrawsTheRepeatedRowsAsArtifactsOnLaterPages()
    {
        byte[] pdf = HtmlPdf.ToPdf(
            Table(),
            new HtmlPdfOptions { Page = new PdfPageSetup(400, 200, 0, 0, 0, 0), Output = new PdfOutputOptions { Profile = PdfProfile.PdfUA1 } });
        using PdfDocument doc = PdfDocument.Open(pdf);
        Assert.True(doc.Pages.Count >= 4);
        Assert.Empty(doc.CheckPdfUA());
        for (int p = 0; p < doc.Pages.Count; p++)
        {
            string content = string.Concat(doc.Pages[p].ContentStreams.Select(c => Encoding.Latin1.GetString(c.GetDecodedBytes().Span)));
            // Each repeated row is one text object inside an /Artifact marked-content sequence; the table rows are tagged content.
            int artifactTexts = 0;
            foreach (Match m in Regex.Matches(content, @"/Artifact(?: <<[^>]*>>)? B(?:DC|MC)\n[\s\S]*?\nEMC"))
            {
                artifactTexts += Regex.Count(m.Value, @"\bTJ\b|\bTj\b");
            }

            int expected = (p > 0 ? 1 : 0) + (p < doc.Pages.Count - 1 ? 1 : 0);
            Assert.True(artifactTexts == expected, "page " + (p + 1) + ": " + artifactTexts + " artifact texts, expected " + expected);
        }
    }
}
