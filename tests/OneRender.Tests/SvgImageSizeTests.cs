using System.Text;
using OneRender.Image;
using OneRender.Layout;
using OneRender.Painting;
using Xunit;

namespace OneRender.Tests;

/// <summary>SVG images drawn at sizes that are very large or not whole pixels.</summary>
public class SvgImageSizeTests
{
    [Theory]
    [InlineData(4, 64, 768)]
    [InlineData(1, 16, 768)]
    public void ACoverBackgroundOfAVeryTallDrawingIsDrawn(int width, int height, int box)
    {
        string svg = $"<svg xmlns='http://www.w3.org/2000/svg' viewBox='0 0 {width} {height}'><rect width='100%' height='100%' fill='lime'/></svg>";
        string html = "<!DOCTYPE html><style>body{margin:0}div{width:" + box + "px;height:40px;background:url(a.svg) no-repeat;background-size:cover}</style><div></div>";

        RgbaImage image = Draw(html, svg, box, 40);

        Assert.Equal((0, 255, 0), At(image, box / 2, 20));
    }

    [Theory]
    [InlineData("12.5px")]
    [InlineData("12.4px")]
    public void AFractionalSizeOfTheDrawingsOwnRatioIsNotLetterboxed(string height)
    {
        const string Svg = "<svg xmlns='http://www.w3.org/2000/svg' viewBox='0 0 96 12'><rect width='96' height='12' fill='lime'/></svg>";
        string html = "<!DOCTYPE html><style>body{margin:0;background:red}img{display:block;height:" + height + "}</style><img src=a.svg><img src=a.svg>";

        RgbaImage image = Draw(html, Svg, 120, 30);

        for (int y = 0; y < 24; y++)
        {
            Assert.Equal((0, 255, 0), At(image, 0, y));
            Assert.Equal((0, 255, 0), At(image, 98, y));
        }
    }

    private static (int, int, int) At(RgbaImage image, int x, int y)
    {
        int at = ((y * image.Width) + x) * 4;
        return (image.Pixels[at], image.Pixels[at + 1], image.Pixels[at + 2]);
    }

    private static RgbaImage Draw(string html, string svg, int width, int height)
    {
        var images = new ImageStore(url => url.EndsWith("a.svg", System.StringComparison.Ordinal) ? Encoding.UTF8.GetBytes(svg) : null, "https://document.invalid/");
        var options = new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = width, ViewportHeight = height, Images = images, Replaced = images, BaseUrl = "https://document.invalid/" };
        var list = new DisplayList();
        HtmlPage.Create(html, options).Paint(list, null);
        return DisplayListRasterizer.Render(list, width, height, new RasterOptions { Background = PaintColor.White, Images = images });
    }
}
