using OneRender.Image;
using OneRender.Layout;
using OneRender.Painting;
using Xunit;

namespace OneRender.Tests;

/// <summary>CSS Positioned Layout 3 section 3.4: a sticky box on a line or in a table is held to the block or table around it.</summary>
public class StickyContainingBlockTests
{
    private const string Red = "background:#ff0000";

    [Theory]
    // An inline-block on a line: its parent fragment is the line box.
    [InlineData("<div style='height:100px'></div><div><span style='display:inline-block;position:sticky;top:0;width:40px;height:40px;" + Red + "'></span></div>"
        + "<div style='height:400px'></div>", 0)]
    // The same inside an inline box.
    [InlineData("<div style='height:100px'></div><div><em><span style='display:inline-block;position:sticky;top:0;width:40px;height:40px;" + Red + "'></span></em></div>"
        + "<div style='height:400px'></div>", 0)]
    // A cell sticks through the rows of its table, not only within its own row.
    [InlineData("<div style='height:100px'></div><table style='border-spacing:0'><tr><td style='padding:0;position:sticky;top:0;" + Red + "'><div style='width:40px;height:40px'></div></td></tr>"
        + "<tr><td style='padding:0'><div style='height:400px'></div></td></tr></table>", 0)]
    public void SticksToTheTopOfTheScroller(string content, double expectedY)
    {
        string html = "<!DOCTYPE html><body style='margin:0;line-height:0'><div id=s style='overflow:auto;width:200px;height:200px'>" + content + "</div>";
        HtmlPage page = HtmlPage.Create(html, new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 300, ViewportHeight = 300, Scrollbars = ScrollbarMode.Hidden });
        var s = page.Boxes.PrincipalBox(page.Styled.FindBySource(page.Document.GetElementById("s").Index));
        page.Scroll.SetOffset(s, 0, 200);
        var painter = new Painter();
        var retained = new RetainedDisplayList();
        painter.Paint(page.Fragments, retained, new PaintOptions(300, 300) { Scroll = page.Scroll });

        DisplayList list = retained.Current;
        for (int i = 0; i < list.Count; i++)
        {
            DisplayItem item = list[i];
            if (item.Kind == ItemKind.FillRect && item.Paint.Color.R > 0.9f && item.Paint.Color.G < 0.1f && item.Paint.Color.B < 0.1f)
            {
                Assert.Equal(expectedY, item.RootBounds.Y, 0.5);
                return;
            }
        }

        Assert.Fail("the sticky box was not painted");
    }
}
