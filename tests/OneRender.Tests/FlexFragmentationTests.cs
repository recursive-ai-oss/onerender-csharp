using Xunit;

namespace OneRender.Tests;

/// <summary>Flex containers cut by fragmentainer breaks (CSS Flexbox 1 section 12, CSS Fragmentation 3), checked on fragment geometry.</summary>
public class FlexFragmentationTests
{
    private const string Columns = "#m{column-count:2;column-gap:0;column-fill:auto;height:100px;width:200px;position:relative}";

    private static string Box(string id, double h, string extra = "") => "<div id=" + id + " style='height:" + h + "px;" + extra + "'></div>";

    [Fact]
    public void AnItemThatDoesNotFitMovesToTheNextColumnAndTheContainerGrows()
    {
        // Flexbox 1 section 12: items break (or move) on their own; the container ends where its last item ends.
        MulticolTests.Lay l = MulticolTests.Run("<div id=m><div id=f style='display:flex;flex-direction:column'>" + Box("a", 60) + Box("b", 60, "break-inside:avoid") + "</div></div>", Columns);
        Assert.Equal(0, l["a"].X, 2);
        Assert.Equal(100, l["b"].X, 2);
        Assert.Equal(0, l["b"].Y, 2);
        Assert.Equal(2, l.Pieces("f").Length);
    }

    [Fact]
    public void AnItemPushedPastTheStartOfARowContainerMovesToTheNextColumn()
    {
        // The space before the only item (an auto margin) holds no content, so the break falls in front of the item.
        MulticolTests.Lay l = MulticolTests.Run("<div id=m><div id=f style='display:flex;width:100px;height:200px'>" + Box("c", 100, "width:100px;margin-top:auto") + "</div></div>", Columns);
        Assert.Equal(100, l["c"].X, 2);
        Assert.Equal(0, l["c"].Y, 2);
    }

    [Fact]
    public void AnAbsolutelyPositionedBoxWithAnOffsetIsCutInsideAFlexContainer()
    {
        // Break 3 section 5.1: the box is fragmented with the container it is positioned against.
        string body = "<div id=m><div style='display:flex;flex-direction:column;position:relative;height:300px'>" + Box("a", 300, "width:20px")
            + "<div id=abs style='position:absolute;top:50px;left:0;width:10px;height:150px'></div></div></div>";
        MulticolTests.Lay l = MulticolTests.Run(body, "#m{column-count:3;column-gap:0;column-fill:auto;height:100px;width:300px}");
        Assert.Equal(2, l.Pieces("abs").Length);
    }

    [Fact]
    public void AGapThatFillsAColumnIsCutOffAndTheContainerShrinks()
    {
        // Flexbox 1 section 12.1: a gap that falls at a break is truncated.
        string body = "<div id=m><div id=f style='display:flex;flex-direction:column;row-gap:100px'>" + Box("a", 100) + Box("b", 100) + Box("c", 100) + "</div></div>";
        MulticolTests.Lay l = MulticolTests.Run(body, "#m{column-count:3;column-gap:0;column-fill:auto;height:100px;width:300px}");
        Assert.Equal(0, l["a"].X, 2);
        Assert.Equal(100, l["b"].X, 2);
        Assert.Equal(200, l["c"].X, 2);
        Assert.Equal(3, l.Pieces("f").Length);
    }

    [Fact]
    public void EachColumnOfAGridLanesContainerBreaksOnItsOwn()
    {
        // Grid 3, grid lanes, with Fragmentation 3 section 4: one lane's unbreakable item moving down leaves the other lane alone.
        string body = "<div id=m><div style='display:grid-lanes;grid-template-columns:repeat(2,50px)'>" + Box("a", 60, "grid-column:1")
            + Box("b", 30, "grid-column:2") + Box("c", 60, "grid-column:1;break-inside:avoid") + Box("d", 30, "grid-column:2") + "</div></div>";
        MulticolTests.Lay l = MulticolTests.Run(body, Columns);
        Assert.Equal(100, l["c"].X, 2);
        Assert.Equal(0, l["c"].Y, 2);
        Assert.Equal(50, l["d"].X, 2);
        Assert.Equal(30, l["d"].Y, 2);
    }
}
