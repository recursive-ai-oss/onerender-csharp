using OnePdf;

namespace OneRender.Pdf.Tests;

/// <summary>A link that a box clips away cannot be clicked, whatever page its place falls on.</summary>
public sealed class ClippedLinkTests
{
    [Theory]
    [InlineData("overflow:hidden")]
    [InlineData("overflow:clip")]
    [InlineData("contain:paint")]
    [InlineData("clip-path:inset(0)")]
    [InlineData("mask-image:linear-gradient(#000,#000)")]
    public void NoLinkAnnotationForClippedContent(string clip)
    {
        string html = "<!doctype html><html lang='en'><head><title>t</title><style>@page{size:300px 200px;margin:0}body{margin:0}</style></head><body>"
            + "<div style='height:150px'></div><div style='height:100px;" + clip + "'><p><a href='https://example.com/seen'>seen</a></p>"
            + "<div style='height:500px'></div><a href='https://example.com/hidden'>hidden</a></div><div style='height:700px'></div></body></html>";
        byte[] pdf = HtmlPdf.ToPdf(html);
        using PdfDocument doc = PdfDocument.Open(pdf);
        int links = 0;
        foreach (PdfPage page in doc.Pages)
        {
            links += page.Links.Count;
        }

        Assert.Equal(1, links);
    }
}
