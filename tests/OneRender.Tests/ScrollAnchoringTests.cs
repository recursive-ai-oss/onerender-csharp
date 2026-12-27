using OneRender.Image;
using OneRender.Interaction;
using OneRender.Layout;
using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Mutation;
using Xunit;

namespace OneRender.Tests;

/// <summary>CSS Scroll Anchoring 1: edits above the content a scroller shows move the scroller so the content stays put.</summary>
public class ScrollAnchoringTests
{
    private const string Head = "<!DOCTYPE html><html><head><style>html,body{margin:0}div{box-sizing:border-box}.f{height:100px}</style></head><body>";

    private static MutableNode Find(MutableNode n, string id)
    {
        if (n.Kind == NodeKind.Element && n.GetAttribute("id") == id)
        {
            return n;
        }

        for (MutableNode c = n.FirstChild; !c.IsNull; c = c.NextSibling)
        {
            MutableNode r = Find(c, id);
            if (!r.IsNull)
            {
                return r;
            }
        }

        return default;
    }

    private static InteractivePage Open(string body, out MutableDocument doc)
    {
        doc = MutableDocument.Parse(Head + body + "</body></html>");
        return InteractivePage.Create(doc, new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 300, ViewportHeight = 200, Scrollbars = ScrollbarMode.Hidden });
    }

    private const string Page = "<div id=changer class=f></div><div id=a class=f></div><div id=b class=f></div><div id=c class=f></div><div id=d class=f></div><div id=e class=f></div>";

    private static double ViewportTop(InteractivePage page, MutableDocument doc) => page.Layout.ScrollTop(Find(doc.Root, "changer").Parent.Parent);

    [Fact]
    public void TheViewportFollowsContentThatMovedDown()
    {
        InteractivePage page = Open(Page, out MutableDocument doc);
        page.ScrollViewportTo(0, 150);
        Assert.Equal(150, ViewportTop(page, doc));
        Find(doc.Root, "changer").SetAttribute("style", "height:200px");
        page.Flush();
        Assert.Equal(250, ViewportTop(page, doc));
    }

    [Fact]
    public void ContentBelowTheAnchorDoesNotMoveTheViewport()
    {
        InteractivePage page = Open(Page, out MutableDocument doc);
        page.ScrollViewportTo(0, 150);
        Find(doc.Root, "e").SetAttribute("style", "height:300px");
        page.Flush();
        Assert.Equal(150, ViewportTop(page, doc));
    }

    [Fact]
    public void OverflowAnchorNoneOnTheRootTurnsAnchoringOff()
    {
        InteractivePage page = Open(Page, out MutableDocument doc);
        MutableNode html = Find(doc.Root, "changer").Parent.Parent;
        html.SetAttribute("style", "overflow-anchor:none");
        page.Flush();
        page.ScrollViewportTo(0, 150);
        Find(doc.Root, "changer").SetAttribute("style", "height:200px");
        page.Flush();
        Assert.Equal(150, ViewportTop(page, doc));
    }

    [Fact]
    public void AnExcludedAnchorIsSkipped()
    {
        InteractivePage page = Open(Page, out MutableDocument doc);
        // The partially visible box a is excluded, so the next one (b) anchors; growing the changer still moves the view by the same amount.
        Find(doc.Root, "a").SetAttribute("style", "overflow-anchor:none");
        page.Flush();
        page.ScrollViewportTo(0, 150);
        Find(doc.Root, "changer").SetAttribute("style", "height:200px");
        page.Flush();
        Assert.Equal(250, ViewportTop(page, doc));
    }

    [Fact]
    public void AViewportAtItsOriginIsNotAnchored()
    {
        InteractivePage page = Open(Page, out MutableDocument doc);
        Find(doc.Root, "changer").SetAttribute("style", "height:200px");
        page.Flush();
        Assert.Equal(0, ViewportTop(page, doc));
    }

    [Fact]
    public void AScrollContainerFollowsItsAnchorToo()
    {
        InteractivePage page = Open("<div id=s style='height:100px;overflow:auto'><div id=changer class=f></div><div id=a class=f></div><div id=b class=f></div><div id=c class=f></div></div>", out MutableDocument doc);
        MutableNode s = Find(doc.Root, "s");
        page.ScrollElementTo(page.NodeOf(s), 0, 150);
        Assert.Equal(150, page.Layout.ScrollTop(s));
        Find(doc.Root, "changer").SetAttribute("style", "height:160px");
        page.Flush();
        Assert.Equal(210, page.Layout.ScrollTop(s));
    }

    [Fact]
    public void ChangingTheHeightOfTheAnchorItselfSuppressesTheAdjustment()
    {
        InteractivePage page = Open(Page, out MutableDocument doc);
        page.ScrollViewportTo(0, 150);
        // §2.2.2: a margin change on the path from the anchor to the scroller suppresses the adjustment.
        Find(doc.Root, "a").SetAttribute("style", "margin-top:20px");
        page.Flush();
        Assert.Equal(150, ViewportTop(page, doc));
    }

    private const string SnapPage = "<style>html{scroll-snap-type:y mandatory}.f{scroll-snap-align:start}#b{scroll-snap-stop:always}</style>"
        + "<div id=a class=f></div><div id=b class=f></div><div id=c class=f></div><div id=d class=f></div><div id=e class=f></div><div class=f></div>";

    // CSS Scroll Snap 1 section 6.2: a scroll that would pass a snap position with scroll-snap-stop: always ends there.
    [Fact]
    public void ScrollSnapStopAlwaysEndsAScrollThatWouldPassIt()
    {
        InteractivePage page = Open(SnapPage, out MutableDocument doc);
        // A relative scroll has an intended direction; an absolute one only an end position, which goes to the nearest snap position (§6.2).
        page.ScrollViewportBy(new ScrollToOptions { Top = 250 });
        Assert.Equal(100, page.Layout.ScrollTop(Find(doc.Root, "a").Parent.Parent));
        page.ScrollViewportBy(new ScrollToOptions { Top = 300 });
        Assert.Equal(400, page.Layout.ScrollTop(Find(doc.Root, "a").Parent.Parent));
        page.ScrollViewportBy(new ScrollToOptions { Top = -400 });
        Assert.Equal(100, page.Layout.ScrollTop(Find(doc.Root, "a").Parent.Parent)); // upward, the same stop is passed on the way
        page.ScrollViewportBy(new ScrollToOptions { Top = -100 });
        Assert.Equal(0, page.Layout.ScrollTop(Find(doc.Root, "a").Parent.Parent));
    }

    [Fact]
    public void ATextAnchorIsFollowedWhenTextBeforeItWraps()
    {
        InteractivePage page = Open("<div id=changer style='font-size:20px;line-height:100px;width:100px;height:4000px'>aaaa <b>bbbb</b> cccc</div>", out MutableDocument doc);
        page.ScrollViewportTo(0, 150);
        MutableNode first = Find(doc.Root, "changer").FirstChild;
        first.NodeValue = "aaaaaaa aaaaaaa ";
        page.Flush();
        Assert.Equal(250, ViewportTop(page, doc));
    }

    [Fact]
    public void AbsolutelyPositionedContentAnchorsTheViewport()
    {
        InteractivePage page = Open("<div style='position:absolute;top:0;width:100px'>" + Page + "</div>", out MutableDocument doc);
        page.ScrollViewportTo(0, 150);
        Find(doc.Root, "changer").SetAttribute("style", "height:200px");
        page.Flush();
        Assert.Equal(250, page.Layout.ScrollTop(Find(doc.Root, "changer").Parent.Parent.Parent));
    }

    [Fact]
    public void ABoxThatLeavesTheFlowSuppressesTheAdjustment()
    {
        InteractivePage page = Open(Page, out MutableDocument doc);
        page.ScrollViewportTo(0, 150);
        Find(doc.Root, "changer").SetAttribute("style", "height:200px");
        Find(doc.Root, "e").SetAttribute("style", "position:absolute");
        page.Flush();
        Assert.Equal(150, ViewportTop(page, doc));
    }

    [Fact]
    public void ABoxThatLeavesTheFlowSuppressesOnlyTheScrollersThatHoldIt()
    {
        const string Rows = "<div class=c style='height:100px'></div><div class=e style='height:100px'></div><div style='height:400px'></div>";
        InteractivePage page = Open("<div id=s style='height:100px;overflow:auto'>" + Rows + "</div><div id=t style='height:100px;overflow:auto'>" + Rows + "</div>", out MutableDocument doc);
        MutableNode s = Find(doc.Root, "s"), t = Find(doc.Root, "t");
        page.ScrollTo(s, new ScrollToOptions { Top = 150 });
        page.ScrollTo(t, new ScrollToOptions { Top = 150 });
        s.FirstChild.SetAttribute("style", "height:200px");
        t.FirstChild.SetAttribute("style", "height:200px");
        t.FirstChild.NextSibling.NextSibling.SetAttribute("style", "position:absolute");
        page.Flush();
        Assert.Equal(250, page.Layout.ScrollTop(s));
        Assert.Equal(150, page.Layout.ScrollTop(t));
    }

    [Fact]
    public void OverflowAnchorNoneSetWithTheChangeIsHonoured()
    {
        InteractivePage page = Open(Page, out MutableDocument doc);
        page.ScrollViewportTo(0, 150);
        Find(doc.Root, "a").SetAttribute("style", "overflow-anchor:none");
        Find(doc.Root, "changer").SetAttribute("style", "height:200px");
        page.Flush();
        Assert.Equal(150, ViewportTop(page, doc));
    }

    [Fact]
    public void ATextAreaIsItsOwnAnchor()
    {
        InteractivePage page = Open("<div id=changer class=f></div><textarea style='display:block;height:600px;padding:0;border:0'>a\nb\nc\nd\ne\nf</textarea>", out MutableDocument doc);
        page.ScrollViewportTo(0, 150);
        Find(doc.Root, "changer").SetAttribute("style", "height:200px");
        page.Flush();
        Assert.Equal(250, ViewportTop(page, doc));
    }

    [Fact]
    public void AnEditDoesNotEndASmoothScroll()
    {
        InteractivePage page = Open(Page, out MutableDocument doc);
        page.ScrollViewportTo(0, 150);
        page.ScrollViewport(new ScrollToOptions { Top = 300, Behavior = ScrollBehavior.Smooth });
        Find(doc.Root, "changer").SetAttribute("style", "height:200px");
        page.Flush();
        page.Advance(0);
        page.Advance(1000);
        Assert.Equal(300, ViewportTop(page, doc));
    }
}
