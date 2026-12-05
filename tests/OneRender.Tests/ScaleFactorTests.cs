using OneImage;
using OneRender.Image;
using OneRender.Interaction;

namespace OneRender.Tests;

/// <summary>
/// CSS Transforms 1 §scale functions and Transforms 2 §scale: a factor is a number or a percentage, and 50% is the number 0.5.
/// A 100 x 20 green box scaled about its top-left corner covers 100 x 20 times the factors.
/// </summary>
public class ScaleFactorTests
{
    private static RgbaImage Render(string style) =>
        HtmlRender.ToImage(
            "<!DOCTYPE html><html><body style='margin:0'><div style='width:100px;height:20px;background:#0f0;transform-origin:0 0;" + style + "'></div>",
            new HtmlRenderOptions { Width = 120, Height = 60 });

    private static bool Green(RgbaImage img, int x, int y)
    {
        int o = ((y * img.Width) + x) * 4;
        return img.Pixels[o] < 64 && img.Pixels[o + 1] > 192 && img.Pixels[o + 2] < 64;
    }

    [Theory]
    [InlineData("transform:scaleX(50%)")]
    [InlineData("transform:scaleX(0.5)")]
    [InlineData("transform:scale(50%,100%)")]
    [InlineData("transform:scale(.5, 1)")]
    [InlineData("transform:scale3d(50%,1,1)")]
    [InlineData("scale:50% 100%")]
    [InlineData("scale:0.5 1")]
    public void HalvesTheWidth(string style)
    {
        RgbaImage img = Render(style);
        Assert.True(Green(img, 25, 10));
        Assert.False(Green(img, 75, 10));
    }

    [Theory]
    [InlineData("transform:scaleY(200%)")]
    [InlineData("transform:scaleY(2)")]
    [InlineData("transform:scale(100%,200%)")]
    [InlineData("scale:100% 200%")]
    public void DoublesTheHeight(string style)
    {
        RgbaImage img = Render(style);
        Assert.True(Green(img, 50, 35));
        Assert.False(Green(img, 50, 45));
    }

    [Theory]
    [InlineData("transform:scale(50%)")]
    [InlineData("scale:50%")]
    public void UniformPercentage(string style)
    {
        RgbaImage img = Render(style);
        Assert.True(Green(img, 25, 5));
        Assert.False(Green(img, 75, 5));
        Assert.False(Green(img, 25, 15));
    }

    [Theory]
    [InlineData("")]
    [InlineData("<!DOCTYPE html>")]
    public void StylesheetRuleAndQuirksMode(string doctype)
    {
        RgbaImage img = HtmlRender.ToImage(
            doctype + "<style>div{width:100px;height:20px;background:#0f0;transform:scaleX(50%);transform-origin:0 0}</style><div></div>",
            new HtmlRenderOptions { Width = 120, Height = 60 });
        Assert.True(Green(img, 30, 10));
        Assert.False(Green(img, 75, 10));
    }

    [Theory]
    [InlineData(1f, 800, 600)]
    [InlineData(2f, 800, 600)]
    [InlineData(1.5f, 200, 100)]
    public void TheReportedMarkupAtOtherViewports(float dpr, int w, int h)
    {
        RgbaImage img = HtmlRender.ToImage(
            "<div style=\"width:100px;height:20px;background:#0f0;transform:scaleX(50%);transform-origin:0 0\">",
            new HtmlRenderOptions { Width = w, Height = h, DevicePixelRatio = dpr });
        int x(int css) => (int)(css * dpr);
        Assert.True(Green(img, x(30), x(10)));
        Assert.False(Green(img, x(75), x(10)));
    }

    [Theory]
    [InlineData("transform:scaleX(50%)", "matrix(0.5, 0, 0, 1, 0, 0)")]
    [InlineData("transform:scaleX(0.5)", "matrix(0.5, 0, 0, 1, 0, 0)")]
    [InlineData("transform:scale(50%)", "matrix(0.5, 0, 0, 0.5, 0, 0)")]
    [InlineData("transform:scale(50%, 200%)", "matrix(0.5, 0, 0, 2, 0, 0)")]
    [InlineData("transform:scaleY(25%)", "matrix(1, 0, 0, 0.25, 0, 0)")]
    [InlineData("transform:scale3d(50%, 100%, 200%)", "matrix3d(0.5, 0, 0, 0, 0, 1, 0, 0, 0, 0, 2, 0, 0, 0, 0, 1)")]
    public void ResolvedTransform(string style, string expected)
    {
        InteractivePage p = Ix.Page("<div id=t style='width:100px;height:20px;transform-origin:0 0;" + style + "'></div>", 400, 300);
        string v = p.GetResolvedValue(Ix.Id(p, "t"), "transform")!;
        Assert.Equal(expected, v);
    }

    [Fact]
    public void HitTestFollowsThePercentageScale()
    {
        InteractivePage p = Ix.Page("<div id=s style='margin:0;width:100px;height:20px;transform:scaleX(50%);transform-origin:0 0'></div>", 400, 300);
        Assert.Equal("s", Ix.At(p, 25, 10));
        Assert.NotEqual("s", Ix.At(p, 75, 10));
    }

    [Fact]
    public void ResolvedScaleProperty()
    {
        InteractivePage p = Ix.Page("<div id=t style='width:100px;height:20px;scale:50% 200%'></div>", 400, 300);
        Assert.Equal("0.5 2", p.GetResolvedValue(Ix.Id(p, "t"), "scale"));
    }
}
