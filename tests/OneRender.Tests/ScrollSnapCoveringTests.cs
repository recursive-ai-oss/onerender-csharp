using OneRender.Image;
using OneRender.Interaction;
using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Mutation;
using Xunit;

namespace OneRender.Tests;

/// <summary>CSS Scroll Snap 1 sections 5.2.2 and 6.2: areas larger than the snapport, and scroll-snap-stop on absolute and relative scrolls.</summary>
public class ScrollSnapCoveringTests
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

    private static (InteractivePage, MutableNode) Open(string html)
    {
        MutableDocument doc = MutableDocument.Parse(html);
        InteractivePage page = InteractivePage.Create(doc, new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 800, ViewportHeight = 600 });
        return (page, Find(doc.Root, "scroller"));
    }

    [Fact]
    public void ScrollingBackFromBelowALargeAreaStopsAtItsBottomEdge()
    {
        (InteractivePage page, MutableNode s) = Open("<!DOCTYPE html><html><head><style>body{margin:8px}div{position:absolute;width:100%}"
            + "#scroller{left:10px;height:200px;width:100px;overflow-y:scroll;overflow-x:hidden;scroll-snap-type:y mandatory}.snap{scroll-snap-align:start}</style></head><body>"
            + "<div id=scroller><div style='height:2000px'></div><div class=snap style='top:0;height:40px'></div><div class=snap style='top:40px;height:40px'></div>"
            + "<div class=snap style='top:80px;height:1000px'></div><div class=snap style='top:1080px;height:40px'></div><div class=snap style='top:1120px;height:40px'></div></div></body></html>");
        double[] steps = [10, 10, 100, 100, 600, 10, -10];
        double[] expected = [40, 80, 180, 280, 880, 1080, 880];
        for (int i = 0; i < steps.Length; i++)
        {
            page.ScrollBy(s, new ScrollToOptions { Left = 0, Top = steps[i] });
            Assert.Equal(expected[i], page.Layout.ScrollTop(s));
        }
    }

    [Fact]
    public void AnAbsoluteScrollIgnoresScrollSnapStopAndARelativeOneHonoursIt()
    {
        (InteractivePage page, MutableNode s) = Open("<!DOCTYPE html><html><head><style>body{margin:0}div{position:absolute}#scroller{width:400px;height:400px;overflow:scroll;scroll-snap-type:both mandatory}"
            + "#space{left:0;top:0;width:2100px;height:2100px}.target{width:50px;height:50px;scroll-snap-align:start}.origin{left:0;top:0}.always-stop{left:100px;top:0;scroll-snap-stop:always}.closer{left:200px;top:0}</style></head><body>"
            + "<div id=scroller><div id=space></div><div class='target origin'></div><div class='target always-stop'></div><div class='target closer'></div></div></body></html>");
        page.ScrollBy(s, new ScrollToOptions { Left = 300, Top = 0 });
        Assert.Equal(100d, page.Layout.ScrollLeft(s));
        page.ScrollTo(s, new ScrollToOptions { Left = 0, Top = 0 });
        page.ScrollTo(s, new ScrollToOptions { Left = 300, Top = 0 });
        Assert.Equal(200d, page.Layout.ScrollLeft(s));
    }

    [Fact]
    public void FocusScrollIsFollowedBySnapping()
    {
        // CSS Scroll Snap 1 section 6.1: the scroll that focusing an element causes ends on the snap position nearest its destination.
        MutableDocument doc = MutableDocument.Parse("<!DOCTYPE html><html><head><style>body{margin:8px}div{position:absolute;margin:0}#scroller{height:500px;width:500px;overflow-y:scroll;scroll-snap-type:y mandatory}"
            + ".snap{width:100%;height:300px;left:0;scroll-snap-align:start none}.no-snap{width:100%;height:300px;left:0}.area{width:100%;height:2000px}</style></head><body>"
            + "<div id=scroller><div class=area></div><div class=snap style='top:0'></div><div id=ns class=no-snap style='top:1000px' tabindex=-1></div><div class=snap style='top:1200px'></div></div></body></html>");
        InteractivePage page = InteractivePage.Create(doc, new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 800, ViewportHeight = 600 });
        page.Focus(Find(doc.Root, "ns"));
        Assert.Equal(1200d, page.Layout.ScrollTop(Find(doc.Root, "scroller")));
    }
}
