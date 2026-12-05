using OneRender.Animation;
using OneRender.Image;
using OneRender.Interaction;
using OneRender.Style;
using OneRender.Tree;
using RecursiveAI.OneHtml;
using Xunit;

namespace OneRender.Tests;

/// <summary>Transitions against animations, easing before flags, and the value types that animate by their own rules.</summary>
public class MotionCascadeAndValuesTests
{
    private static InteractivePage Page(string body, string css)
    {
        string html = Ix.Head.Replace("</style>", css + "</style>", StringComparison.Ordinal) + body + "</body></html>";
        return InteractivePage.Create(html, new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 400, ViewportHeight = 300, AnimationTime = 0 });
    }

    private static ComputedValues Values(InteractivePage p, string id) => p.Page.Styled.FindBySource(Ix.Id(p, id).Index).Values;

    private static string Read(InteractivePage p, string id, string prop)
    {
        Assert.True(Properties.TryGet(prop, out PropertyId pid));
        ComputedValues v = Values(p, id);
        return ComputedValueText.Get(pid, in v);
    }

    // Samples `prop` of #t under `animation: k 1s linear both` plus extra animation longhands.
    private static string Sample(string prop, string from, string to, double ms, string css = "", string animationExtra = "")
    {
        InteractivePage p = Page("<div id=t></div>", css + "@keyframes k{from{" + prop + ":" + from + "}to{" + prop + ":" + to + "}}#t{width:100px;height:20px;position:relative;animation:k 1s linear both;" + animationExtra + "}");
        p.Advance(ms);
        return Read(p, "t", prop);
    }

    [Fact]
    public void StepEasingTakesTheBeforeFlagOnlyBeforeTheActiveInterval()
    {
        // Web Animations 1 §4.10.1: set in the before phase going forwards, and in the after phase going backwards.
        Assert.True(new EffectSample(EffectPhase.Before, true, 0, 0, false).BeforeFlag);
        Assert.False(new EffectSample(EffectPhase.Before, true, 0, 0, true).BeforeFlag);
        Assert.True(new EffectSample(EffectPhase.After, true, 1, 0, true).BeforeFlag);
        Assert.False(new EffectSample(EffectPhase.Active, true, 0.5, 0, true).BeforeFlag);

        // CSS Easing 1 §2.2: steps(2, jump-both) at progress 0 is 0 with the before flag, 1/3 without.
        EasingFunction? both = EasingFunction.Step(2, StepPosition.JumpBoth);
        Assert.NotNull(both);
        Assert.Equal(0, both.Evaluate(0, true), 9);
        Assert.Equal(1.0 / 3, both.Evaluate(0, false), 9);
    }

    [Fact]
    public void StepEasingFollowsTheDirectedProgressOfReversedAnimations()
    {
        // steps(3) reversed: the directed progress is 1 at the start, and the easing of 1 is the last step, not the one below.
        const string reverse = "animation-timing-function:steps(3);animation-direction:reverse";
        Assert.Equal("1000px", Sample("left", "0px", "1000px", 0, animationExtra: reverse));
        Assert.Equal("666.666667px", Sample("left", "0px", "1000px", 100, animationExtra: reverse));
        Assert.Equal("333.333333px", Sample("left", "0px", "1000px", 400, animationExtra: reverse));
    }

    [Fact]
    public void AnimationHoldingAPropertyStartsNoTransitionOnIt()
    {
        // CSS Transitions 1 §3: the before-change and after-change styles both carry the animation's value.
        InteractivePage p = Page("<div id=a></div>", "@keyframes a{from{opacity:.1}to{opacity:.4}}#a{width:100px;height:20px;transition:opacity 1s linear;animation:a 1s linear both}#a.go{opacity:1}");
        var log = new List<string>();
        foreach (string t in new[] { "transitionrun", "transitionstart", "transitionend", "transitioncancel" })
        {
            p.Events.AddEventListener(EventTarget.Of(Ix.Id(p, "a")), t, e => log.Add(e.Type));
        }

        p.Advance(0);
        p.SetAttribute(Ix.Id(p, "a"), "class", "go");
        p.Flush();
        p.Advance(500);
        p.Advance(1500);
        Assert.Empty(log);
        Assert.Equal(0.4, Values(p, "a").Opacity, 6);
    }

    [Fact]
    public void AnElementThatWasNotDisplayedStartsNoTransitionWhenItAppears()
    {
        // CSS Transitions 1 §3: an element with no boxes at the previous style change has no before-change style.
        InteractivePage p = Page("<div id=a></div>", "#a{display:none;width:100px;height:20px;transition:display 1s linear allow-discrete,opacity 1s linear}#a.go{display:block}");
        var log = new List<string>();
        foreach (string t in new[] { "transitionrun", "transitionstart", "transitionend" })
        {
            p.Events.AddEventListener(EventTarget.Of(Ix.Id(p, "a")), t, e => log.Add(e.Type));
        }

        p.Advance(0);
        p.SetAttribute(Ix.Id(p, "a"), "class", "go");
        p.Flush();
        Assert.Equal("block", Read(p, "a", "display"));
        p.Advance(1500);
        Assert.Empty(log);
    }

    [Fact]
    public void TabSizeInterpolatesAsANumberOrALength()
    {
        Assert.Equal("4", Sample("tab-size", "2", "6", 500));
        Assert.Equal("15px", Sample("tab-size", "10px", "20px", 500));
    }

    [Fact]
    public void FontStretchInterpolatesAsAPercentage()
    {
        Assert.Equal("75%", Sample("font-stretch", "50%", "100%", 500));
    }

    [Fact]
    public void CaretAndAccentColorsInterpolateAsColors()
    {
        Assert.Equal("rgb(128, 0, 128)", Sample("caret-color", "rgb(255 0 0)", "rgb(0 0 255)", 500));
        Assert.Equal("rgb(128, 0, 128)", Sample("accent-color", "rgb(255 0 0)", "rgb(0 0 255)", 500));
    }

    [Fact]
    public void AspectRatiosInterpolateGeometrically()
    {
        InteractivePage p = Page("<div id=t></div>", "@keyframes k{from{aspect-ratio:1}to{aspect-ratio:4}}#t{width:100px;animation:k 1s linear both}");
        p.Advance(500);
        ComputedValues v = Values(p, "t");
        Assert.Equal(2.0, v.AspectRatioWidth / v.AspectRatioHeight, 6);
    }

    [Fact]
    public void GridTrackListsOfTheSameShapeInterpolate()
    {
        string v = Sample("grid-template-columns", "50px 50px", "100px 20px", 500, "#t{display:grid}");
        Assert.Equal("75px 35px", v);
    }

    [Fact]
    public void BackgroundSizeAndPositionInterpolatePerLayer()
    {
        Assert.Equal("20px 10px", Sample("background-size", "10px 10px", "30px 10px", 500));
        InteractivePage p = Page("<div id=t></div>", "@keyframes k{from{background-position-x:0px}to{background-position-x:40px}}#t{width:100px;animation:k 1s linear both}");
        p.Advance(500);
        Assert.Equal("20px", Read(p, "t", "background-position-x"));
    }

    [Fact]
    public void BorderWidthsAnimateAgainstTheElementsBorderStyleAndSnapToDevicePixels()
    {
        // The keyframe has no border-style of its own; the width resolves against the element's (CSS Backgrounds 3 §4.1) and rounds down to
        // a whole device pixel (CSS Backgrounds 4, line width snapping).
        string css = "@keyframes k{from{border-top-width:0px}to{border-top-width:3px}}#t{width:100px;height:20px;border:0 solid #000;animation:k 1s linear both}";
        InteractivePage p = Page("<div id=t></div>", css);
        p.Advance(500);
        Assert.Equal("1px", Read(p, "t", "border-top-width"));
        p.Advance(1000);
        Assert.Equal("3px", Read(p, "t", "border-top-width"));

        InteractivePage none = Page("<div id=t></div>", "@keyframes k{from{border-top-width:0px}to{border-top-width:3px}}#t{width:100px;height:20px;border:0 none #000;animation:k 1s linear both}");
        none.Advance(500);
        Assert.Equal("0px", Read(none, "t", "border-top-width"));
    }

    [Fact]
    public void ATransitionedBorderWidthEndsOnTheCascadedWidth()
    {
        InteractivePage p = Page("<div id=t></div>", "#t{width:100px;height:20px;border:0 solid #000;transition:border-top-width 1s linear}#t.go{border-top-width:3px}");
        p.Advance(0);
        p.SetAttribute(Ix.Id(p, "t"), "class", "go");
        p.Flush();
        p.Advance(500);
        Assert.Equal("1px", Read(p, "t", "border-top-width"));
        p.Advance(1000);
        Assert.Equal("3px", Read(p, "t", "border-top-width"));
    }

    [Fact]
    public void ShorthandsInKeyframesAnimateTheirLonghands()
    {
        Assert.Equal("5px", Read(RadiusAt(250), "t", "border-top-left-radius"));
        Assert.Equal("20px", Read(RadiusAt(1000), "t", "border-top-left-radius"));
    }

    private static InteractivePage RadiusAt(double ms)
    {
        InteractivePage p = Page("<div id=t></div>", "@keyframes k{from{border-radius:0}to{border-radius:20px}}#t{width:100px;height:20px;animation:k 1s linear both}");
        p.Advance(ms);
        return p;
    }

    [Fact]
    public void LhInAKeyframeUsesTheElementsLineHeight()
    {
        Assert.Equal("40px", Sample("left", "10px", "2lh", 1000, "#t{line-height:20px}"));
    }
}
