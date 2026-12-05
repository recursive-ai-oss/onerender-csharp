using OneRender.Image;
using OneRender.Interaction;
using RecursiveAI.OneHtml;
using Xunit;

namespace OneRender.Tests;

/// <summary>
/// Resolved values (CSSOM §9) include the effect of running animations: Web Animations 1 §5.4 and CSS Animations 1 §3 put animated values
/// in the cascade's animation origin, so <c>getComputedStyle()</c> sees them at the page's current animation time.
/// </summary>
public class AnimatedResolvedValueTests
{
    private static InteractivePage Page(string css, string body)
    {
        string html = Ix.Head.Replace("</style>", css + "</style>", StringComparison.Ordinal) + body + "</body></html>";
        return InteractivePage.Create(html, new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 400, ViewportHeight = 300, AnimationTime = 0 });
    }

    private static string Opacity(InteractivePage p, string id) => p.GetResolvedValue(Ix.Id(p, id), "opacity")!;

    [Fact]
    public void ASeekedPausedScriptAnimationShowsItsValue()
    {
        InteractivePage p = Page("#box{width:80px;height:80px;opacity:1}", "<div id=box></div>");
        PageAnimation a = p.Animate(Ix.Id(p, "box"),
            [new AnimationKeyframe().Set("opacity", "0"), new AnimationKeyframe().Set("opacity", "1")],
            new AnimationTiming { Duration = 1000, Fill = AnimationFill.Both });
        p.Advance(10);
        a.Pause();
        p.Advance(20);
        a.CurrentTime = 250;
        Assert.Equal("0.25", Opacity(p, "box"));
        a.CurrentTime = 500;
        Assert.Equal("0.5", Opacity(p, "box"));
        a.Cancel();
        Assert.Equal("1", Opacity(p, "box"));
    }

    [Fact]
    public void ACssAnimationShowsItsValueAtTheHostTime()
    {
        InteractivePage p = Page("@keyframes f{from{opacity:0}to{opacity:1}} #a{width:10px;height:10px;animation:f 1s linear both}", "<div id=a></div>");
        p.Advance(0);
        p.Advance(250);
        Assert.Equal("0.25", Opacity(p, "a"));
        p.Advance(750);
        Assert.Equal("0.75", Opacity(p, "a"));
    }

    [Fact]
    public void ACssTransitionShowsItsValueAtTheHostTime()
    {
        InteractivePage p = Page("#a{width:50px;height:50px;opacity:1;transition:opacity 1s linear}#a:hover{opacity:0}", "<div id=a></div>");
        p.HandlePointer(Ix.Move(10, 10, 100));
        p.Advance(100);
        p.Advance(350);
        Assert.Equal("0.75", Opacity(p, "a"));
    }

    [Fact]
    public void GetAnimatedValueNamesOnlyThePropertiesAnEffectDrives()
    {
        InteractivePage p = Page("#box{width:80px;height:80px;opacity:1;color:red}", "<div id=box><span id=in>x</span></div><div id=other></div>");
        Node box = Ix.Id(p, "box");
        Assert.Null(p.GetAnimatedValue(box, "opacity"));
        PageAnimation a = p.Animate(box,
            [new AnimationKeyframe().Set("opacity", "0").Set("color", "rgb(0, 0, 0)"), new AnimationKeyframe().Set("opacity", "1").Set("color", "rgb(100, 100, 100)")],
            new AnimationTiming { Duration = 1000, Fill = AnimationFill.Both });
        p.Advance(10);
        a.Pause();
        p.Advance(20);
        a.CurrentTime = 250;
        Assert.Equal("0.25", p.GetAnimatedValue(box, "OPACITY"));
        Assert.Null(p.GetAnimatedValue(box, "width"));
        Assert.Null(p.GetAnimatedValue(Ix.Id(p, "other"), "opacity"));
        // color inherits: the text inside follows the animated value; opacity does not.
        Assert.Equal("rgb(25, 25, 25)", p.GetAnimatedValue(Ix.Id(p, "in"), "color"));
        Assert.Null(p.GetAnimatedValue(Ix.Id(p, "in"), "opacity"));
        Assert.Null(p.GetAnimatedValue(box, "--x"));
        a.Cancel();
        Assert.Null(p.GetAnimatedValue(box, "opacity"));
    }

    [Fact]
    public void AnAnimatedTransformResolvesToItsMatrix()
    {
        InteractivePage p = Page("#a{width:10px;height:10px}", "<div id=a></div>");
        PageAnimation a = p.Animate(Ix.Id(p, "a"),
            [new AnimationKeyframe().Set("transform", "translateX(0px)"), new AnimationKeyframe().Set("transform", "translateX(100px)")],
            new AnimationTiming { Duration = 1000, Fill = AnimationFill.Both });
        p.Advance(10);
        a.Pause();
        p.Advance(20);
        a.CurrentTime = 500;
        Assert.Equal("matrix(1, 0, 0, 1, 50, 0)", p.GetResolvedValue(Ix.Id(p, "a"), "transform"));
    }
}
