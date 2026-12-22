using OneRender.Image;
using OneRender.Interaction;
using Xunit;

namespace OneRender.Tests;

/// <summary>Inline list items: their bidi-isolated markers do not part a box's edge from its content at a line break, and an empty inside marker keeps its width.</summary>
public class InlineListItemBreakTests
{
    private static string Dump(string html)
    {
        InteractivePage p = InteractivePage.Create(html, new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 800, ViewportHeight = 600 });
        return p.Page.Fragments.Dump();
    }

    [Fact]
    public void ABreakBeforeAnInlineListItemTakesItsBorderToTheNextLine()
    {
        const string a = "A A A A A A A A A A A A A A A A A A A A ";
        string dump = Dump("<!DOCTYPE html><style>body{margin:0;font:14px/1 monospace} li{border:1px solid;display:inline list-item} div{width:22ch}</style><div><li>" + a + "</li><li>B</li></div>");
        // The second item's start border and its marker are on the third line together; no 1px-wide fragment is left at the end of the second.
        Assert.DoesNotContain(" 1 x 18]", dump);
    }

    [Fact]
    public void AnInsideMarkerAloneGivesAnInlineBlockItsFullWidth()
    {
        string dump = Dump("<!DOCTYPE html><style>body{margin:0;font:14px/1 monospace} li{list-style-position:inside;display:list-item;display:list-item} ib{display:inline-block}</style><ol><ib><li></li></ib></ol>");
        Assert.Contains("box ib [0, 0, 25.22 x 14]", dump);
    }

    [Fact]
    public void AMarkerInAZeroWidthItemBreaksLikeItsTextWithAHangingSpace()
    {
        // The trailing space of "2. " hangs on a real line (only its width counts when the item is measured).
        RgbaImage a = HtmlRenderSeam.Render("<!DOCTYPE html><style>ol{float:left;width:50px;margin:0;padding:0} li{list-style-position:inside;width:0}</style><ol><li value=2></li></ol>", "", 100, 60);
        RgbaImage b = HtmlRenderSeam.Render("<!DOCTYPE html><style>ul{float:left;width:50px;margin:0;padding:0;list-style-position:inside}</style><ul><li style='list-style:none'>2.</li></ul>", "", 100, 60);
        Assert.Equal(b.Pixels, a.Pixels);
    }
}
