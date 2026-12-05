using OneRender.Image;
using OneRender.Interaction;
using OneRender.Layout;
using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Mutation;
using Xunit;

namespace OneRender.Tests;

/// <summary>CSS Position 3 section 3.4: a sticky box's offsetTop includes the shift sticky positioning gives it at the current scroll position.</summary>
public class StickyOffsetTests
{
    private const string Html = "<!DOCTYPE html><html><head><style>html,body{margin:0}div{box-sizing:border-box}</style></head><body>"
        + "<div id=scroller style='position:relative;width:100px;height:200px;overflow:hidden'><div style='height:500px'>"
        + "<div style='height:100px'></div><div id=container style='height:300px'><div style='height:100px'></div>"
        + "<div id=sticky style='position:sticky;top:50px;height:100px'></div></div></div></div></body></html>";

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

    [Theory]
    [InlineData(100, 200)]
    [InlineData(200, 250)]
    [InlineData(300, 300)]
    public void OffsetTopFollowsTheStickyShift(double scroll, int expected)
    {
        MutableDocument doc = MutableDocument.Parse(Html);
        InteractivePage page = InteractivePage.Create(doc, new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 300, ViewportHeight = 300, Scrollbars = ScrollbarMode.Hidden });
        page.ScrollTo(Find(doc.Root, "scroller"), new ScrollToOptions { Top = scroll });
        Assert.Equal(expected, page.Layout.OffsetTop(Find(doc.Root, "sticky")));
    }

    [Fact]
    public void BoundingClientRectShowsTheStickyBoxAndFollowsPositionChanges()
    {
        MutableDocument doc = MutableDocument.Parse("<!DOCTYPE html><html><head><style>body{margin:0}.container{overflow:scroll;width:200px;height:200px}.spacer{width:2000px;height:2000px}"
            + ".box{width:100px;height:100px}.sticky{position:sticky;top:50px;left:20px}</style></head><body><div id=scroller class='container'><div id=s class='sticky box'></div><div class=spacer></div></div></body></html>");
        InteractivePage page = InteractivePage.Create(doc, new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 300, ViewportHeight = 300 });
        MutableNode s = Find(doc.Root, "s");
        Assert.Equal(50, page.Layout.GetBoundingClientRect(s).Y);
        page.ScrollTo(Find(doc.Root, "scroller"), new ScrollToOptions { Top = 100 });
        Assert.Equal(50, page.Layout.GetBoundingClientRect(s).Y);
        s.SetAttribute("style", "position:relative");
        Assert.Equal(-50, page.Layout.GetBoundingClientRect(s).Y);
        s.SetAttribute("style", "position:sticky");
        Assert.Equal(50, page.Layout.GetBoundingClientRect(s).Y);
    }

    [Fact]
    public void ScrollIntoViewLeavesAStuckBoxWhereItIsDespiteScrollPadding()
    {
        MutableDocument doc = MutableDocument.Parse("<!DOCTYPE html><html><head><style>body{margin:0}:root{overflow:hidden}#container{height:300px;overflow:auto;scroll-padding-top:100px}"
            + "#sticky{position:sticky;top:0;height:20px}#content{height:1500px}</style></head><body><div id=container><div id=sticky><span id=t>x</span></div><div id=content></div></div></body></html>");
        InteractivePage page = InteractivePage.Create(doc, new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 300, ViewportHeight = 300, Scrollbars = ScrollbarMode.Hidden });
        MutableNode c = Find(doc.Root, "container");
        page.ScrollTo(c, new ScrollToOptions { Top = 100000 });
        double top = page.Layout.ScrollTop(c);
        Assert.NotEqual(0, top);
        page.ScrollIntoView(Find(doc.Root, "t"), new ScrollIntoViewOptions { Block = ScrollLogicalPosition.Start });
        Assert.Equal(top, page.Layout.ScrollTop(c));
    }

    [Fact]
    public void ScrollIntoViewScrollsAPartiallyVisibleChildOnBothAxes()
    {
        MutableDocument doc = MutableDocument.Parse("<!DOCTYPE html><html><head><style>body{margin:0}#scroller{width:200px;height:200px;padding-top:200px;padding-left:200px;overflow:hidden}#child{width:400px;height:400px}</style></head>"
            + "<body><div id=scroller><div id=child></div></div></body></html>");
        InteractivePage page = InteractivePage.Create(doc, new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 800, ViewportHeight = 800, Scrollbars = ScrollbarMode.Hidden });
        MutableNode s = Find(doc.Root, "scroller");
        page.ScrollIntoView(Find(doc.Root, "child"), new ScrollIntoViewOptions { Block = ScrollLogicalPosition.Start, Inline = ScrollLogicalPosition.Nearest });
        Assert.Equal(200, page.Layout.ScrollTop(s));
        Assert.Equal(200, page.Layout.ScrollLeft(s));
    }
}
