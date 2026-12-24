using System.Text;
using OnePdf;
using Xunit;

namespace OneRender.Pdf.Tests;

/// <summary>Small documents with values at the edge of what CSS allows.</summary>
public class EdgeValueTests
{
    private static HtmlPdfOptions Plain => new() { Output = new PdfOutputOptions { Compress = false, Tagged = false } };

    private static string[] Pages(byte[] pdf)
    {
        using PdfDocument doc = PdfDocument.Open(pdf);
        return [.. doc.Pages.Select(p => string.Concat(p.ContentStreams.Select(c => Encoding.Latin1.GetString(c.GetDecodedBytes().Span))))];
    }

    [Fact]
    public void ABoxWiderThanThePageIsNotDrawnAgainOnLaterPages()
    {
        string[] pages = Pages(HtmlPdf.ToPdf(
            "<!DOCTYPE html><style>body{margin:0}</style><div style='width:9000px;height:50px;background:red;outline:2px solid blue'></div><div style='height:5000px'></div>",
            Plain));

        Assert.True(pages.Length > 3);
        Assert.Contains("1 0 0 rg", pages[0]);
        Assert.All(pages[1..], p => Assert.DoesNotContain("1 0 0 rg", p));
        Assert.All(pages[1..], p => Assert.DoesNotContain("0 0 1 ", p));
    }

    [Fact]
    public void ManyFixedBoxesOnALongDocumentStopBeingRepeated()
    {
        string html = string.Concat(Enumerable.Repeat("<div style='position:fixed;top:0'>a</div>", 500)) + "<div style='height:300000px'></div>";
        using var output = new MemoryStream();
        HtmlPdfResult result = HtmlPdf.ToPdf(html, output);

        Assert.True(result.PageCount > 250);
        Assert.Contains(result.Diagnostics, d => d.Message.Contains("not repeated on every page", StringComparison.Ordinal));
    }

    [Fact]
    public void AHugeFontSizeIsCapped()
    {
        using var output = new MemoryStream();
        HtmlPdfResult result = HtmlPdf.ToPdf("<p style='font-size:1e9px'>hello</p>", output);

        Assert.InRange(result.PageCount, 2, 30);
    }

    [Fact]
    public void TheOverloadThatReturnsBytesKeepsScripting()
    {
        const string Html = "<canvas><p>fallback</p></canvas>";
        var off = new HtmlPdfOptions { ScriptingEnabled = false };

        Assert.Contains("fallback", Support.AllText(HtmlPdf.ToPdf(Html, off)));
        Assert.DoesNotContain("fallback", Support.AllText(HtmlPdf.ToPdf(Html)));
    }
}
