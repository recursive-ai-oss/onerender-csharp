using OneRender.Image;
using OneRender.Interaction;
using OneRender.Layout;
using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Mutation;
using Xunit;

namespace OneRender.Tests;

/// <summary>
/// Anchors under transforms and scrolled out of sight: scrolling inside a transformed box moves an anchor by the transformed distance, an
/// animated transform lays the anchored box out again, and position-visibility answers to clipping below the initial containing block.
/// </summary>
public class AnchorTransformTests
{
    private const string Scroller = "#s{overflow:hidden;width:200px;height:100px;transform-origin:top left;transform:scale(2)}" +
        "#a{anchor-name:--a;width:25px;height:50px}#t{position:absolute;position-anchor:--a;left:anchor(right);top:anchor(top);width:10px;height:10px}";

    private static InteractivePage Page(string css, string body) =>
        InteractivePage.Create("<!DOCTYPE html><html><head><style>body{margin:0}" + css + "</style></head><body>" + body + "</body></html>",
            new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 800, ViewportHeight = 600, AnimationTime = 0 });

    private static Rect Box(InteractivePage p, string id) => p.Layout.GetBoundingClientRect(Ix.Id(p, id));

    [Fact]
    public void ScrollingInsideAScaledBoxMovesTheAnchoredBoxByTheScaledDistance()
    {
        InteractivePage p = Page(Scroller, "<div id=s><div style='height:150px'></div><div id=a></div><div style='height:500px'></div></div><div id=t></div>");
        Assert.Equal(new Rect(50, 300, 10, 10), Box(p, "t"));
        Assert.True(p.ScrollElementTo(Ix.Id(p, "s"), 0, 150));
        Assert.Equal(new Rect(50, 0, 10, 10), Box(p, "t"));
    }

    [Fact]
    public void AnAnimatedTransformOnAnAnchorResizesWhatIsAnchoredToIt()
    {
        InteractivePage p = Page("#cb{contain:layout;width:400px;height:400px}#a{anchor-name:--a;width:200px;height:200px;animation:m 100s linear}" +
            "#t{position:absolute;position-anchor:--a;position-area:bottom right;width:100%;height:100%}@keyframes m{from{transform:translateX(0)}to{transform:translateX(200px)}}",
            "<div id=cb><div id=a></div><div id=t></div></div>");
        p.Advance(0);
        Assert.Equal(200, Box(p, "t").Width);
        p.Advance(50_000);
        Assert.Equal(100, Box(p, "t").Width);
    }

    [Fact]
    public void ABoxWhoseAnchorIsScrolledOutOfSightIsHidden()
    {
        InteractivePage p = Page("#s{overflow:hidden;width:300px;height:100px}#a{anchor-name:--a;width:100px;height:100px}" +
            "#t{position:absolute;position-anchor:--a;position-area:bottom right;width:100px;height:100px;background:red}",
            "<div id=s><div id=a></div><div style='height:100px'></div><div id=t></div></div>");
        Assert.Equal(Ix.Id(p, "t"), p.ElementFromPoint(150, 150));
        Assert.True(p.ScrollElementTo(Ix.Id(p, "s"), 0, 100));
        Assert.NotEqual(Ix.Id(p, "t"), p.ElementFromPoint(150, 50));
    }

    [Fact]
    public void AClipThatAnAbsolutelyPositionedAnchorEscapesHidesNothing()
    {
        InteractivePage p = Page("#clip{overflow:hidden;height:4px}#c{position:absolute;top:50px;width:100px;height:100px}#a{anchor-name:--a;height:20px}" +
            "#t{position:absolute;position-anchor:--a;left:anchor(left);top:anchor(bottom);width:50px;height:50px}",
            "<div id=clip><div id=c><div id=a></div></div></div><div id=t></div>");
        Assert.Equal(Ix.Id(p, "t"), p.ElementFromPoint(10, 90));
    }

    [Fact]
    public void ABoxAnchoredToAPositionedBoxDeeperInTheTreeWaitsForIt()
    {
        InteractivePage p = Page("#s{position:relative;width:200px;height:200px;overflow:hidden}#a{anchor-name:--a;height:20px;width:100px}" +
            "#one{position:absolute;position-anchor:--a;left:anchor(left);top:anchor(bottom);width:100px;height:50px;anchor-name:--b}" +
            "#two{position:absolute;position-anchor:--b;left:anchor(left);top:anchor(bottom);width:100px;height:50px}",
            "<div id=two></div><div id=s><div id=one></div><div style='height:100px'></div><div id=a></div><div style='height:300px'></div></div>");
        Assert.Equal(170, Box(p, "two").Y);
        Assert.True(p.ScrollElementTo(Ix.Id(p, "s"), 0, 40));
        Assert.Equal(130, Box(p, "two").Y);
    }

    [Fact]
    public void AnAnchorNameThatMovesOrGoesIsFollowed()
    {
        var md = MutableDocument.Parse("<!DOCTYPE html><style>.cb{position:relative;width:300px;height:300px}.cell{width:100px;height:100px}#a{position:absolute;top:0;left:0}" +
            "#b{position:absolute;top:100px;left:0}.anchor{anchor-name:--anchor}#t{position:absolute;top:0;left:0}.p{position:absolute;top:anchor(--anchor bottom)!important;left:anchor(--anchor right)!important}</style><main></main>");
        InteractivePage p = InteractivePage.Create(md, new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 800, ViewportHeight = 600 });
        md.Root.QuerySelector("main").SetInnerHtml("<div class=cb><div class=cell id=a></div><div class=cell id=b></div><div class=cell id=t></div></div>");
        MutableNode a = md.Root.QuerySelector("#a"), b = md.Root.QuerySelector("#b"), t = md.Root.QuerySelector("#t");
        int Top() => p.Layout.OffsetTop(t);
        t.SetAttribute("class", "cell p");
        Assert.Equal(0, Top());
        a.SetAttribute("class", "cell anchor");
        Assert.Equal(100, Top());
        b.SetAttribute("class", "cell anchor");
        Assert.Equal(200, Top());
        b.SetAttribute("class", "cell");
        Assert.Equal(100, Top());
        a.SetAttribute("class", "cell");
        Assert.Equal(0, Top());

        // Boxes added by the edit, with the name given and the reference made before the next layout.
        md.Root.QuerySelector("main").SetInnerHtml("<div class=cb><div class=cell id=a></div><div class=cell id=b></div><div class=cell id=t></div></div>");
        a = md.Root.QuerySelector("#a");
        t = md.Root.QuerySelector("#t");
        a.SetAttribute("class", "cell anchor");
        t.SetAttribute("class", "cell p");
        Assert.Equal(100, Top());
    }

    [Fact]
    public void FocusingInsideAFixedBoxScrollsTheViewportWhenItsAnchorScrollsWithThePage()
    {
        InteractivePage p = Page("#a{anchor-name:--a;position:absolute;top:100%;left:0;width:100px;height:100px}" +
            "#f{position:fixed;position-anchor:--a;left:anchor(left);top:anchor(top)}",
            "<div id=a></div><div id=f><a href='#' id=l>link</a></div>");
        Assert.True(p.ScrollIntoView(Ix.Id(p, "l")));
        Assert.True(Box(p, "l").Y < 600);
    }

    [Fact]
    public void ABoxKeepsItsLastSuccessfulFallbackWhenNothingFits()
    {
        var md = MutableDocument.Parse("<!DOCTYPE html><style>body{margin:0}#cb{position:relative;width:400px;height:400px}#a{anchor-name:--a;position:relative;top:100px;left:100px;width:100px;height:100px}" +
            "#t{position:absolute;position-anchor:--a;position-try-fallbacks:flip-block;width:100px;height:200px;position-area:top center}</style><div id=cb><div id=a></div><div id=t></div></div>");
        InteractivePage p = InteractivePage.Create(md, new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 800, ViewportHeight = 600 });
        MutableNode a = md.Root.QuerySelector("#a");
        p.Advance(0);
        Assert.Equal(200, Box(p, "t").Y);
        Move(a, 200);
        Assert.Equal(0, Box(p, "t").Y);

        // No frame was shown in between, so the fallback is still the last successful option.
        Move(a, 150);
        p.Advance(16);
        Assert.Equal(200, Box(p, "t").Y);
        Move(a, 200);
        p.Advance(32);
        Assert.Equal(0, Box(p, "t").Y);
        Move(a, 150);
        p.Advance(48);
        Assert.Equal(0, Box(p, "t").Y);
    }

    private static void Move(MutableNode a, int top) => a.SetAttribute("style", "top:" + top + "px");
}
