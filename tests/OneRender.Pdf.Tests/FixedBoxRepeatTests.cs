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
