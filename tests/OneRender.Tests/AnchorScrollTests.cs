using System.Text;
using OneRender.Image;
using OneRender.Interaction;
using OneRender.Layout;
using RecursiveAI.OneHtml;
using Xunit;

namespace OneRender.Tests;

/// <summary>
/// Boxes anchored to something that scrolls or sticks: the next flush after a scroll places them by where the anchor now shows
/// (CSS Anchor Positioning 1 §3.5 and §6), and equals a page that was scrolled that way from the start.
/// </summary>
public class AnchorScrollTests
{
    private const string Markup =
        "<!DOCTYPE html><html><head><style>body{margin:0}#cb{position:relative;width:400px;height:400px}#s{overflow:hidden;width:400px;height:400px}" +
        "#a{anchor-name:--a;margin:200px 0 0 100px;width:150px;height:50px}#tall{height:1000px}" +
        "#flip{position:absolute;position-anchor:--a;position-area:top left;position-try-fallbacks:flip-block;width:100%;height:100%;min-height:60px}" +
        "#tip{position:absolute;position-anchor:--a;left:anchor(left);top:anchor(bottom);width:10px;height:10px}" +
        "#st{overflow:hidden;width:100px;height:100px}#k{anchor-name:--k;position:sticky;top:0;height:20px}" +
        "#onk{position:absolute;position-anchor:--k;left:anchor(left);top:anchor(bottom);width:10px;height:10px}</style></head><body>" +
        "<div id=cb><div id=s><div id=a></div><div id=tall></div><div id=flip></div><div id=tip></div></div></div>" +
        "<div id=st><div style='height:50px'></div><div id=k></div><div style='height:300px'></div></div><div id=onk></div></body></html>";

    private static InteractivePage Page() =>
        InteractivePage.Create(Markup, new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 800, ViewportHeight = 700 });

    private static Rect Box(InteractivePage p, string id) => p.Layout.GetBoundingClientRect(Ix.Id(p, id));

    [Fact]
    public void AFallbackIsChosenAgainWhenScrollingLeavesNoRoom()
    {
        InteractivePage p = Page();
        Assert.Equal(new Rect(0, 0, 100, 200), Box(p, "flip"));
        Assert.True(p.ScrollElementTo(Ix.Id(p, "s"), 0, 150));
        Assert.Equal(new Rect(0, 100, 100, 300), Box(p, "flip"));
        Assert.Equal(new Rect(100, 100, 10, 10), Box(p, "tip"));
        Assert.True(p.ScrollElementTo(Ix.Id(p, "s"), 0, 0));
        Assert.Equal(new Rect(0, 0, 100, 200), Box(p, "flip"));
        Assert.Equal(new Rect(100, 250, 10, 10), Box(p, "tip"));
    }

    [Fact]
    public void ABoxFollowsAStickyAnchorToWhereItSticks()
    {
        InteractivePage p = Page();
        Assert.Equal(new Rect(0, 470, 10, 10), Box(p, "onk"));
        Assert.True(p.ScrollElementTo(Ix.Id(p, "st"), 0, 200));
        Assert.Equal(new Rect(0, 420, 10, 10), Box(p, "onk"));
    }
}
