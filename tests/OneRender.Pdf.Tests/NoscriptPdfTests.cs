using System.Text;
using OneRender.Pdf;

namespace OneRender.Pdf.Tests;

/// <summary>A PDF is made without running scripts, so the fallback content in noscript is drawn.</summary>
public class NoscriptPdfTests
{
    [Fact]
    public void AnImageInNoscriptIsDrawn()
    {
        byte[] pdf = HtmlPdf.ToPdf(
            "<!DOCTYPE html><body><noscript><img alt=x style='width:20px;height:20px' src='data:image/png;base64,iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR4nGP4z8DwHwAFAAH/iZk9HQAAAABJRU5ErkJggg=='></noscript>");
        Assert.Matches("/Subtype\\s*/Image", Encoding.Latin1.GetString(pdf));
    }
}
