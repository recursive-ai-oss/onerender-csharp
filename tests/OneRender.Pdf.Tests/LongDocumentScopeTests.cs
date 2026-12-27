using OnePdf;
using OneRender.Pdf;

namespace OneRender.Pdf.Tests;

/// <summary>A page of a long document jumps over the items of other pages, and must still draw every scope that reaches it.</summary>
public class LongDocumentScopeTests
{
    [Fact]
    public void EachPageDrawsItsOwnTextInsideAndOutsideScopes()
    {
        // Nested scopes that span pages, and scopes that lie wholly on one page, between bare lines.
        string body = string.Concat(Enumerable.Range(0, 30).Select(i => i % 3 == 0 ? $"<div style='opacity:.5'><p>line{i:00}</p></div>"
            : i % 3 == 1 ? $"<div style='overflow:hidden'><p>line{i:00}</p></div>" : $"<p>line{i:00}</p>"));
        string html = "<!DOCTYPE html><style>@page{size:200px 100px;margin:0}body{margin:0;font:14px Liberation Sans}p{margin:0;height:20px}</style><body>"
            + "<div style='opacity:.9'>" + body + "</div>";

        using PdfDocument doc = PdfDocument.Open(HtmlPdf.ToPdf(html));

        Assert.Equal(6, doc.Pages.Count);
        for (int page = 0; page < 6; page++)
        {
            string text = doc.Pages[page].ExtractText().Text;
            for (int i = 0; i < 30; i++)
            {
                Assert.Equal(i / 5 == page, text.Contains($"line{i:00}", StringComparison.Ordinal));
            }
        }
    }
}
