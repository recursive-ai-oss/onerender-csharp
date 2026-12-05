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
}
