using OneRender.Image;
using OneRender.Interaction;
using Xunit;

namespace OneRender.Tests;

/// <summary>
/// Halfway values and composed values of properties that animate "by computed value" (CSS Values 4 §3, Web Animations 1 §5.4.4),
/// read back through the resolved value.
/// </summary>
public class AnimatedByComputedValueTests
{
    private static string? At(string property, string from, string to, string css = "", AnimationComposite composite = AnimationComposite.Replace, string? underlying = null)
    {
        string style = "#box{width:100px;height:100px;font-size:10px;" + (underlying is null ? string.Empty : property + ":" + underlying + ";") + css + "}";
        string html = Ix.Head.Replace("</style>", style + "</style>", StringComparison.Ordinal) + "<div id=box></div></body></html>";
        var p = InteractivePage.Create(html, new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 400, ViewportHeight = 300, AnimationTime = 0 });
        PageAnimation a = p.Animate(Ix.Id(p, "box"),
            [new AnimationKeyframe { Composite = composite }.Set(property, from), new AnimationKeyframe { Composite = composite }.Set(property, to)],
            new AnimationTiming { Duration = 1000, Fill = AnimationFill.Both });
        a.Pause();
        a.CurrentTime = 500;
        return p.GetResolvedValue(Ix.Id(p, "box"), property);
    }

    [Theory]
    [InlineData("border-spacing", "10px", "20px 30px", "15px 20px")]
    [InlineData("border-image-slice", "10", "20", "15")]
    [InlineData("border-image-width", "2", "4", "3")]
    [InlineData("border-image-outset", "2px", "4px", "3px")]
    [InlineData("shape-margin", "10px", "20px", "15px")]
    [InlineData("shape-image-threshold", "0.2", "0.4", "0.3")]
    [InlineData("clip", "rect(0px, 10px, 20px, 30px)", "rect(10px, 20px, 30px, 40px)", "rect(5px, 15px, 25px, 35px)")]
    [InlineData("font-style", "oblique 10deg", "oblique 20deg", "oblique 15deg")]
    [InlineData("filter", "hue-rotate(0deg)", "hue-rotate(90deg)", "hue-rotate(45deg)")]
    [InlineData("rotate", "0deg", "calc(sign(20em - 20px) * 90deg)", "45deg")]
    [InlineData("font-stretch", "100%", "calc(sign(20em - 20px) * 200%)", "150%")]
    [InlineData("grid-template-columns", "10px 1fr", "30px 40px", "20px 40px")]
    [InlineData("offset-path", "path('M 0 0 H 10')", "path('m 10 10 h 20')", "path(\"M 5 5 H 20\")")]
    [InlineData("offset-path", "ray(0rad closest-side)", "ray(90deg)", "ray(45deg)")]
    public void TheHalfwayValue(string property, string from, string to, string expected) => Assert.Equal(expected, At(property, from, to));

    [Theory]
    [InlineData("border-spacing", "10px", "20px", "30px")]
    [InlineData("border-top-left-radius", "10px", "20px", "30px")]
    [InlineData("object-position", "10px 10px", "20px 20px", "30px 30px")]
    [InlineData("filter", "blur(1px)", "blur(2px)", "blur(1px) blur(2px)")]
    [InlineData("text-shadow", "rgb(0, 0, 0) 1px 1px 0px", "rgb(0, 0, 0) 2px 2px 0px", "rgb(0, 0, 0) 1px 1px 0px, rgb(0, 0, 0) 2px 2px 0px")]
    public void AddedOnTheUnderlyingValue(string property, string underlying, string value, string expected) =>
        Assert.Equal(expected, At(property, value, value, composite: AnimationComposite.Add, underlying: underlying));
}
