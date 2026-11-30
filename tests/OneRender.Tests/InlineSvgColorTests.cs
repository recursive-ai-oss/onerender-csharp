using OneRender.Image;
using Xunit;

namespace OneRender.Tests;

/// <summary>
/// Colours handed to an inline svg are the computed ones (CSS Color 4 sections 4 and 14), so every colour syntax the page can use
/// reaches the shapes, not only the syntax the svg renderer happens to read.
/// </summary>
public class InlineSvgColorTests
{
    // A 40 x 40 svg with a thick horizontal line through the middle; the pixel (20, 20) is on the line, (20, 2) is background.
    private const string Line = "<svg width='40' height='40' viewBox='0 0 8 8' fill='none' stroke='currentColor' stroke-width='2'><path d='M0 4h8'/></svg>";

    private static RgbaImage Render(string head, string body, string htmlAttrs = "") =>
        HtmlRender.ToImage("<!DOCTYPE html><html " + htmlAttrs + "><head><style>" + head + "</style></head><body style='margin:0'>" + body + "</body></html>",
            new HtmlRenderOptions { Width = 40, Height = 40 });

    private static (int R, int G, int B) At(RgbaImage img, int x, int y)
    {
        int o = ((y * img.Width) + x) * 4;
        return (img.Pixels[o], img.Pixels[o + 1], img.Pixels[o + 2]);
    }

    private static void Is((int R, int G, int B) expected, RgbaImage img, int x = 20, int y = 20, int tolerance = 2)
    {
        (int r, int g, int b) = At(img, x, y);
        Assert.True(Math.Abs(r - expected.R) <= tolerance && Math.Abs(g - expected.G) <= tolerance && Math.Abs(b - expected.B) <= tolerance,
            "pixel (" + x + "," + y + ") is " + r + "," + g + "," + b + ", expected " + expected);
    }

    // oklch(0.556 0 0) is the neutral grey #737373 (115) in sRGB.
    private static readonly (int, int, int) Grey = (115, 115, 115);

    [Theory]
    [InlineData(".a{color:oklch(0.556 0 0)}")]
    [InlineData(".a{color:#737373}")]
    [InlineData(".a{--m:oklch(0.556 0 0);color:var(--m)}")]
    [InlineData(".a{color:oklab(0.556 0 0)}")]
    [InlineData(".a{color:lab(48.4 0 0)}")]
    [InlineData(".a{color:color(srgb 0.451 0.451 0.451)}")]
    [InlineData(".a{color:color-mix(in srgb, #fff 50%, #000)}", 128)]
    public void CurrentColorFollowsTheInheritedColour(string css, int grey = 115)
    {
        RgbaImage img = Render(css, "<div class='a'>" + Line + "</div>");
        Is((grey, grey, grey), img, tolerance: 2);
        Is((255, 255, 255), img, 20, 2);
    }

    [Fact]
    public void ColorSetOnTheSvgItselfWins()
    {
        RgbaImage img = Render("svg{color:oklch(0.556 0 0)} .a{color:red}", "<div class='a'>" + Line + "</div>");
        Is(Grey, img);
    }

    [Fact]
    public void ColorSetOnAShapeFollowsIntoItsCurrentColor()
    {
        RgbaImage img = Render("path{color:oklch(0.556 0 0)}", Line.Replace("stroke='currentColor'", "").Replace("<path ", "<path stroke='currentColor' "));
        Is(Grey, img);
    }

    [Fact]
    public void FillAndStrokeTakeAnyColourSyntaxFromARule()
    {
        RgbaImage img = Render(".p{fill:oklch(0.556 0 0)}", "<svg width='40' height='40' viewBox='0 0 8 8'><path class='p' d='M0 0h8v8h-8z'/></svg>");
        Is(Grey, img);
        img = Render(".p{stroke:oklch(0.556 0 0)}", "<svg width='40' height='40' viewBox='0 0 8 8' stroke-width='2'><path class='p' d='M0 4h8'/></svg>");
        Is(Grey, img);
    }

    [Fact]
    public void FillThroughAVarOfAnotherSyntax()
    {
        RgbaImage img = Render(":root{--c:oklch(0.556 0 0)} .p{fill:var(--c)}", "<svg width='40' height='40' viewBox='0 0 8 8'><path class='p' d='M0 0h8v8h-8z'/></svg>");
        Is(Grey, img);
    }

    [Fact]
    public void StopColourTakesAnyColourSyntax()
    {
        RgbaImage img = Render("stop{stop-color:oklch(0.556 0 0)}",
            "<svg width='40' height='40'><defs><linearGradient id='g'><stop offset='0'/><stop offset='1'/></linearGradient></defs><rect width='40' height='40' fill='url(#g)'/></svg>");
        Is(Grey, img);
    }

    [Fact]
    public void LightDarkPicksByTheUsedColourScheme()
    {
        const string Css = ".p{fill:light-dark(#f00,#00f)}";
        const string Body = "<svg width='40' height='40' viewBox='0 0 8 8'><path class='p' d='M0 0h8v8h-8z'/></svg>";
        Is((255, 0, 0), Render(Css, Body));
        Is((0, 0, 255), Render(":root{color-scheme:dark}" + Css, Body));
    }

    [Fact]
    public void CurrentColorUnderADarkSchemeIsTheLightText()
    {
        // The used colour of the page is CanvasText, white in a dark scheme; the renderer's own default would be black.
        RgbaImage img = Render(":root{color-scheme:dark} body{background:#000}", Line);
        Is((255, 255, 255), img);
    }

    [Fact]
    public void AlphaIsKept()
    {
        RgbaImage img = Render(".a{color:oklch(0 0 0 / 0.5)}", "<div class='a'>" + Line + "</div>");
        Is((128, 128, 128), img, tolerance: 3);
        img = Render(".p{fill:rgb(0 0 0 / 50%)}", "<svg width='40' height='40' viewBox='0 0 8 8'><path class='p' d='M0 0h8v8h-8z'/></svg>");
        Is((128, 128, 128), img, tolerance: 3);
    }
}
