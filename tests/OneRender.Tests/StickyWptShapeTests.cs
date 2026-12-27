using OneRender.Image;
using OneRender.Interaction;
using OneRender.Layout;
using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Mutation;
using Xunit;

namespace OneRender.Tests;

/// <summary>CSS Position 3 section 3.4: sticky offsets under overconstraint, margins and nesting, in the structure the platform tests use.</summary>
public class StickyWptShapeTests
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

    private static InteractivePage Open(string body, out MutableDocument doc)
    {
        doc = MutableDocument.Parse("<!DOCTYPE html><html><head><style>body{margin:8px}</style></head><body>" + body + "</body></html>");
        return InteractivePage.Create(doc, new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 400, ViewportHeight = 800, Scrollbars = ScrollbarMode.Hidden });
    }

    // scroller 100x200 > contents 500 > prepadding 100, container 300 > filler 100, sticky 100 (top: 50), with an optional inner sticky.
    private static string Top(string stickyStyle, string inner) =>
        "<div id=scroller style='position:relative;width:100px;height:200px;overflow:hidden'><div style='height:500px;width:100%'><div style='height:100px;width:100%'></div>"
        + "<div id=container style='height:300px;width:100%'><div id=filler style='height:100px;width:100%'></div>"
        + "<div id=sticky style='top:50px;position:sticky;height:100px;width:100%;" + stickyStyle + "'>" + inner + "</div></div></div></div>";

    [Theory]
    [InlineData(0, 20)]
    [InlineData(160, 180)]
    [InlineData(220, 240)]
    [InlineData(500, 400)]
    public void ATallStickyBoxWithTopAndBottomFollowsTheTopFirst(int scroll, int expected)
    {
        InteractivePage page = Open("<div id=s style='height:100px;overflow:auto;position:relative'><div style='height:200px'></div>"
            + "<div id=e style='position:sticky;top:20px;bottom:0;height:200px'></div><div style='height:200px'></div></div>", out MutableDocument doc);
        page.ScrollTo(Find(doc.Root, "s"), new ScrollToOptions { Top = scroll });
        Assert.Equal(expected, page.Layout.OffsetTop(Find(doc.Root, "e")));
    }

    [Theory]
    [InlineData(100, 215)]
    [InlineData(200, 250)]
    [InlineData(300, 285)]
    public void StickyMarginsAreObeyedUntilStuckAndKeepTheBoxInItsContainer(int scroll, int expected)
    {
        // Before sticking the box sits 15px under the filler; stuck it sits at scrollTop + 50; it stops 15px short of the container's end.
        InteractivePage page = Open(Top("margin:15px", string.Empty), out MutableDocument doc);
        page.ScrollTo(Find(doc.Root, "scroller"), new ScrollToOptions { Top = scroll });
        Assert.Equal(expected, page.Layout.OffsetTop(Find(doc.Root, "sticky")));
    }

    [Theory]
    [InlineData(100, 0)]
    [InlineData(145, 5)]
    [InlineData(200, 10)]
    [InlineData(300, 50)]
    public void ANestedStickyStaysInsideItsStickyParent(int scroll, int innerTop)
    {
        InteractivePage page = Open(Top(string.Empty, "<div id=inner style='position:sticky;top:60px;height:50px;width:100%'></div>"), out MutableDocument doc);
        page.ScrollTo(Find(doc.Root, "scroller"), new ScrollToOptions { Top = scroll });
        Assert.Equal(innerTop, page.Layout.OffsetTop(Find(doc.Root, "inner")));
    }
    [Fact]
    public void AStickyBoxDoesNotMoveItsSiblings()
    {
        InteractivePage page = Open("<div style='position:relative;height:200px;width:100px;overflow:scroll'><div id=b style='height:50px;width:50px'></div>"
            + "<div id=s style='position:sticky;top:150px;height:50px;width:50px'></div><div id=a style='height:50px;width:50px'></div><div style='height:500px'></div></div>", out MutableDocument doc);
        Assert.Equal(150, page.Layout.OffsetTop(Find(doc.Root, "s")));
        Assert.Equal(0, page.Layout.OffsetTop(Find(doc.Root, "b")));
        Assert.Equal(100, page.Layout.OffsetTop(Find(doc.Root, "a")));
    }

    [Fact]
    public void AStickyOffsetStaysInsideTheScrollingBoxAndAddsNoOverflow()
    {
        InteractivePage page = Open("<div id=c style='overflow-y:scroll;width:100px;height:100px'><div id=s style='position:sticky;top:200px;height:50px;width:50px'></div></div>", out MutableDocument doc);
        Assert.Equal(50, page.Layout.OffsetTop(Find(doc.Root, "s")) - page.Layout.OffsetTop(Find(doc.Root, "c")));
        Assert.Equal(100, page.Layout.ScrollHeight(Find(doc.Root, "c")));
    }

    [Theory]
    [InlineData("translateY(-100%)", 100, 0)]
    [InlineData("translateY(50%)", 200, 100)]
    public void ATranslationMovesAStuckBoxAfterItSticks(string transform, int scroll, int expected)
    {
        InteractivePage page = Open(Top("transform:" + transform, string.Empty), out MutableDocument doc);
        MutableNode scroller = Find(doc.Root, "scroller");
        page.ScrollTo(scroller, new ScrollToOptions { Top = scroll });
        Assert.Equal(expected, page.Layout.GetBoundingClientRect(Find(doc.Root, "sticky")).Y - page.Layout.GetBoundingClientRect(scroller).Y);
    }

    [Fact]
    public void AStickyBoxSticksBeforeItsContainerIsTranslated()
    {
        InteractivePage page = Open(Top(string.Empty, string.Empty).Replace("id=container style='", "id=container style='transform:translateY(100px);", StringComparison.Ordinal), out MutableDocument doc);
        MutableNode scroller = Find(doc.Root, "scroller");
        page.ScrollTo(scroller, new ScrollToOptions { Top = 200 });
        Assert.Equal(150, page.Layout.GetBoundingClientRect(Find(doc.Root, "sticky")).Y - page.Layout.GetBoundingClientRect(scroller).Y);
    }

    [Theory]
    [InlineData(0, 0)]
    [InlineData(180, 80)]
    [InlineData(220, 120)]
    [InlineData(500, 400)]
    public void AHorizontalStickyBoxWithLeftAndRightInAnRtlContainerFollowsTheContainersStartEdge(int scroll, int expected)
    {
        InteractivePage page = Open("<div id=s style='width:100px;overflow:auto;position:relative'><div style='display:flex;position:relative;width:600px;direction:rtl'>"
            + "<div style='width:200px;height:100px;flex:none'></div><div id=e style='position:sticky;left:0;right:0;width:200px;height:100px;flex:none;direction:ltr'></div>"
            + "<div style='width:200px;height:100px;flex:none'></div></div></div>", out MutableDocument doc);
        page.ScrollTo(Find(doc.Root, "s"), new ScrollToOptions { Left = scroll });
        Assert.Equal(expected, page.Layout.OffsetLeft(Find(doc.Root, "e")));
    }

    // The row and cell in a sticky header are held to the table, which the header's own shift does not move.
    [Fact]
    public void AStickyRowAndCellInAStickyHeaderStayInsideTheTable()
    {
        InteractivePage page = Open("<style>table{border-collapse:collapse}td,th{height:50px;width:50px;padding:0}.s{position:sticky;top:25px}</style>"
            + "<div id=scroller style='width:100px;height:200px;overflow:hidden'><div style='height:700px'><div style='height:100px'></div>"
            + "<table><thead class=s><tr class=s><th id=cell class=s></th></tr></thead><tbody><tr><td></td></tr><tr><td></td></tr><tr><td></td></tr></tbody></table></div></div>",
            out MutableDocument doc);
        MutableNode scroller = Find(doc.Root, "scroller");
        page.ScrollTo(scroller, new ScrollToOptions { Top = 250 });
        Assert.Equal(page.Layout.GetBoundingClientRect(scroller).Y, page.Layout.GetBoundingClientRect(Find(doc.Root, "cell")).Y);
    }

    [Fact]
    public void FocusingAStuckStickyBoxScrollsBackToWhereLayoutPutIt()
    {
        InteractivePage page = Open("<div style='height:2000px'><input id=i style='position:sticky;top:10px'></div>", out MutableDocument doc);
        page.ScrollViewport(new ScrollToOptions { Top = 100 });
        page.Focus(Find(doc.Root, "i"));
        Assert.Equal(0, page.Scroll.ViewportY);
    }
}
