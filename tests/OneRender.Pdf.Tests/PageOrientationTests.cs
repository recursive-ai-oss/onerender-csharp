using OnePdf;

namespace OneRender.Pdf.Tests;

/// <summary>CSS Page Size 4 page-orientation reaches the PDF as the page's /Rotate.</summary>
public sealed class PageOrientationTests
{
    private static PdfPage Page(string orientation)
    {
        byte[] pdf = HtmlPdf.ToPdf("<html><head><style>@page{size:300px 200px;page-orientation:" + orientation + "}</style></head><body>x</body></html>");
        using PdfDocument doc = PdfDocument.Open(pdf);
        return doc.Pages[0];
    }

    [Fact]
    public void RotateRightTurnsThePageNinetyDegrees()
    {
        PdfPage page = Page("rotate-right");
        Assert.Equal(90, page.Rotate);
        Assert.Equal(225, page.MediaBox.Width, 1);
        Assert.Equal(150, page.MediaBox.Height, 1);
    }

    [Fact]
    public void RotateLeftTurnsThePageTwoHundredSeventyDegrees() =>
        Assert.Equal(270, Page("rotate-left").Rotate);

    [Fact]
    public void UprightWritesNoRotation() =>
        Assert.Equal(0, Page("upright").Rotate);

    // ISO 32000-2 7.7.3.3: the page option's turn is the page's /Rotate when the document's @page asks for none.
    [Theory]
    [InlineData(90)]
    [InlineData(180)]
    [InlineData(270)]
    public void ThePageOptionRotationIsWritten(int degrees)
    {
        var options = new HtmlPdfOptions { Page = new PdfPageSetup(480, 288, 48, 48, 48, 48) { Rotation = degrees } };
        byte[] pdf = HtmlPdf.ToPdf("<html><body><p>turn</p></body></html>", options);
        using PdfDocument doc = PdfDocument.Open(pdf);
        Assert.Equal(degrees, doc.Pages[0].Rotate);
    }

    [Fact]
    public void APageRuleOrientationWinsOverThePageOption()
    {
        var options = new HtmlPdfOptions { Page = new PdfPageSetup(300, 200, 0, 0, 0, 0) { Rotation = 180 } };
        byte[] pdf = HtmlPdf.ToPdf("<html><head><style>@page{page-orientation:rotate-left}</style></head><body>x</body></html>", options);
        using PdfDocument doc = PdfDocument.Open(pdf);
        Assert.Equal(270, doc.Pages[0].Rotate);
    }
}
