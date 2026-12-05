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
}
