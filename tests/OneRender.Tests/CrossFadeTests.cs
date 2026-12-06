using OneRender.Image;
using Xunit;

namespace OneRender.Tests;

/// <summary>cross-fade() (CSS Images 4 section 2.6): the weighted average of its arguments in premultiplied color.</summary>
public class CrossFadeTests
{
    private static RgbaImage Render(string body, int w = 64, int h = 64) =>
        HtmlRender.ToImage("<!DOCTYPE html><html><body style='margin:0'>" + body, new HtmlRenderOptions { Width = w, Height = h });

    private static void Near((int R, int G, int B) expected, RgbaImage img, int x, int y, int tol = 2)
    {
        int o = ((y * img.Width) + x) * 4;
        (int r, int g, int b) = (img.Pixels[o], img.Pixels[o + 1], img.Pixels[o + 2]);
        Assert.True(
            Math.Abs(r - expected.R) <= tol && Math.Abs(g - expected.G) <= tol && Math.Abs(b - expected.B) <= tol,
            "pixel (" + x + "," + y + ") is " + r + "," + g + "," + b + ", expected " + expected.R + "," + expected.G + "," + expected.B);
    }

    [Theory]
    [InlineData("cross-fade(50% #f00, 50% #00f)")]
    [InlineData("cross-fade(50% #f00, #00f)")]
    [InlineData("cross-fade(100% #f00, 100% #00f)")]
    public void ColorsAverageInProportion(string value)
    {
        // An omitted percentage takes what the others leave; percentages summing past 100% are rescaled to 100%.
        RgbaImage img = Render("<div style='width:32px;height:32px;background-image:" + value + "'></div>");
        Near((128, 0, 128), img, 16, 16);
    }

    [Fact]
    public void ShortfallIsTransparent()
    {
        // 25% black and nothing else is a quarter-opaque black over the white canvas, not a lighter gray of an opaque image.
        RgbaImage img = Render("<div style='width:32px;height:32px;background-image:cross-fade(25% #000)'></div>");
        Near((191, 191, 191), img, 16, 16);
    }

    [Fact]
    public void ColorsAreAveragedPremultiplied()
    {
        // A nearly transparent red barely tints a green: the average is of premultiplied colors, so the result is translucent green.
        RgbaImage img = Render("<div style='width:32px;height:32px;background-image:cross-fade(color(srgb 1 0 0 / 0.01), color(srgb 0 1 0 / 1))'></div>");
        (int r, int g, int b) = (img.Pixels[((16 * img.Width) + 16) * 4], img.Pixels[(((16 * img.Width) + 16) * 4) + 1], img.Pixels[(((16 * img.Width) + 16) * 4) + 2]);
        Assert.True(r > 120 && r < 140 && g > 240 && b > 120 && b < 140, r + "," + g + "," + b);
    }

    [Fact]
    public void AGradientArgumentIsScaledToTheBox()
    {
        RgbaImage img = Render("<div style='width:40px;height:20px;background-image:cross-fade(50% linear-gradient(#f00,#f00), 50% #0f0)'></div>");
        Near((128, 128, 0), img, 20, 10);
    }
}
