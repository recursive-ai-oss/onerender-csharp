using OneRender.Image;
using OneRender.Interaction;
using OneRender.Layout;
using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Mutation;
using Xunit;

namespace OneRender.Tests;

/// <summary>CSS Overflow 3 section 2.2: a scroll container's own overflow stays inside it and does not enlarge the scrollable overflow of what contains it.</summary>
public class ScrollContainerOverflowTests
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

    [Fact]
    public void AScrollContainerFloatDoesNotCarryItsInnerOverflowIntoTheDocument()
    {
        MutableDocument doc = MutableDocument.Parse("<!DOCTYPE html><html><head><style>body{margin:0}</style></head><body id=b>"
            + "<div style='height:100px'></div><div style='width:200px;height:100px;overflow:auto;float:left'><div style='height:300px;width:80px'></div></div></body></html>");
        InteractivePage page = InteractivePage.Create(doc, new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 1280, ViewportHeight = 50, Scrollbars = ScrollbarMode.Classic });
        Assert.Equal(200, page.Layout.ScrollHeight(Find(doc.Root, "b").Parent));
    }

    [Fact]
    public void AFloatThatOverflowsWithoutClippingStillCountsWhatItOverflows()
    {
        MutableDocument doc = MutableDocument.Parse("<!DOCTYPE html><html><head><style>body{margin:0}</style></head><body id=b>"
            + "<div style='height:100px'></div><div style='width:200px;height:100px;float:left'><div style='height:300px;width:80px'></div></div></body></html>");
        InteractivePage page = InteractivePage.Create(doc, new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 1280, ViewportHeight = 50, Scrollbars = ScrollbarMode.Classic });
        Assert.Equal(400, page.Layout.ScrollHeight(Find(doc.Root, "b").Parent));
    }
}
