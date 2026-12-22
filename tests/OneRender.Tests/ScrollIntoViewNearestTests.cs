using System.Text;
using OneRender.Image;
using OneRender.Interaction;
using OneRender.Layout;
using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Mutation;
using Xunit;

namespace OneRender.Tests;

/// <summary>CSSOM View, scroll an element into view: with nearest alignment a target that is already inside every scrolling box does not move any of them.</summary>
public class ScrollIntoViewNearestTests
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

    [Theory]
    [InlineData(ScrollbarMode.Classic)]
    [InlineData(ScrollbarMode.Hidden)]
    public void AVisibleTargetInANestedScrollerDoesNotMoveEitherScroller(ScrollbarMode bars)
    {
        var sb = new StringBuilder("<!DOCTYPE html><body style='margin:0'><div id=outer style='width:200px;height:150px;overflow:auto'><div style='height:100px'>above</div>"
            + "<div id=inner style='width:150px;height:100px;overflow:auto'>");
        for (int i = 0; i < 20; i++)
        {
            sb.Append("<div id=r").Append(i).Append(" style='height:25px;white-space:nowrap'>row</div>");
        }

        sb.Append("<div style='width:400px;height:1px'></div></div><div style='height:400px'>below</div></div></body>");
        MutableDocument doc = MutableDocument.Parse(sb.ToString());
        InteractivePage page = InteractivePage.Create(doc, new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 400, ViewportHeight = 400, Scrollbars = bars });
        MutableNode outer = Find(doc.Root, "outer"), inner = Find(doc.Root, "inner");
        page.ScrollTo(outer, new ScrollToOptions { Left = 0, Top = 100 });
        page.ScrollTo(inner, new ScrollToOptions { Left = 0, Top = 100 });
        double outerTop = page.Layout.ScrollTop(outer), innerTop = page.Layout.ScrollTop(inner);
        page.ScrollIntoView(Find(doc.Root, "r5"), ScrollIntoViewOptions.Nearest);
        Assert.Equal(outerTop, page.Layout.ScrollTop(outer));
        Assert.Equal(innerTop, page.Layout.ScrollTop(inner));
    }

    // scrollIntoView() with no argument follows CSSOM View's default (block start): the inner scroller moves so the row's top meets its top.
    [Fact]
    public void WithoutOptionsTheBlockStartIsAligned()
    {
        var sb = new StringBuilder("<!DOCTYPE html><body style='margin:0'><div id=inner style='width:150px;height:100px;overflow:auto'>");
        for (int i = 0; i < 20; i++)
        {
            sb.Append("<div id=r").Append(i).Append(" style='height:25px'>row</div>");
        }

        sb.Append("</div></body>");
        MutableDocument doc = MutableDocument.Parse(sb.ToString());
        InteractivePage page = InteractivePage.Create(doc, new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 400, ViewportHeight = 400, Scrollbars = ScrollbarMode.Hidden });
        MutableNode inner = Find(doc.Root, "inner");
        page.ScrollTo(inner, new ScrollToOptions { Top = 100 });
        page.ScrollIntoView(Find(doc.Root, "r5"), new ScrollIntoViewOptions());
        Assert.Equal(125, page.Layout.ScrollTop(inner));
    }

    // The Node-only overload keeps its release behavior: it reveals the element and moves nothing when it is already visible.
    [Fact]
    public void TheNodeOnlyOverloadIsNearest()
    {
        MutableDocument doc = MutableDocument.Parse("<!DOCTYPE html><body style='margin:0'><div id=inner style='width:150px;height:100px;overflow:auto'><div style='height:100px'></div><div id=t style='height:25px'></div><div style='height:400px'></div></div></body>");
        InteractivePage page = InteractivePage.Create(doc, new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 400, ViewportHeight = 400, Scrollbars = ScrollbarMode.Hidden });
        MutableNode inner = Find(doc.Root, "inner");
        page.ScrollTo(inner, new ScrollToOptions { Top = 90 });
        Assert.False(page.ScrollIntoView(page.NodeOf(Find(doc.Root, "t"))));
        Assert.Equal(90, page.Layout.ScrollTop(inner));
    }

    // The offsets are what scrollIntoViewIfNeeded() gives in a browser: the row is 40px tall at 500px in a 200px scrollport.
    [Theory]
    [InlineData(400, true, 400)] // inside: stays
    [InlineData(520, true, 500)] // partly inside: the least scroll
    [InlineData(320, true, 340)]
    [InlineData(0, true, 420)] // outside: centred
    [InlineData(0, false, 340)] // outside, not centring: the nearest edge
    public void OnlyIfNeededKeepsWhatIsInSight(double from, bool center, double to)
    {
        MutableDocument doc = MutableDocument.Parse("<!DOCTYPE html><body style='margin:0'><div id=s style='height:200px;overflow:auto'>"
            + "<div style='height:500px'></div><div id=a style='height:40px'></div><div style='height:500px'></div></div></body>");
        InteractivePage page = InteractivePage.Create(doc, new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 400, ViewportHeight = 400 });
        MutableNode scroller = Find(doc.Root, "s");
        page.ScrollTo(scroller, new ScrollToOptions { Top = from });
        ScrollLogicalPosition wanted = center ? ScrollLogicalPosition.Center : ScrollLogicalPosition.Nearest;
        page.ScrollIntoView(Find(doc.Root, "a"), new ScrollIntoViewOptions { Block = wanted, Inline = wanted, OnlyIfNeeded = true });
        Assert.Equal(to, page.Layout.ScrollTop(scroller));
    }

    [Theory]
    [InlineData("")]
    [InlineData("overflow:auto")]
    public void TheViewportDoesNotScrollForATargetInAFixedBox(string overflow)
    {
        MutableDocument doc = MutableDocument.Parse("<!DOCTYPE html><html id=h><body style='margin:0'><div style='position:fixed;top:57px;height:300px;width:200px;" + overflow + "'>"
            + "<div style='height:200px'></div><a id=a href=#>x</a><div style='height:800px'></div></div><div style='height:3000px'></div></body>");
        InteractivePage page = InteractivePage.Create(doc, new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 400, ViewportHeight = 400 });
        page.ScrollIntoView(Find(doc.Root, "a"), default(ScrollIntoViewOptions));
        Assert.Equal(0, page.Layout.ScrollTop(Find(doc.Root, "h")));
    }
}
