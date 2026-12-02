using OneRender.Image;
using Xunit;

namespace OneRender.Tests;

/// <summary>
/// A transform whose matrix falls outside the display list's coordinate range (±1e9) is not drawn; it never fails the paint.
/// </summary>
public class TransformRangeTests
{
    // A scale of 5 about the middle of a box a billion pixels from the origin moves the box by about -2e9: the matrix cannot be stored.
    [Fact]
    public void AScaleAboutADistantOriginPaintsWithoutThrowing()
    {
        const string Html = "<!DOCTYPE html><html><head><style>.c::-webkit-slider-thumb{transform:scale(5)}.c::-webkit-slider-thumb{margin-left:1e9px}</style></head>"
            + "<body><input type=range class=c></body></html>";
        RgbaImage img = HtmlRender.ToImage(Html, new HtmlRenderOptions { Width = 100, Height = 40 });
        Assert.Equal(100, img.Width);
    }

    [Fact]
    public void AHugeTranslationOnABoxPaintsWithoutThrowing()
    {
        const string Html = "<!DOCTYPE html><html><body><div style='width:1e9px;height:10px;margin-left:1e9px;transform:scale(9)'>x</div>"
            + "<div style='transform:translateX(1e30px)'>y</div></body></html>";
        RgbaImage img = HtmlRender.ToImage(Html, new HtmlRenderOptions { Width = 100, Height = 40 });
        Assert.Equal(100, img.Width);
    }
}
