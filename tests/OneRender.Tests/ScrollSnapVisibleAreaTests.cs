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
}
