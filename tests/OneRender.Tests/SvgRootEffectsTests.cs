using OneRender.Image;
using Xunit;

namespace OneRender.Tests;

/// <summary>
/// Opacity, filter, mask and clip path of an outermost <c>svg</c> are the box's, applied once; the drawing inside does not repeat them. The
/// expected colours are those Chrome draws.
/// </summary>
public class SvgRootEffectsTests
{
    private const string Head = "<!DOCTYPE html><style>body{margin:0;background:#fff}svg{display:block}";
    private const string Defs = "<filter id=f x=-1 y=-1 width=3 height=3><feOffset dx=10 /></filter>" +
        "<mask id=m maskUnits=userSpaceOnUse x=0 y=0 width=60 height=40><rect width=60 height=40 fill='#808080' /></mask>";

    private static int Red(string css, string attributes, int x, string inner = "<rect width=20 height=20></rect>")
    {
        RgbaImage img = HtmlRender.ToImage(Head + css + "</style><svg width=60 height=40 " + attributes + ">" + Defs + inner + "</svg>",
            new HtmlRenderOptions { Width = 80, Height = 60 });
        return img.Pixels[((10 * img.Width) + x) * 4];
    }

    [Theory]
    [InlineData("opacity", ".5", 127)]
    [InlineData("filter", "invert(0.8)", 204)]
    [InlineData("mask", "url(#m)", 127)]
    public void AnEffectIsAppliedOnce(string property, string value, int expected)
    {
        Assert.InRange(Red("", "style='" + property + ":" + value + "'", 5), expected - 2, expected + 2);
        Assert.InRange(Red("svg{" + property + ":" + value + "}", "", 5), expected - 2, expected + 2);
        Assert.InRange(Red("", property + "='" + value + "'", 5), expected - 2, expected + 2);
    }

    // The filter moves the square ten pixels, not twenty.
    [Theory]
    [InlineData("", "style='filter:url(#f)'")]
    [InlineData("svg{filter:url(#f)}", "")]
    [InlineData("", "filter='url(#f)'")]
    public void AReferencedFilterIsAppliedOnce(string css, string attributes)
    {
        Assert.Equal(255, Red(css, attributes, 5));
        Assert.Equal(0, Red(css, attributes, 25));
        Assert.Equal(255, Red(css, attributes, 35));
    }

    // What inner elements inherit, by default or by asking, still reaches them.
    [Theory]
    [InlineData("style='fill:#800000'", "<rect width=20 height=20></rect>", 128)]
    [InlineData("style='color:#800000' fill=currentColor", "<rect width=20 height=20></rect>", 128)]
    [InlineData("style='visibility:hidden'", "<rect width=20 height=20></rect>", 255)]
    [InlineData("style='opacity:.5'", "<rect width=20 height=20 style='opacity:inherit'></rect>", 191)]
    [InlineData("opacity='.5'", "<rect width=20 height=20 opacity=inherit></rect>", 191)]
    public void InheritedValuesReachTheDrawing(string attributes, string inner, int expected) =>
        Assert.InRange(Red("", attributes, 5, inner), expected - 2, expected + 2);
}
