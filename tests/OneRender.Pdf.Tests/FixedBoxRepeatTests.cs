using System.Text;
using OnePdf;
using Xunit;

namespace OneRender.Pdf.Tests;

/// <summary>Fixed boxes are repeated on every printed page of a long document, however large the header is.</summary>
public class FixedBoxRepeatTests
{
    private const string Mark = "<div style='width:5px;height:5px;background:#f00'></div>";

    private static string Floats(int n) => string.Concat(Enumerable.Repeat("<div style='float:left;width:8px;height:8px'>x</div>", n));

    private static string Table => "<table>" + string.Concat(Enumerable.Repeat("<tr>" + string.Concat(Enumerable.Repeat("<td>a</td>", 5)) + "</tr>", 6)) + "</table>";

    private static void EveryPageHasTheHeader(string header, int pages)
    {
        string html = "<!DOCTYPE html><div style='position:fixed;top:0;left:0'>" + Mark + header + "</div>"
            + string.Concat(Enumerable.Repeat("<div style='break-after:page'>text</div>", pages - 1)) + "<div>end</div>";
        using var output = new MemoryStream();
        HtmlPdfResult result = HtmlPdf.ToPdf(html, output, new HtmlPdfOptions { Output = new PdfOutputOptions { Compress = false, Tagged = false, LeaveOpen = true } });

        Assert.Equal(pages, result.PageCount);
        Assert.DoesNotContain(result.Diagnostics, d => d.Message.Contains("not repeated", StringComparison.Ordinal));
        output.Position = 0;
        using PdfDocument doc = PdfDocument.Open(output.ToArray());
        int marked = doc.Pages.Count(p => p.ContentStreams.Any(c => Encoding.Latin1.GetString(c.GetDecodedBytes().Span).Contains("1 0 0 rg", StringComparison.Ordinal)));
        Assert.Equal(pages, marked);
    }

    [Fact]
    public void AHeaderOfSixHundredElementsIsOnAllOfTwoHundredPages() => EveryPageHasTheHeader(Floats(600), 200);

    [Fact]
    public void ALargerHeaderIsOnAllOfThreeHundredPages() => EveryPageHasTheHeader(Floats(1200), 300);

    [Fact]
    public void ATableHeaderIsOnAllOfThousandsOfPages() => EveryPageHasTheHeader(Table, 2500);

    [Fact]
    public void ManyShortPagesStopAtTheMostCopiesOfADocument()
    {
        // 500 fixed boxes on 3,000 pages would be 4,500,000 fragments; the copies stop before the display list is full.
        string html = "<style>p{break-after:page;height:1px;margin:0}</style>"
            + string.Concat(Enumerable.Repeat("<div style='position:fixed;top:0'>a</div>", 500)) + string.Concat(Enumerable.Repeat("<p>", 3000));
        using var output = new MemoryStream();
        HtmlPdfResult result = HtmlPdf.ToPdf(html, output, new HtmlPdfOptions { Output = new PdfOutputOptions { Tagged = false } });

        Assert.Equal(3000, result.PageCount);
        Assert.Contains(result.Diagnostics, d => d.Message.Contains("not repeated on every page", StringComparison.Ordinal));
    }

    [Fact]
    public void PagesOfAnEmptyTallBoxDoNotBuyMoreCopies()
    {
        string html = string.Concat(Enumerable.Repeat("<div style='position:fixed;top:0'>a</div>", 500)) + "<div style='height:3000000px'></div>";
        using var output = new MemoryStream();
        HtmlPdfResult result = HtmlPdf.ToPdf(html, output);

        Assert.True(result.PageCount > 2500);
        Assert.Contains(result.Diagnostics, d => d.Message.Contains("not repeated on every page", StringComparison.Ordinal));
        Assert.True(output.ToArray().Length < 8_000_000);
    }
}

/// <summary>A patterned background stays on every page of a long document.</summary>
public class LongPatternTests
{
    private static void EveryPageIsDrawn(string css, int pages)
    {
        string html = "<!DOCTYPE html><style>body{margin:0}div{break-after:page;" + css + "}</style>" + string.Concat(Enumerable.Repeat("<div></div>", pages));
        using var output = new MemoryStream();
        HtmlPdfResult result = HtmlPdf.ToPdf(html, output, new HtmlPdfOptions { Output = new PdfOutputOptions { Compress = false, Tagged = false, LeaveOpen = true } });

        Assert.DoesNotContain(result.Diagnostics, d => d.Message.Contains("tiles", StringComparison.Ordinal));
        using PdfDocument doc = PdfDocument.Open(output.ToArray());
        int[] sizes = [.. doc.Pages.Select(p => p.ContentStreams.Sum(c => c.GetDecodedBytes().Length))];
        Assert.Equal(pages, sizes.Length);
        Assert.All(sizes, s => Assert.True(s > sizes[0] / 2));
    }

    [Fact]
    public void ATiledImageIsDrawnOnAllPages() => EveryPageIsDrawn(
        "width:640px;height:960px;background:url(\"data:image/svg+xml,<svg xmlns='http://www.w3.org/2000/svg' width='16' height='16'><rect width='8' height='8' fill='red'/></svg>\")",
        300);

    [Fact]
    public void ATiledGradientIsDrawnOnAllPages() => EveryPageIsDrawn(
        "width:600px;height:600px;background:radial-gradient(circle,#f00 30%,transparent 31%);background-size:20px 20px",
        250);
}
