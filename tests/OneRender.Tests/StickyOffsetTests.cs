using OneRender.Image;
using OneRender.Interaction;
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
}
