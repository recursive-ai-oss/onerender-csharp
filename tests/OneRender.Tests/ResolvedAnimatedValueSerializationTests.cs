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

    [Fact]
    public void AnAnimatedBackgroundListIsRepeatedToTheNumberOfImages()
    {
        InteractivePage p = Page("@keyframes k{from{background-size:2px 2px,4px 4px}to{background-size:2px 2px,4px 4px}}#a{width:100px;height:40px;"
            + "background-image:linear-gradient(red,red),linear-gradient(red,red),linear-gradient(red,red);animation:k 1s linear paused}");
        p.Advance(0);
        Assert.Equal("2px 2px, 4px 4px, 2px 2px", p.GetAnimatedValue(Ix.Id(p, "a"), "background-size"));
    }

    [Theory]
    [InlineData("padding-inline", "10px 30px", "20px", "padding-left", "15px", "padding-right", "25px")]
    [InlineData("margin-block", "10px 30px", "20px", "margin-top", "15px", "margin-bottom", "25px")]
    [InlineData("padding-inline-start", "10px", "20px", "padding-left", "15px", "padding-right", null)]
    [InlineData("inline-size", "10px", "20px", "width", "15px", "height", null)]
    public void AScriptKeyframeMayNameAFlowRelativeProperty(string name, string from, string to, string first, string? expected, string second, string? other)
    {
        InteractivePage p = Page("#a{width:100px;height:10px}");
        PageAnimation a = p.Animate(Ix.Id(p, "a"), [new AnimationKeyframe().Set(name, from), new AnimationKeyframe().Set(name, to)], new AnimationTiming { Duration = 1000 });
        a.Pause();
        a.CurrentTime = 500;
        Assert.Equal(expected, p.GetAnimatedValue(Ix.Id(p, "a"), first));
        Assert.Equal(other, p.GetAnimatedValue(Ix.Id(p, "a"), second));
    }

    [Theory]
    [InlineData("", "padding-left", "padding-top")]
    [InlineData("writing-mode:vertical-rl;", "padding-top", "padding-left")]
    public void ATransitionOfAFlowRelativeShorthandFollowsTheWritingMode(string mode, string moves, string stays)
    {
        InteractivePage p = Page("#a{" + mode + "padding:10px;transition:padding-inline 10s linear -5s}#a:focus{padding:20px}", "<div id=a tabindex=0></div>");
        p.Advance(0);
        p.Focus(Ix.Id(p, "a"));
        p.Advance(0);
        Assert.Equal("15px", p.GetAnimatedValue(Ix.Id(p, "a"), moves));
        Assert.Null(p.GetAnimatedValue(Ix.Id(p, "a"), stays));
    }

    [Theory]
    [InlineData("skewX(30deg)", "skewX(70deg)", AnimationComposite.Accumulate, "matrix(1, 0, -11.4301, 1, 0, 0)")]
    [InlineData("scale(2)", "scale(4)", AnimationComposite.Accumulate, "matrix(3, 0, 0, 3, 0, 0)")]
    [InlineData("translateX(10px) rotate(0deg) scaleX(2)", "translateX(30px) scaleX(2)", AnimationComposite.Replace, "matrix(2, 0, 0, 1, 20, 0)")]
    [InlineData("rotate(720deg) scaleX(2)", "rotate(0deg) translateX(0px)", AnimationComposite.Replace, "matrix(1.5, 0, 0, 1, 0, 0)")]
    public void TransformListsAccumulatePairwiseAndKeepTheirPairedPrefix(string from, string to, AnimationComposite composite, string expected)
    {
        InteractivePage p = Page("#a{width:10px;height:10px;transform:" + (composite == AnimationComposite.Accumulate ? "skewX(45deg)" : "none") + "}");
        if (from.StartsWith("scale", StringComparison.Ordinal))
        {
            p = Page("#a{width:10px;height:10px;transform:scale(1)}");
        }

        PageAnimation a = p.Animate(Ix.Id(p, "a"), [new AnimationKeyframe { Composite = composite }.Set("transform", from), new AnimationKeyframe { Composite = composite }.Set("transform", to)], new AnimationTiming { Duration = 1000 });
        a.Pause();
        a.CurrentTime = 500;
        Assert.Equal(expected, Value(p, "transform"));
    }

    [Theory]
    [InlineData("scale", "2 1", "3 1", "4 1", "7 1")]
    [InlineData("translate", "100px 200px", "10px 50%", "30px 50%", "120px calc(50% + 200px)")]
    [InlineData("rotate", "100deg", "10deg", "30deg", "120deg")]
    [InlineData("rotate", "x 90deg", "x 90deg", "x 90deg", "x 180deg")]
    public void TheSingleTransformPropertiesAddIntoOneValue(string property, string underlying, string from, string to, string expected)
    {
        InteractivePage p = Page("#a{width:10px;height:10px;" + property + ":" + underlying + "}");
        PageAnimation a = p.Animate(Ix.Id(p, "a"), [new AnimationKeyframe { Composite = AnimationComposite.Add }.Set(property, from), new AnimationKeyframe { Composite = AnimationComposite.Add }.Set(property, to)], new AnimationTiming { Duration = 1000 });
        a.Pause();
        a.CurrentTime = 500;
        Assert.Equal(expected, Value(p, property));
    }

    [Fact]
    public void ATransitionToASingularMatrixDoesNotStart()
    {
        InteractivePage p = Page("#a{width:10px;height:10px;transition:transform 10s}#a:focus{transform:matrix(0,0,0,0,0,0)}", "<div id=a tabindex=0></div>");
        p.Advance(0);
        p.Focus(Ix.Id(p, "a"));
        p.Advance(0);
        Assert.Null(p.GetAnimatedValue(Ix.Id(p, "a"), "transform"));
    }
}
