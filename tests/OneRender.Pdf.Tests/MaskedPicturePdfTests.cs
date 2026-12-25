using System.Text;
using System.Text.RegularExpressions;
using OneRender.Image;

namespace OneRender.Pdf.Tests;

/// <summary>
/// A picture with transparency of its own, and a gradient whose stops are not opaque, each set a soft mask that would replace a CSS mask
/// in force (ISO 32000-2 11.6.5.3); they are drawn as groups, so that the mask applies to them.
/// </summary>
public class MaskedPicturePdfTests
{
    private const string Mask = "mask-image:linear-gradient(black,transparent)";

    // Half opaque, half half-transparent.
    private static byte[] Picture()
    {
        var pixels = new byte[4 * 4 * 4];
        for (int i = 0; i < pixels.Length; i += 4)
        {
            pixels[i + 3] = (byte)(i < pixels.Length / 2 ? 255 : 128);
        }

        return new RgbaImage(4, 4, pixels).ToPng();
    }

    private static int Forms(string html)
    {
        byte[] file = Picture();
        byte[] pdf = HtmlPdf.ToPdf("<!DOCTYPE html>" + html,
            new HtmlPdfOptions { Resources = _ => file, Output = new PdfOutputOptions { Compress = false, Tagged = false } });
        return Regex.Count(Encoding.Latin1.GetString(pdf), "/Subtype\\s*/Form");
    }

    // What a masked box of plain colour needs is the mask's own forms; anything with a soft mask of its own needs one group more.
    [Theory]
    [InlineData("<svg width=60 height=40 style='{0}'><rect width=20 height=20></rect></svg>", 1)]
    [InlineData("<img src=a.png width=40 height=40 style='{0}'>", 1)]
    [InlineData("<div style='width:40px;height:40px;background:url(a.png);{0}'></div>", 1)]
    [InlineData("<div style='width:40px;height:40px;background:url(a.png) no-repeat;{0}'></div>", 1)]
    [InlineData("<div style='width:40px;height:40px;border:8px solid;border-image:url(a.png) 1;{0}'></div>", 1)]
    public void APictureUnderAMaskIsDrawnAsAGroup(string html, int groups)
    {
        int plain = Forms("<div style='width:60px;height:40px;background:#000;" + Mask + "'></div>");
        Assert.Equal(0, Forms(string.Format(System.Globalization.CultureInfo.InvariantCulture, html, string.Empty)));

        // However often the picture is drawn, it has one group.
        Assert.Equal(plain + groups, Forms(string.Format(System.Globalization.CultureInfo.InvariantCulture, html, Mask)));
    }

    [Theory]
    [InlineData("linear-gradient(black,rgba(0,0,0,.5))")]
    [InlineData("radial-gradient(black,rgba(0,0,0,.5))")]
    public void ATranslucentGradientUnderAMaskIsDrawnAsAGroup(string gradient)
    {
        string Box(string style) => "<div style='width:60px;height:40px;background:" + gradient + ";" + style + "'></div>";
        int plain = Forms("<div style='width:60px;height:40px;background:#000;" + Mask + "'></div>");
        Assert.Equal(plain + Forms(Box(string.Empty)) + 1, Forms(Box(Mask)));
    }
}
