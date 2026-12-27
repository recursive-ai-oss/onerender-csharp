using OneRender.Image;
using OneRender.Interaction;
using OneRender.Layout;
using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Mutation;
using Xunit;

namespace OneRender.Tests;

/// <summary>CSS Scroll Snap 1 section 5.2.1: a position that leaves its snap area entirely outside the snapport is not a snap position.</summary>
public class ScrollSnapVisibleAreaTests
{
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

    private static string Page(string type) =>
        "<!DOCTYPE html><html><head><style>html,body{margin:0}div{position:absolute;margin:0}#scroller{height:600px;width:600px;overflow:scroll;scroll-snap-type:" + type + " mandatory}"
        + "#space{width:2000px;height:2000px}.snap{width:200px;height:200px;scroll-snap-align:start}"
        + "#a{left:0;top:0}#b{left:0;top:800px}#c{left:800px;top:0}#m{left:700px;top:800px}</style></head><body><div id=scroller><div id=space></div>"
        + "<div id=a class=snap></div><div id=m class=snap></div><div id=c class=snap></div><div id=b class=snap></div></div></body></html>";

    private static (double, double) ScrollTo(string type, double x, double y, string drop)
    {
        string html = Page(type);
        html = html.Replace("<div id=" + drop + " class=snap></div>", string.Empty, StringComparison.Ordinal);

        MutableDocument doc = MutableDocument.Parse(html);
        InteractivePage page = InteractivePage.Create(doc, new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 800, ViewportHeight = 800, Scrollbars = ScrollbarMode.Hidden });
        MutableNode s = Find(doc.Root, "scroller");
        page.ScrollTo(s, new ScrollToOptions { Left = x, Top = y });
        return (page.Layout.ScrollLeft(s), page.Layout.ScrollTop(s));
    }

    [Fact]
    public void AnAreaOutsideTheSnapportOnTheOtherAxisIsNotASnapPosition()
    {
        // The middle area (700, 800) is nearest on x, but it is not visible at scrollTop 0.
        Assert.Equal((800d, 0d), ScrollTo("x", 500, 0, "b"));
    }

    [Fact]
    public void WhenTheNearestPerAxisPairShowsNoAreaTheNearestAreaWins()
    {
        Assert.Equal((0d, 800d), ScrollTo("both", 500, 600, "m"));
    }

    private const string ResnapPage = "<!DOCTYPE html><html><head><style>html,body{margin:0}div{position:relative;margin:0}#block{height:100px;width:100px}"
        + "#scroller{height:500px;width:500px;overflow:hidden;scroll-snap-type:both mandatory}#target{width:300px;height:300px;left:100px;top:0;scroll-snap-align:start}"
        + ".area{width:2000px;height:2000px}</style></head><body><div id=scroller><div id=block></div><div id=target></div><div class=area></div></div></body></html>";

    // CSS Scroll Snap 1 section 4.1.2: the first layout snaps, and a layout change re-snaps to the same snap area.
    [Fact]
    public void TheFirstLayoutSnapsAndALayoutChangeResnapsToTheSameArea()
    {
        MutableDocument doc = MutableDocument.Parse(ResnapPage);
        InteractivePage page = InteractivePage.Create(doc, new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 800, ViewportHeight = 800, Scrollbars = ScrollbarMode.Hidden });
        MutableNode scroller = Find(doc.Root, "scroller");
        Assert.Equal(100, page.Layout.ScrollTop(scroller));
        Assert.Equal(100, page.Layout.ScrollLeft(scroller));
        Find(doc.Root, "block").SetAttribute("style", "height:200px");
        page.Flush();
        Assert.Equal(200, page.Layout.ScrollTop(scroller));
        Find(doc.Root, "target").SetAttribute("style", "top:300px");
        page.Flush();
        Assert.Equal(500, page.Layout.ScrollTop(scroller));
        Assert.Equal(100, page.Layout.ScrollLeft(scroller));
    }

    // CSS Scroll Snap 1 section 4.1.1: with pair, an area that aligns on one axis only is ignored.
    [Fact]
    public void PairSnapsOnlyToAreasThatAlignOnBothAxes()
    {
        MutableDocument doc = MutableDocument.Parse("<!DOCTYPE html><html><head><style>html,body{margin:0}.scroller{width:200px;height:200px;overflow:scroll;position:relative;scroll-snap-type:pair mandatory;scrollbar-width:none}"
            + ".space{width:1000px;height:1000px;position:absolute}.target{position:absolute;width:100px;height:100px}.valid{left:400px;top:400px;scroll-snap-align:start start}"
            + ".ix{left:200px;top:200px;scroll-snap-align:start none}.iy{left:300px;top:300px;scroll-snap-align:none start}</style></head>"
            + "<body><div id=scroller class=scroller><div class=space></div><div class='target ix'></div><div class='target iy'></div><div class='target valid'></div></div></body></html>");
        InteractivePage page = InteractivePage.Create(doc, new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 800, ViewportHeight = 800, Scrollbars = ScrollbarMode.Hidden });
        MutableNode s = Find(doc.Root, "scroller");
        Assert.Equal(400, page.Layout.ScrollLeft(s));
        Assert.Equal(400, page.Layout.ScrollTop(s));
    }

    private static InteractivePage OpenHtml(string html, out MutableDocument doc)
    {
        doc = MutableDocument.Parse(html);
        return InteractivePage.Create(doc, new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 900, ViewportHeight = 900, Scrollbars = ScrollbarMode.Hidden });
    }

    // CSS Scroll Snap 1 section 5: the snap area of a box cut by columns is the union of its fragments.
    [Theory]
    [InlineData("start", 240)]
    [InlineData("end", 120)]
    [InlineData("center", 180)]
    public void ABoxCutByColumnsIsOneSnapArea(string align, int expected)
    {
        InteractivePage page = OpenHtml("<!DOCTYPE html><html><head><style>body{margin:0}</style></head><body><div id=scroller style='overflow:hidden;scroll-snap-type:x mandatory;columns:3;width:340px;column-gap:20px;column-fill:auto;height:100px'>"
            + "<div style='height:200px'></div><div id=target style='scroll-snap-align:" + align + ";height:120px'></div><div style='height:200px'></div></div></body></html>", out MutableDocument doc);
        Assert.Equal(expected, page.Layout.ScrollLeft(Find(doc.Root, "scroller")));
    }

    // CSS Scroll Snap 1 section 5: a transformed snap area is measured where it is drawn.
    [Theory]
    [InlineData("start", "translateX(300px)", 350)]
    [InlineData("end", "translateX(300px)", 50)]
    [InlineData("start", "translateX(-100px)", 0)]
    public void ATransformedSnapAreaSnapsWhereItIsDrawn(string align, string transform, int expected)
    {
        InteractivePage page = OpenHtml("<!DOCTYPE html><html><head><style>body{margin:0}div{position:absolute}#scroller{overflow:hidden;scroll-snap-type:x mandatory;width:500px;height:500px}.space{width:2000px;height:2000px}"
            + "#target{height:200px;width:200px;left:50px}</style></head><body><div id=scroller><div class=space></div><div id=target style='scroll-snap-align:" + align + ";transform:" + transform + "'></div></div></body></html>", out MutableDocument doc);
        MutableNode s = Find(doc.Root, "scroller");
        page.ScrollTo(s, new ScrollToOptions { Left = 10, Top = 0 });
        Assert.Equal(expected, page.Layout.ScrollLeft(s));
    }

    // CSS Scroll Snap 1 section 5.2.2: while a larger area covers the snapport, the box rests wherever it is scrolled.
    [Fact]
    public void AnAreaLargerThanTheSnapportLetsTheBoxRestWhereItCoversIt()
    {
        InteractivePage page = OpenHtml("<!DOCTYPE html><html><head><style>body{margin:0}div{position:absolute;width:100%}#scroller{left:10px;height:200px;width:100px;overflow-y:scroll;overflow-x:hidden;scroll-snap-type:y mandatory}"
            + ".snap{scroll-snap-align:start}</style></head><body><div id=scroller><div style='height:2000px'></div>"
            + "<div class=snap style='top:0;height:40px'></div><div class=snap style='top:40px;height:40px'></div><div class=snap style='top:80px;height:1000px'></div>"
            + "<div class=snap style='top:1080px;height:40px'></div></div></body></html>", out MutableDocument doc);
        MutableNode s = Find(doc.Root, "scroller");
        page.ScrollBy(s, new ScrollToOptions { Top = 10 });
        Assert.Equal(40, page.Layout.ScrollTop(s));
        page.ScrollBy(s, new ScrollToOptions { Top = 10 });
        Assert.Equal(80, page.Layout.ScrollTop(s));
        page.ScrollBy(s, new ScrollToOptions { Top = 100 });
        Assert.Equal(180, page.Layout.ScrollTop(s));
    }
    // CSS Scroll Snap 1 section 4.1.2: of several areas the container rests on, a layout change keeps the focused one.
    [Theory]
    [InlineData("f1", 200)]
    [InlineData("f2", 300)]
    public void AResnapKeepsTheFocusedAreaAmongSeveralAlignedOnes(string focus, int expected)
    {
        InteractivePage page = OpenHtml("<!DOCTYPE html><html><head><style>body{margin:0}#snapper{width:200px;height:100px;overflow:hidden;scroll-snap-type:block mandatory}"
            + ".c{width:100px;height:100px;float:left}.f{scroll-snap-align:center}</style></head><body><div id=snapper><div class=c tabindex=-1></div><div class=c></div>"
            + "<div id=f1 class='c f' tabindex=-1></div><div id=f2 class='c f' tabindex=-1></div><div class=c></div><div class=c></div></div></body></html>", out MutableDocument doc);
        MutableNode snapper = Find(doc.Root, "snapper");
        Assert.Equal(100, page.Layout.ScrollTop(snapper));
        page.Focus(Find(doc.Root, focus), FocusReason.Script, scrollIntoView: false);
        snapper.SetAttribute("style", "width:100px");
        page.Flush();
        Assert.Equal(expected, page.Layout.ScrollTop(snapper));
    }
    // CSS Scroll Snap 1 section 3.1: an outer box aligns the part of the element an inner scroller shows, with the element's scroll-margin around it.
    [Theory]
    [InlineData("top:0", 0, 960)]
    [InlineData("top:400px", 360, 1000)]
    [InlineData("top:20px", 0, 980)]
    [InlineData("top:-20px", 0, 960)]
    public void AnElementHangingOutOfAnInnerScrollerGetsItsMarginFromTheScrollersEdge(string offset, int inner, int outer)
    {
        InteractivePage page = OpenHtml("<!DOCTYPE html><html><head><style>body{margin:0}.s{overflow:auto;position:relative;height:200px;width:100px;border:1px solid black}.s::after{content:'';display:block;height:2000px}"
            + "#o>#i{position:relative;top:999px;height:150px;width:90px;margin:0 auto;overflow:auto}"
            + "#t{height:40px;width:40px;margin:0 auto;position:relative;scroll-margin-top:40px;" + offset + "}</style></head>"
            + "<body><div id=o class=s><div id=i class=s><div id=t></div></div></div></body></html>", out MutableDocument doc);
        Assert.True(page.ScrollIntoView(Find(doc.Root, "t"), new ScrollIntoViewOptions { Block = ScrollLogicalPosition.Start }));
        Assert.Equal(inner, page.Layout.ScrollTop(Find(doc.Root, "i")));
        Assert.Equal(outer, page.Layout.ScrollTop(Find(doc.Root, "o")));
    }
    // CSS Scroll Snap 1 section 6.2: a 2D relative scroll under pair resolves a conflict by the direction the scroll was going.
    [Fact]
    public void ATwoDimensionalScrollByPrefersTheCandidateAlongItsDirection()
    {
        InteractivePage page = OpenHtml("<!DOCTYPE html><html><head><style>body{margin:0}#scroller{width:300px;height:300px;overflow:scroll;position:relative;scroll-snap-type:pair mandatory;scrollbar-width:none}"
            + ".space{width:2000px;height:2000px;position:absolute}.t{position:absolute;width:100px;height:100px;scroll-snap-align:start start}</style></head>"
            + "<body><div id=scroller><div class=space></div><div class=t style='left:100px;top:100px'></div><div class=t style='left:350px;top:100px'></div>"
            + "<div class=t style='left:100px;top:180px'></div></div></body></html>", out MutableDocument doc);
        MutableNode s = Find(doc.Root, "scroller");
        Assert.Equal(100, page.Layout.ScrollLeft(s));
        Assert.Equal(100, page.Layout.ScrollTop(s));
        page.ScrollBy(s, new ScrollToOptions { Left = 50, Top = 10, Behavior = ScrollBehavior.Instant });
        Assert.Equal(350, page.Layout.ScrollLeft(s));
        Assert.Equal(100, page.Layout.ScrollTop(s));
    }
    // CSS Scroll Snap 1 sections 4.1.2 and 5.2.2: a scroll that ends inside a larger snap area with stop: always is not stopped at its start edge,
    // and a layout change keeps it there.
    [Fact]
    public void AScrollEndingInsideAnOverflowingStopAreaStaysThereAcrossAResnap()
    {
        InteractivePage page = OpenHtml("<!DOCTYPE html><html><head><style>body{margin:0}#s{overflow-y:auto;scroll-snap-type:y mandatory;width:400px;height:500px}"
            + ".c{scroll-snap-align:start;scroll-snap-stop:always;width:100%;height:500px}#l{height:1000px}</style></head><body><div id=s><div class=c></div><div id=l class=c></div></div></body></html>", out MutableDocument doc);
        MutableNode s = Find(doc.Root, "s");
        page.ScrollTo(s, new ScrollToOptions { Top = 600 });
        Assert.Equal(600, page.Layout.ScrollTop(s));
        Find(doc.Root, "l").SetAttribute("style", "width:99%");
        page.Flush();
        Assert.Equal(600, page.Layout.ScrollTop(s));
    }

    // CSS Scroll Snap 1 section 4.1.2: after a scroll that was too far from any area to snap (proximity), a layout change does not pull it in.
    [Fact]
    public void AProximityScrollerThatDidNotSnapIsNotResnapped()
    {
        InteractivePage page = OpenHtml("<!DOCTYPE html><html><head><style>body{margin:0}div{position:absolute;margin:0}#s{height:600px;width:600px;overflow:hidden;scroll-snap-type:y proximity}"
            + ".snap{width:300px;height:300px;scroll-snap-align:start}.area{width:2000px;height:2000px}</style></head><body><div id=s><div class=area></div>"
            + "<div id=a class=snap style='top:0'></div><div class=snap style='top:500px'></div></div></body></html>", out MutableDocument doc);
        MutableNode s = Find(doc.Root, "s");
        page.ScrollTo(s, new ScrollToOptions { Top = 250 });
        Assert.Equal(250, page.Layout.ScrollTop(s));
        Find(doc.Root, "a").SetAttribute("style", "top:10px");
        page.Flush();
        Assert.Equal(250, page.Layout.ScrollTop(s));
    }

    // CSS Scroll Snap 1 section 4.1.2: giving a container a snap type re-snaps it on the axes of the type.
    [Theory]
    [InlineData("y mandatory", 0, 100)]
    [InlineData("x mandatory", 100, 0)]
    public void ChangingTheSnapTypeResnaps(string type, int left, int top)
    {
        InteractivePage page = OpenHtml("<!DOCTYPE html><html><head><style>body{margin:0}div{position:absolute;margin:0}#s{height:500px;width:500px;overflow:hidden;scroll-snap-type:none}"
            + "#y{width:300px;height:300px;top:100px;left:0;scroll-snap-align:start none}#x{width:300px;height:300px;top:0;left:100px;scroll-snap-align:none start}"
            + ".area{width:2000px;height:2000px}</style></head><body><div id=s><div class=area></div><div id=x></div><div id=y></div></div></body></html>", out MutableDocument doc);
        MutableNode s = Find(doc.Root, "s");
        Assert.Equal(0, page.Layout.ScrollTop(s));
        s.SetAttribute("style", "scroll-snap-type:" + type);
        page.Flush();
        Assert.Equal(left, page.Layout.ScrollLeft(s));
        Assert.Equal(top, page.Layout.ScrollTop(s));
    }

    // CSS Scroll Snap 1 section 4.1.2: two re-snaps in a row keep the box on the same snap area.
    [Fact]
    public void TwoConsecutiveResnapsKeepTheSnapPosition()
    {
        string kids = string.Empty;
        for (int i = 0; i < 9; i++)
        {
            kids += "<div class=c style='top:" + (i * 40) + "px'></div>";
        }

        InteractivePage page = OpenHtml("<!DOCTYPE html><html><head><style>body{margin:0}#s{scroll-snap-type:both mandatory;overflow:scroll;width:200px;height:200px;position:relative}"
            + ".c{scroll-snap-align:start;width:100%;height:40px;position:absolute}#sp{width:1000px;height:1000px}</style></head><body><div id=s>" + kids + "<div id=sp></div></div></body></html>", out MutableDocument doc);
        MutableNode s = Find(doc.Root, "s");
        page.ScrollTo(s, new ScrollToOptions { Top = 80 });
        double before = page.Layout.ScrollTop(s);
        Assert.Equal(80, before);
        s.SetAttribute("style", "width:201px");
        page.Flush();
        s.SetAttribute("style", "width:200px");
        page.Flush();
        Assert.Equal(before, page.Layout.ScrollTop(s));
    }
    // CSSOM View section 6: scrollLeft runs negative toward the end of a right-to-left block axis, scrollTop toward the end of a bottom-to-top inline axis.
    [Theory]
    [InlineData("horizontal-tb", "ltr", 150, 300)]
    [InlineData("horizontal-tb", "rtl", -150, 300)]
    [InlineData("vertical-lr", "ltr", 150, 300)]
    [InlineData("vertical-lr", "rtl", 150, -300)]
    [InlineData("vertical-rl", "ltr", -150, 300)]
    [InlineData("vertical-rl", "rtl", -150, -300)]
    public void ScrollPositionsRunNegativeOnAxesThatFlowBackward(string mode, string dir, int left, int top)
    {
        InteractivePage page = OpenHtml("<!DOCTYPE html><html><head><style>body{margin:0}.s{overflow:scroll;width:150px;height:100px;scrollbar-width:none;writing-mode:" + mode + ";direction:" + dir + "}"
            + ".c{width:300px;height:400px}</style></head><body><div id=s class=s><div class=c></div></div></body></html>", out MutableDocument doc);
        MutableNode s = Find(doc.Root, "s");
        page.ScrollTo(s, new ScrollToOptions { Left = left * 4, Top = top * 4 });
        Assert.Equal(left, page.Layout.ScrollLeft(s), 0.5);
        Assert.Equal(top, page.Layout.ScrollTop(s), 0.5);
    }
    // CSS Scroll Snap 1 sections 4.1 and 6: "start" is the right edge in a right-to-left container and the top edge on the inline axis of a vertical one.
    [Theory]
    [InlineData("direction:rtl", "right:150px", "right:700px", -200, 100)]
    [InlineData("writing-mode:vertical-rl;position:relative", "left:150px", "left:500px", 0, 100)]
    public void InitialSnapFollowsTheContainersFlow(string flow, string closeSide, string farSide, int left, int top)
    {
        InteractivePage page = OpenHtml("<!DOCTYPE html><html><head><style>div{position:absolute;margin:0}#scroller{height:500px;width:500px;overflow:hidden;scroll-snap-type:both mandatory;" + flow + "}"
            + "#c{width:200px;height:200px;border:solid green 50px;top:50px;" + closeSide + ";margin:50px;scroll-snap-align:start}#f{width:300px;height:300px;top:100px;" + farSide + ";scroll-snap-align:start}"
            + ".area{width:2000px;height:2000px}</style></head><body><div id=scroller><div class=area></div><div id=c></div><div id=f></div></div></body></html>", out MutableDocument doc);
        MutableNode s = Find(doc.Root, "scroller");
        Assert.Equal(left, page.Layout.ScrollLeft(s));
        Assert.Equal(top, page.Layout.ScrollTop(s));
    }

    [Fact]
    public void ARelativeScrollPastTheLastAreaStaysOnIt()
    {
        MutableDocument doc = MutableDocument.Parse(Page("y"));
        InteractivePage page = InteractivePage.Create(doc, new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 800, ViewportHeight = 800, Scrollbars = ScrollbarMode.Hidden });
        MutableNode s = Find(doc.Root, "scroller");
        page.ScrollTo(s, new ScrollToOptions { Top = 800 });
        page.ScrollBy(s, new ScrollToOptions { Top = 10 });
        Assert.Equal(800d, page.Layout.ScrollTop(s));
    }
}
