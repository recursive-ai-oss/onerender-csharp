using OneRender.Image;
using OneRender.Interaction;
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

    private static (double, double) ScrollTo(string type, double x, double y, bool dropBottomLeft = false)
    {
        string html = Page(type);
        if (dropBottomLeft)
        {
            html = html.Replace("<div id=b class=snap></div>", string.Empty, StringComparison.Ordinal);
        }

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
        Assert.Equal((800d, 0d), ScrollTo("x", 500, 0, dropBottomLeft: true));
    }

    [Fact]
    public void WhenTheNearestPerAxisPairShowsNoAreaTheNearestAreaWins()
    {
        Assert.Equal((0d, 800d), ScrollTo("both", 500, 600, dropBottomLeft: false));
    }
}
