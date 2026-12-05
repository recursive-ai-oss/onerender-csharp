using OneRender.Image;
using OneRender.Interaction;
using OneRender.Style;
using RecursiveAI.OneHtml;
using Xunit;

namespace OneRender.Tests;

/// <summary>Serialization of animated and computed values: shortest basic shapes, shorthands, used offsets and matrices.</summary>
public class ResolvedAnimatedValueSerializationTests
{
    private static InteractivePage Page(string css, string body = "<div id=a></div>")
    {
        string html = Ix.Head.Replace("</style>", css + "</style>", StringComparison.Ordinal) + body + "</body></html>";
        return InteractivePage.Create(html, new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 400, ViewportHeight = 300, AnimationTime = 0 });
    }

    private static string Value(InteractivePage p, string property) => p.GetResolvedValue(Ix.Id(p, "a"), property)!;

    [Theory]
    [InlineData("clip-path:inset(0px)", "inset(0px)")]
    [InlineData("clip-path:inset(10px 20px 10px 20px)", "inset(10px 20px)")]
    [InlineData("clip-path:inset(1px 2px 3px 2px)", "inset(1px 2px 3px)")]
    [InlineData("clip-path:inset(10px round 5px)", "inset(10px round 5px)")]
    [InlineData("clip-path:inset(10px round 5px 6px / 1px)", "inset(10px round 5px 6px / 1px)")]
    [InlineData("clip-path:circle(25%)", "circle(25%)")]
    [InlineData("clip-path:circle(30px at 0 0)", "circle(30px at 0% 0%)")]
    public void BasicShapesSerializeInTheShortestForm(string declaration, string expected)
    {
        InteractivePage p = Page("#a{width:100px;height:40px;" + declaration + "}");
        Assert.Equal(expected, Value(p, "clip-path"));
    }

    [Fact]
    public void AClipPathAnimationKeepsTheShortFormsAndZeroLengthsStayPercentages()
    {
        InteractivePage p = Page("@keyframes k{from{clip-path:circle(0px)}to{clip-path:circle(50%)}}#a{width:100px;height:40px;animation:k 1s linear both}");
        p.Advance(0);
        p.Advance(250);
        Assert.Equal("circle(12.5%)", Value(p, "clip-path"));
    }

    [Fact]
    public void AspectRatioWritesBothNumbers()
    {
        InteractivePage p = Page("#a{width:100px;aspect-ratio:1}");
        Assert.Equal("1 / 1", Value(p, "aspect-ratio"));
    }

    [Theory]
    [InlineData("white-space:normal", "normal")]
    [InlineData("white-space:nowrap", "nowrap")]
    [InlineData("white-space:pre", "pre")]
    [InlineData("white-space:pre-wrap", "pre-wrap")]
    [InlineData("white-space:pre-line", "pre-line")]
    [InlineData("background-position:10px 20px", "10px 20px")]
    [InlineData("background-position:left top, right bottom;background-image:none,none", "0% 0%, 100% 100%")]
    [InlineData("font-size-adjust:0.5", "0.5")]
    [InlineData("font-size-adjust:none", "none")]
    [InlineData("font-size-adjust:cap-height 0.7", "cap-height 0.7")]
    [InlineData("font-size-adjust:from-font", "from-font")]
    public void ShorthandsAndNewPropertiesAreReported(string declaration, string expected)
    {
        InteractivePage p = Page("#a{width:100px;height:40px;" + declaration + "}");
        string property = declaration.Substring(0, declaration.IndexOf(':', StringComparison.Ordinal));
        Assert.Equal(expected, Value(p, property));
    }

    [Fact]
    public void FontSizeAdjustInheritsAndInterpolatesAsANumber()
    {
        InteractivePage p = Page("@keyframes k{from{font-size-adjust:0.3}to{font-size-adjust:0.6}}#a{font-size-adjust:0.5}#a b{display:block}#a.go{animation:k 1s linear both}", "<div id=a><b id=in>x</b></div>");
        Assert.Equal("0.5", p.GetResolvedValue(Ix.Id(p, "in"), "font-size-adjust"));
    }

    [Fact]
    public void ResolvedLeftIsTheUsedOffsetOfAPositionedBox()
    {
        InteractivePage p = Page("@keyframes k{from{left:0px}to{left:50%}}#a{position:relative;width:100px;height:20px;animation:k 1s linear both}");
        p.Advance(0);
        p.Advance(250);
        Assert.Equal("50px", Value(p, "left"));
        Assert.Equal("0px", Value(p, "top"));
    }

    [Fact]
    public void TheStaticSerializerGivesTheUsedOffsetOfARelativeBox()
    {
        // The serializer given a fragment answers without a page: auto is 0px, a percentage and a calc() are px of the container's content box.
        InteractivePage p = Page("#a{position:relative;left:auto;top:calc(10px + 10%);right:5%;width:100px;height:20px}", "<div style='width:300px;height:100px'><div id=a></div></div>");
        var s = p.Page.Styled.FindBySource(Ix.Id(p, "a").Index);
        var box = p.Page.Boxes.PrincipalBox(s);
        var fragment = p.Page.Fragments.FragmentOf(box);
        Assert.Equal("-15px", ComputedStyleSerializer.Get(s, "left", fragment));
        Assert.Equal("20px", ComputedStyleSerializer.Get(s, "top", fragment));
        Assert.Equal("15px", ComputedStyleSerializer.Get(s, "right", fragment));
        Assert.Equal("-20px", ComputedStyleSerializer.Get(s, "bottom", fragment));
    }

    [Fact]
    public void ResolvedTransformIsTheMatrixAndTheOriginsAreUsedOffsets()
    {
        InteractivePage p = Page("#a{width:100px;height:20px;transform:translate(10%,5px);transform-origin:100% 50%;perspective-origin:25% 0}");
        Assert.Equal("matrix(1, 0, 0, 1, 10, 5)", Value(p, "transform"));
        Assert.Equal("100px 10px", Value(p, "transform-origin"));
        Assert.Equal("25px 0px", Value(p, "perspective-origin"));
    }

    [Fact]
    public void ACustomPropertyAnimationShowsThroughTheSerializer()
    {
        InteractivePage p = Page("@property --x{syntax:'<length>';inherits:false;initial-value:0px}@keyframes k{from{--x:0px}to{--x:100px}}#a{width:50px;height:50px;animation:k 1s linear both}");
        p.Advance(0);
        p.Advance(500);
        var s = p.Page.Styled.FindBySource(Ix.Id(p, "a").Index);
        Assert.Equal("50px", ComputedStyleSerializer.Get(s, "--x"));
        Assert.Equal("50px", ComputedStyleSerializer.Get(s, "--x", default));
    }
}
