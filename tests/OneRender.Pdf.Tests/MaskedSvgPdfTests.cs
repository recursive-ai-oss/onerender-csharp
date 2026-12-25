using System.Text;
using System.Text.RegularExpressions;

namespace OneRender.Pdf.Tests;

/// <summary>
/// An inline svg is written as a picture with a soft mask of its own, which would replace a CSS mask in force (ISO 32000-2 11.6.5.3); it is
/// drawn as a group, so that the mask applies to it.
/// </summary>
public class MaskedSvgPdfTests
{
    private static int Forms(string html)
    {
        byte[] pdf = HtmlPdf.ToPdf("<!DOCTYPE html>" + html, new HtmlPdfOptions { Output = new PdfOutputOptions { Compress = false, Tagged = false } });
        return Regex.Count(Encoding.Latin1.GetString(pdf), "/Subtype\\s*/Form");
    }

    // A masked box of plain colour needs the mask's own forms only; the svg's picture needs one group more.
    [Fact]
    public void AMaskedSvgIsDrawnAsAGroupUnderTheMask()
    {
        const string Mask = "mask-image:linear-gradient(black,transparent)";
        Assert.Equal(0, Forms("<svg width=60 height=40><rect width=20 height=20></rect></svg>"));
        Assert.Equal(
            Forms("<div style='width:60px;height:40px;background:#000;" + Mask + "'></div>") + 1,
            Forms("<svg width=60 height=40 style='" + Mask + "'><rect width=20 height=20></rect></svg>"));
    }
}
