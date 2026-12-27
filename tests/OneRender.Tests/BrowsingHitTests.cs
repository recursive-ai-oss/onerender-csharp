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

    // CSS2 Appendix E: nothing of a stacking context is painted under its background, also when a clip above it sends a fixed box outside.
    [Theory]
    [InlineData("<style>body{position:fixed;inset:0;overflow:hidden}</style>", "")]
    [InlineData("<style>body{position:relative;overflow:hidden;height:300px}</style>", "")]
    [InlineData("", "overflow:hidden;height:300px")]
    public void AFixedDialogStaysAboveTheBackdropItIsIn(string style, string outer)
    {
        InteractivePage p = Ix.Page(
            style + "<div style='" + outer + "'><div id=back style='position:fixed;inset:0;z-index:999999;background:rgb(100,100,100)'>" +
            "<div style='position:fixed;left:40px;top:100px;width:200px;height:100px;background:rgb(255,255,255)'><a id=agree style='display:flex;height:40px'>Agree</a></div></div></div>");
        Assert.Equal("agree", Ix.At(p, 60, 120));
        Assert.Equal("back", Ix.At(p, 10, 10));
        AssertWhite(p, 200, 180);
    }

    // The box keeps the order of the stacking context it is in: a later context with a higher z-index stays on top.
    [Fact]
    public void AFixedBoxThatLeavesAClipKeepsTheOrderOfItsContext()
    {
        InteractivePage p = Ix.Page(
            "<div style='overflow:hidden;height:20px'><div style='position:relative;z-index:5'><div id=low style='position:fixed;z-index:100;left:0;top:100px;width:100px;height:100px'></div></div></div>" +
            "<div id=high style='position:fixed;z-index:10;left:50px;top:100px;width:100px;height:100px'></div>");
        Assert.Equal("low", Ix.At(p, 20, 150));
        Assert.Equal("high", Ix.At(p, 70, 150));
    }

    private static void AssertWhite(InteractivePage p, int x, int y)
    {
        var list = new OneRender.Painting.DisplayList();
        new OneRender.Painting.Painter().Paint(p.Page.Fragments, list, new OneRender.Painting.PaintOptions(400, 300));
        OneRender.Image.RgbaImage img = OneRender.Image.DisplayListRasterizer.Render(list, 400, 300);
        Assert.Equal(255, img.Pixels[((y * img.Width) + x) * 4]);
    }
}
