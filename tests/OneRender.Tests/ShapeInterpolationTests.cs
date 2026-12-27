using OneRender.Image;
using OneRender.Interaction;
using Xunit;

namespace OneRender.Tests;

/// <summary>Interpolation and addition of basic shapes in <c>clip-path</c> (CSS Shapes 1 and 2).</summary>
public class ShapeInterpolationTests
{
    private static string Halfway(string from, string to)
    {
        string css = "@keyframes k{from{clip-path:" + from + "}to{clip-path:" + to + "}}#a{width:100px;height:100px;animation:k 1s linear both}";
        string html = Ix.Head.Replace("</style>", css + "</style>", StringComparison.Ordinal) + "<div id=a></div></body></html>";
        InteractivePage p = InteractivePage.Create(html, new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 400, ViewportHeight = 300, AnimationTime = 0 });
        p.Advance(0);
        p.Advance(500);
        return p.GetResolvedValue(Ix.Id(p, "a"), "clip-path")!;
    }

    [Theory]
    [InlineData("shape(from 0px 10px, line to 10px 20%, close)", "shape(from 10px 30px, line to 30px 40%, close)", "shape(from 5px 20px, line to 20px 30%, close)")]
    [InlineData("shape(from 0px 0px, curve by 40px 0px with 20px 30px / 40px 50px)", "shape(from 0px 0px, curve by 40px 0px with 20px 30px / 40px 150px)", "shape(from 0% 0%, curve by 40px 0% with 20px 30px / 40px 100px)")]
    [InlineData("shape(from 0px 0px, arc to 10px 10px of 10px)", "shape(from 0px 0px, arc to 30px 10px of 30px cw large)", "shape(from 0% 0%, arc to 20px 10px of 20px cw large)")]
    [InlineData("shape(from 0px 0px, hline by 60px, vline by 60px)", "path('M10 10 h20 v20')", "shape(from 5px 5px, hline by 40px, vline by 40px)")]
    [InlineData("shape(from top left, curve to 100% 50% with 20px 30px from origin / 40px 50px)", "shape(from top left, curve to 100% 50% with 20px 30px / 40px 150px from origin)", "shape(from 0% 0%, curve to 100% 50% with 20px 30px / 40px 100px)")]
    public void ShapeFunctionsInterpolateCommandByCommand(string from, string to, string expected) =>
        Assert.Equal(expected, Halfway(from, to));

    [Fact]
    public void CirclesAddValueByValue()
    {
        string css = "@keyframes k{from{clip-path:circle(10px at 25px 75%)}to{clip-path:circle(50px at 50px 50%)}}"
            + "#a{width:100px;height:100px;clip-path:circle(100px at 25px 25%);animation:k 1s linear both;animation-composition:add}";
        string html = Ix.Head.Replace("</style>", css + "</style>", StringComparison.Ordinal) + "<div id=a></div></body></html>";
        InteractivePage p = InteractivePage.Create(html, new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 400, ViewportHeight = 300, AnimationTime = 0 });
        p.Advance(0);
        Assert.Equal("circle(110px at 50px 100%)", p.GetResolvedValue(Ix.Id(p, "a"), "clip-path"));
    }

    [Fact]
    public void EachKeyframeMayAddToTheShapeUnderneath()
    {
        string css = "@keyframes k{from{clip-path:circle(10px at 25px 75%);animation-composition:add}to{clip-path:circle(50px at 50px center);animation-composition:add}}"
            + "#a{width:100px;height:100px;animation:k 100s linear -50s paused}";
        string html = Ix.Head.Replace("</style>", css + "</style>", StringComparison.Ordinal) + "<div id=a style='clip-path:circle(100px at 25px 25%)'></div></body></html>";
        InteractivePage p = InteractivePage.Create(html, new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 400, ViewportHeight = 300, AnimationTime = 0 });
        p.Advance(0);
        Assert.Equal("circle(130px at 62.5px 87.5%)", p.GetResolvedValue(Ix.Id(p, "a"), "clip-path"));
    }
}
