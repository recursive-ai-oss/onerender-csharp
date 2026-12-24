using OneRender.Interaction;
using Xunit;

namespace OneRender.Tests;

public class BrowsingHitTests
{
    private const string OverlayButton =
        "<style>body{font:16px sans-serif;position:fixed;inset:0;background:#fff}.inner{display:flex}.inner>div{position:relative;padding:8px}" +
        "button{position:absolute;inset:0;width:100%;background:none;border:0}</style>" +
        "<div style='position:relative'><div class=inner><div>flag</div><div>positioned sibling before the button</div><button id=over></button></div></div>";

    // CSS2 Appendix E: positioned boxes with z-index auto paint in tree order, so a later absolutely positioned child covers its earlier siblings.
    [Fact]
    public void AnOverlayButtonAfterPositionedFlexItemsIsHit()
    {
        InteractivePage p = Ix.Page(OverlayButton);
        Assert.Equal("over", Ix.At(p, 15, 15));
        Assert.Equal("over", Ix.At(p, 100, 15));
    }

    // Flexbox §5.4.1 and Grid 2 §9: an absolutely positioned child paints as if its order were 0, between the items below and above it.
    [Theory]
    [InlineData("flex")]
    [InlineData("flex;flex-direction:row-reverse")]
    [InlineData("flex;flex-direction:column")]
    [InlineData("flex;flex-wrap:wrap-reverse")]
    [InlineData("grid")]
    public void AnOverlayTakesItsPlaceAmongOrderedItems(string display)
    {
        // Painting order is b (order -1), then the overlays as written among the items of order 0 (x, a, y), then c (order 1).
        InteractivePage p = Ix.Page(
            "<div style='position:relative;display:" + display + "'>" +
            "<div id=c style='order:1;position:relative;width:20px;height:20px'></div>" +
            "<div id=x style='position:absolute;inset:0'></div>" +
            "<div id=a style='position:relative;width:20px;height:20px'></div>" +
            "<div id=y style='position:absolute;inset:0'></div>" +
            "<div id=b style='order:-1;position:relative;width:20px;height:20px'></div></div>");
        Assert.Equal("y", At(p, "a"));
        Assert.Equal("y", At(p, "b"));
        Assert.Equal("c", At(p, "c"));
    }

    private static string At(InteractivePage p, string id)
    {
        OneRender.Layout.Rect r = p.Layout.GetBoundingClientRect(Ix.Id(p, id));
        return Ix.At(p, r.X + 10, r.Y + 10);
    }
}
