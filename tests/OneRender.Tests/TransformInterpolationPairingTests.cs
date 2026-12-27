using RecursiveAI.OneHtml.Mutation;
using OneRender.Animation;
using OneRender.Image;
using OneRender.Interaction;

namespace OneRender.Tests;

/// <summary>Which transform functions pair up, and what interpolating perspective() clamps (CSS Transforms 2 §10 and §12).</summary>
public class TransformInterpolationPairingTests
{
    private static byte[] Draw(string style, string head = "") => HtmlRender.ToImage(
        "<!DOCTYPE html><html><head><style>body{margin:0}div{width:80px;height:80px;margin:50px;border-left:solid 40px blue;background:green;" + style
            + "}" + head + "</style></head><body><div></div></body></html>",
        new HtmlRenderOptions { Width = 300, Height = 260, AnimationTime = 0 }).Pixels;

    [Theory]
    // skewX() and skewY() share no primitive: the lists fall back to matrices, both the identity here.
    [InlineData("skewX(0deg) rotate(0deg)", "matrix(1,0,0,1,0,0)", "skewY(0deg) rotate(360deg)", "cubic-bezier(0,1,1,0)")]
    // Extrapolated to 0.53px, taken as 1px.
    [InlineData("perspective(1px) translateZ(0.5px)", "perspective(1px) translateZ(0.5px)", "perspective(10px) translateZ(0.5px)", "cubic-bezier(0,-1,1,-2)")]
    public void TheMidpointDrawsAsTheExpectedValue(string from, string expected, string to, string easing)
    {
        byte[] animated = Draw("animation:k 1000000s " + easing + " -500000s", "@keyframes k{from{transform:" + from + "}to{transform:" + to + "}}");
        Assert.True(animated.AsSpan().SequenceEqual(Draw("transform:" + expected)));
    }

    [Fact]
    public void ScriptKeyframesInEmFollowAFontSizeChange()
    {
        MutableDocument doc = MutableDocument.Parse("<!DOCTYPE html><html><body><div id=d style='width:10px;height:10px;font-size:30px'></div></body></html>");
        InteractivePage page = InteractivePage.Create(doc, new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 100, ViewportHeight = 100 });
        MutableNode d = doc.GetElementById("d");
        PageAnimation a = page.Animate(d, [new AnimationKeyframe().Set("transform", "translateX(0em)"), new AnimationKeyframe().Set("transform", "translateX(4em)")], new AnimationTiming { Duration = 1000 });
        a.Pause();
        a.CurrentTime = 500;
        Assert.Equal("matrix(1, 0, 0, 1, 60, 0)", page.GetAnimatedValue(d, "transform"));
        d.SetAttribute("style", "width:10px;height:10px;font-size:15px");
        page.Flush();
        Assert.Equal("matrix(1, 0, 0, 1, 30, 0)", page.GetAnimatedValue(d, "transform"));
    }

    [Theory]
    // `unset` in a keyframe is the initial value here, not the value underneath.
    [InlineData("transform-origin:30px 40px", "transform-origin", "unset", "20px 20px", "50px 50px")]
    // Nothing adds to perspective: none, so the pair is discrete and the start stands.
    [InlineData("perspective:100px", "perspective", "100px", "none", "200px")]
    [InlineData("", "rotate", "none", "0 0 2 90deg", "0deg")]
    public void AScriptKeyframeAtItsStart(string style, string property, string from, string to, string expected)
    {
        MutableDocument doc = MutableDocument.Parse("<!DOCTYPE html><html><body><div id=d style='width:100px;height:100px;" + style + "'></div></body></html>");
        InteractivePage page = InteractivePage.Create(doc, new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 200, ViewportHeight = 200 });
        MutableNode d = doc.GetElementById("d");
        AnimationComposite add = property == "perspective" ? AnimationComposite.Add : AnimationComposite.Replace;
        PageAnimation a = page.Animate(d, [new AnimationKeyframe { Composite = add }.Set(property, from), new AnimationKeyframe { Composite = add }.Set(property, to)], new AnimationTiming { Duration = 1000 });
        a.Pause();
        a.CurrentTime = 0;
        Assert.Equal(expected, page.GetAnimatedValue(d, property));
    }

    [Fact]
    public void TheAxisOfARotationTakesMathFunctions()
    {
        MutableDocument doc = MutableDocument.Parse("<!DOCTYPE html><html><body><div id=d style='font-size:10px;rotate:calc(sign(1em - 1px) * 2) 0 0 10deg'></div></body></html>");
        InteractivePage page = InteractivePage.Create(doc, new HtmlPageOptions(FontProviders.CreateDefault()));
        Assert.Equal("x 10deg", page.GetResolvedValue(doc.GetElementById("d"), "rotate"));
    }
}
