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

    private static PageAnimation Fade(InteractivePage p, string id, double from = 0, double to = 1)
    {
        PageAnimation a = p.Animate(Ix.Id(p, id),
            [new AnimationKeyframe().Set("opacity", from.ToString(System.Globalization.CultureInfo.InvariantCulture)), new AnimationKeyframe().Set("opacity", to.ToString(System.Globalization.CultureInfo.InvariantCulture))],
            new AnimationTiming { Duration = 1000, Fill = AnimationFill.Both });
        p.Advance(10);
        a.Pause();
        p.Advance(20);
        return a;
    }

    [Fact]
    public void ChangingTheTargetMovesTheEffectToTheNewElement()
    {
        InteractivePage p = Page("div{width:10px;height:10px;opacity:1}", "<div id=a></div><div id=b></div>");
        PageAnimation a = Fade(p, "a");
        a.CurrentTime = 250;
        Assert.Equal("0.25", Opacity(p, "a"));
        Assert.Equal("1", Opacity(p, "b"));
        a.Target = Ix.Id(p, "b");
        Assert.Equal("1", Opacity(p, "a"));
        Assert.Equal("0.25", Opacity(p, "b"));
        Assert.Equal(Ix.Id(p, "b"), a.Target);
        Assert.Single(p.GetAnimations(Ix.Id(p, "b")));
        a.Target = default;
        Assert.Equal("1", Opacity(p, "b"));
        Assert.True(a.Target.IsNull);
        a.Target = Ix.Id(p, "a");
        Assert.Equal("0.25", Opacity(p, "a"));
    }

    [Fact]
    public void ChangingTheTimelineKeepsTheStartTimeOnTheNewTimeline()
    {
        InteractivePage p = Page("div{width:10px;height:10px;opacity:1}", "<div id=a></div>");
        PageAnimation a = p.Animate(Ix.Id(p, "a"),
            [new AnimationKeyframe().Set("opacity", "0"), new AnimationKeyframe().Set("opacity", "1")],
            new AnimationTiming { Duration = 1000, Fill = AnimationFill.Both });
        p.Advance(100);
        p.Advance(600);
        Assert.Equal("0.5", Opacity(p, "a"));
        // The start time (100) stays; the new timeline reads 400 at the host time 600, so 300 ms of the animation are behind it (§4.4.3).
        PageTimeline late = p.CreateTimeline(200);
        a.Timeline = late;
        Assert.Same(late, a.Timeline);
        Assert.Equal(100, a.StartTime);
        Assert.Equal(300, a.CurrentTime, 6);
        Assert.Equal("0.3", Opacity(p, "a"));
        Assert.Throws<ArgumentNullException>(() => a.Timeline = null!);
    }

    [Fact]
    public void CommitStylesGivesTheValueOfTheStackUpToThisAnimation()
    {
        InteractivePage p = Page("div{width:10px;height:10px;opacity:1}", "<div id=a></div>");
        PageAnimation low = Fade(p, "a", 0, 1);
        low.CurrentTime = 250;
        PageAnimation high = Fade(p, "a", 1, 0);
        high.CurrentTime = 250;
        Assert.Equal("0.75", Opacity(p, "a"));
        // The higher animation covers the lower one on the element, but each commits the stack up to itself.
        Assert.Equal([new KeyValuePair<string, string>("opacity", "0.25")], low.ComputeCommitStyles());
        Assert.Equal([new KeyValuePair<string, string>("opacity", "0.75")], high.ComputeCommitStyles());
        Assert.Equal("0.75", Opacity(p, "a"));
        high.Cancel();
        low.Cancel();
        Assert.Empty(low.ComputeCommitStyles());
    }

    [Fact]
    public void CommitStylesRefusesATargetThatIsNotRendered()
    {
        InteractivePage p = Page("#a{display:none;opacity:1}", "<div id=a></div>");
        PageAnimation a = p.Animate(Ix.Id(p, "a"), [new AnimationKeyframe().Set("opacity", "0"), new AnimationKeyframe().Set("opacity", "1")], new AnimationTiming { Duration = 1000 });
        Assert.Throws<AnimationStateException>(() => a.ComputeCommitStyles());
    }

    private const string Generated = "@keyframes f{from{opacity:0}to{opacity:1}} #a{width:50px;height:50px} #a::before{content:'x';display:block;opacity:1;animation:f 1s linear both} #a::after{content:'y';opacity:1}";

    private static string Pseudo(InteractivePage p, string id, PseudoElementTarget which) => p.GetResolvedValue(Ix.Id(p, id), "opacity", which)!;

    [Fact]
    public void ACssAnimationOnAGeneratedBoxRunsAndOnlyThatBox()
    {
        InteractivePage p = Page(Generated, "<div id=a></div>");
        p.Advance(0);
        p.Advance(250);
        Assert.Equal("0.25", Pseudo(p, "a", PseudoElementTarget.Before));
        Assert.Equal("1", Pseudo(p, "a", PseudoElementTarget.After));
        Assert.Equal("1", Opacity(p, "a"));
        Assert.Equal("0.25", p.GetAnimatedValue(Ix.Id(p, "a"), "opacity", PseudoElementTarget.Before));
        Assert.Null(p.GetAnimatedValue(Ix.Id(p, "a"), "opacity"));
        // Listed under the element's subtree, not under the element alone.
        Assert.Empty(p.GetAnimations(Ix.Id(p, "a")));
        PageAnimation anim = Assert.Single(p.GetAnimations(Ix.Id(p, "a"), subtree: true));
        Assert.Equal(PseudoElementTarget.Before, anim.PseudoElement);
        Assert.Equal(Ix.Id(p, "a"), anim.Target);
    }

    [Fact]
    public void AScriptAnimationCanTargetAGeneratedBox()
    {
        InteractivePage p = Page(Generated.Replace("animation:f 1s linear both", string.Empty, StringComparison.Ordinal), "<div id=a></div>");
        PageAnimation a = p.Animate(Ix.Id(p, "a"), PseudoElementTarget.After,
            [new AnimationKeyframe().Set("opacity", "0"), new AnimationKeyframe().Set("opacity", "1")],
            new AnimationTiming { Duration = 1000, Fill = AnimationFill.Both });
        p.Advance(10);
        a.Pause();
        p.Advance(20);
        a.CurrentTime = 500;
        Assert.Equal("0.5", Pseudo(p, "a", PseudoElementTarget.After));
        Assert.Equal("1", Pseudo(p, "a", PseudoElementTarget.Before));
        Assert.Equal(PseudoElementTarget.After, a.PseudoElement);
        Assert.Equal([new KeyValuePair<string, string>("opacity", "0.5")], a.ComputeCommitStyles());
        a.SetTarget(Ix.Id(p, "a"), PseudoElementTarget.Before);
        Assert.Equal("1", Pseudo(p, "a", PseudoElementTarget.After));
        Assert.Equal("0.5", Pseudo(p, "a", PseudoElementTarget.Before));
    }

    [Fact]
    public void EventsOfAGeneratedBoxNameTheBox()
    {
        InteractivePage p = Page(Generated, "<div id=a></div>");
        var seen = new List<string>();
        p.Events.AddEventListener(EventTarget.Of(Ix.Id(p, "a")), "animationend", e => seen.Add(((AnimationEvent)e).AnimationName + "|" + ((AnimationEvent)e).PseudoElement + "|" + e.Target));
        p.Advance(0);
        p.Advance(1500);
        Assert.Single(seen);
        Assert.StartsWith("f|::before|", seen[0], StringComparison.Ordinal);
    }
}
