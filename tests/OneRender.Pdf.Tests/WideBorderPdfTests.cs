using System.Text;
using OnePdf;
using Xunit;

namespace OneRender.Pdf.Tests;

/// <summary>A box much wider than the page writes each border only on the pages one of its sides reaches.</summary>
public class WideBorderPdfTests
{
    [Fact]
    public void APageInsideABorderDoesNotHoldIt()
    {
        byte[] pdf = HtmlPdf.ToPdf(
            "<!DOCTYPE html><style>body{margin:0}div{width:100000px;height:100000px;border:1px dashed}</style><div></div>",
            new HtmlPdfOptions { Output = new PdfOutputOptions { Compress = false, Tagged = false } });
        using PdfDocument doc = PdfDocument.Open(pdf);
        int strokes = 0;
        foreach (var page in doc.Pages)
        {
            string content = string.Concat(page.ContentStreams.Select(c => Encoding.Latin1.GetString(c.GetDecodedBytes().Span)));
            strokes += content.Split("[2 1] 0 d").Length - 1;
        }

        // The box is cut into a piece per page, each nearly a hundred pages wide. Every side is still drawn, and no page holds
        // more than a few of them.
        Assert.True(doc.Pages.Count > 90);
        Assert.InRange(strokes, doc.Pages.Count, 6 * doc.Pages.Count);
    }
}
