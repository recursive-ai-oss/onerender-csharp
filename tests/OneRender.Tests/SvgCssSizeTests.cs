using OneRender.Image;
using OneRender.Layout;
using Xunit;

namespace OneRender.Tests;

/// <summary>Which CSS sizes reach the elements of an inline svg.</summary>
public class SvgCssSizeTests
{
    private const string Head = "<!DOCTYPE html><style>body{margin:0;background:#fff}svg{display:block}</style>";

    private static string Pixel(string body, int x, int y)
    {
        RgbaImage img = HtmlRender.ToImage(Head + body, new HtmlRenderOptions { Width = 100, Height = 100 });
        int o = ((y * img.Width) + x) * 4;
        return img.Pixels[o] + "," + img.Pixels[o + 1] + "," + img.Pixels[o + 2];
    }

    [Theory]
    [InlineData("<svg width=100 height=100><svg style='width:10px;height:10px'><rect width=100 height=100 fill=blue /></svg></svg>")]
    [InlineData("<svg width=100 height=100><defs><symbol id=s><rect width=100 height=100 fill=blue /></symbol></defs><use href='#s' style='width:10px;height:10px'/></svg>")]
    public void TheSizeOfANestedSvgOrAUseComesFromAttributes(string body) => Assert.Equal("0,0,255", Pixel(body, 50, 50));

    [Theory]
    [InlineData("<svg width=100 height=100><rect style='width:50vw;height:50vh' fill=blue /></svg>")]
    [InlineData("<svg width=100 height=100><rect width=50vw height=50vh fill=blue /></svg>")]
    public void AShapesViewportRelativeSizeIsResolved(string Body)
    {
        Assert.Equal("0,0,255", Pixel(Body, 40, 40));
        Assert.Equal("255,255,255", Pixel(Body, 60, 60));
    }
}
