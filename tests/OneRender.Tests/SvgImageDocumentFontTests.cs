using System.IO;
using System.Text;
using OneRender.Image;
using OneRender.Layout;
using OneRender.Painting;
using Xunit;

namespace OneRender.Tests;

/// <summary>An SVG image draws its text with the fonts it carries as data: addresses.</summary>
public class SvgImageDocumentFontTests
{
    [Fact]
    public void ADataFontInTheImageIsUsed()
    {
        string ahem = Convert.ToBase64String(File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "testdata", "fonts", "Ahem.ttf")));
        byte[] With(string family) => Encoding.UTF8.GetBytes("<svg xmlns='http://www.w3.org/2000/svg' width='200' height='40'><style>@font-face{font-family:Own;src:url(data:font/ttf;base64," + ahem
            + ")}</style><text x='0' y='30' font-size='30' font-family='" + family + "'>iiiiii</text></svg>");

        byte[] own = Draw(With("Own"));

        // Ahem's glyphs are solid squares: the middle of the first one is black only when that font drew the text.
        int at = ((20 * 200) + 15) * 4;
        Assert.Equal(0, own[at]);
        Assert.NotEqual(Draw(With("serif")), own);
    }

    private static byte[] Draw(byte[] svg)
    {
        var images = new ImageStore(url => url.EndsWith("a.svg", StringComparison.Ordinal) ? svg : null, "https://document.invalid/");
        var options = new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 200, ViewportHeight = 40, Images = images, Replaced = images, BaseUrl = "https://document.invalid/" };
        var list = new DisplayList();
        HtmlPage.Create("<!DOCTYPE html><style>body{margin:0}img{display:block}</style><img src=a.svg>", options).Paint(list, null);
        return DisplayListRasterizer.Render(list, 200, 40, new RasterOptions { Background = PaintColor.White, Images = images }).Pixels;
    }
}
