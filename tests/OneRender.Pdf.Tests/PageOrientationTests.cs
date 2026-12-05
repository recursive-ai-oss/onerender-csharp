using System.Text;

namespace OneRender.Pdf.Tests;

/// <summary>CSS Page Size 4 page-orientation reaches the PDF as the page's /Rotate.</summary>
public sealed class PageOrientationTests
{
    private static string Pdf(string orientation) =>
        Encoding.Latin1.GetString(HtmlPdf.ToPdf("<html><head><style>@page{size:300px 200px;page-orientation:" + orientation + "}</style></head><body>x</body></html>"));

    [Fact]
    public void RotateRightTurnsThePageNinetyDegrees()
    {
        string pdf = Pdf("rotate-right");
        Assert.Contains("/Rotate 90", pdf, StringComparison.Ordinal);
        Assert.Contains("/MediaBox [0 0 225 150]", pdf, StringComparison.Ordinal);
    }

    [Fact]
    public void RotateLeftTurnsThePageTwoHundredSeventyDegrees() =>
        Assert.Contains("/Rotate 270", Pdf("rotate-left"), StringComparison.Ordinal);

    [Fact]
    public void UprightWritesNoRotation() =>
        Assert.DoesNotContain("/Rotate", Pdf("upright"), StringComparison.Ordinal);
}
