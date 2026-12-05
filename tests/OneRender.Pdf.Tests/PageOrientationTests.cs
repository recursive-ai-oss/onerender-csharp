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
}
