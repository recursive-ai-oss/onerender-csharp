using OneRender.Interaction;
using Xunit;

namespace OneRender.Tests;

/// <summary>The canonical computed text of values that have many spellings.</summary>
public class ComputedCanonicalValueTests
{
    private static string Value(string property, string written, string extra = "")
    {
        InteractivePage p = Ix.Page("<div id=t style='font-size:40px;" + extra + property + ":" + written + "'></div>", 400, 300);
        return p.GetResolvedValue(Ix.Id(p, "t"), property)!;
    }

    [Theory]
    [InlineData("rect(0px 3em 2% 1px)", "inset(0px calc(100% - 120px) 98% 1px)")]
    [InlineData("rect(0px calc(100% - 20px) 2% 3em)", "inset(0px calc(0% + 20px) 98% 120px)")]
    [InlineData("xywh(0px 1px 2% 3em)", "inset(1px 98% calc(100% - 121px) 0px)")]
    [InlineData("circle(closest-side at right 80px bottom 70%)", "circle(at calc(100% - 80px) 30%)")]
    [InlineData("circle() margin-box", "circle()")]
    [InlineData("polygon(evenodd round 6pt, 1px 2px, 3em 4em)", "polygon(evenodd round 8px, 1px 2px, 120px 160px)")]
    [InlineData("path(&quot;M10,10h80v80h-80z&quot;)", "path(\"M 10 10 H 90 V 90 H 10 Z\")")]
    [InlineData("shape(from 10px 10px, arc to 50px 4px of 10px small ccw rotate 0deg)", "shape(from 10px 10px, arc to 50px 4px of 10px)")]
    public void ShapeOutside(string written, string expected) => Assert.Equal(expected, Value("shape-outside", written));

    [Theory]
    [InlineData("radial-gradient(at center, red, blue)", "radial-gradient(rgb(255, 0, 0), rgb(0, 0, 255))")]
    [InlineData("radial-gradient(ellipse farthest-corner at 10%, red, blue)", "radial-gradient(at 10% 50%, rgb(255, 0, 0), rgb(0, 0, 255))")]
    [InlineData("linear-gradient(to bottom, red, blue)", "linear-gradient(rgb(255, 0, 0), rgb(0, 0, 255))")]
    [InlineData("linear-gradient(to bottom left, red, blue)", "linear-gradient(to left bottom, rgb(255, 0, 0), rgb(0, 0, 255))")]
    [InlineData("conic-gradient(from 0.5turn at center, red, blue)", "conic-gradient(from 180deg, rgb(255, 0, 0), rgb(0, 0, 255))")]
    public void Gradients(string written, string expected) => Assert.Equal(expected, Value("background-image", written));

    [Theory]
    [InlineData("rotate", "400grad x", "x 360deg")]
    [InlineData("rotate", "0 0 -1 90deg", "-90deg")]
    [InlineData("will-change", "scroll-position, contents", "scroll-position, contents")]
    [InlineData("font-variation-settings", "\"wght\" 100, \"wdth\" 200, \"wght\" calc(1em / 1px)", "\"wdth\" 200, \"wght\" 40")]
    [InlineData("animation-timing-function", "linear(0% 0, 100% 1)", "linear(0 0%, 1 100%)")]
    [InlineData("animation-timing-function", "steps(calc(5 / 2), start)", "steps(3, start)")]
    [InlineData("grid-template-rows", "1px [a] repeat(1, 2px 3px) [b] 4px", "1px [a] repeat(1, 2px 3px) [b] 4px")]
    public void Other(string property, string written, string expected) => Assert.Equal(expected, Value(property, written));
}
