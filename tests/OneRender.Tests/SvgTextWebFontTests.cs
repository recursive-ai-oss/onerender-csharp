using System.IO;
using OneRender.Image;
using Xunit;

namespace OneRender.Tests;

/// <summary>Text of an inline svg set in a font that only an @font-face rule provides and no HTML text uses.</summary>
public class SvgTextWebFontTests
{
    [Theory]
    [InlineData("<text x=0 y=80 font-family=Solid font-size=100>X</text>")]
    [InlineData("<text x=0 y=80 style='font: bold 100px Solid'>X</text>")]
    public void TheFaceOnlyTheDrawingNamesIsLoadedAndDrawn(string text)
    {
        byte[] font = File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "testdata", "fonts", "Ahem.ttf"));
        string html = "<!DOCTYPE html><style>@font-face{font-family:Solid;src:url(a.ttf)}body{margin:0}svg{display:block}</style><body><svg width=100 height=100>" + text + "</svg>";
        var options = new HtmlRenderOptions { Width = 100, Height = 100, BaseUrl = "http://a/", Resources = _ => font };
        RgbaImage image = HtmlRender.ToImage(html, options);
        Assert.True(image.Pixels[((50 * image.Width) + 50) * 4] < 128);
    }
}
