using Xunit;

namespace OneRender.Tests;

/// <summary>
/// The scrollable overflow of a scroll container (Overflow 3 §2.2) ends at the in-flow content's bottom margin edge plus the
/// end padding, or at the lowest border edge of anything that overflows, whichever is lower. Expected values are what Chrome 156
/// reports for the same pages.
/// </summary>
public class ScrollableOverflowExtentTests
{
    // A 200 px tall item in a 100 px scroller with 10 px of padding on every side.
    private static int ScrollHeight(string display, string itemStyle, string scrollerStyle = "", string item = "<div id=a class=i style=\"@\"></div>")
    {
        string css = ".s{overflow:hidden;height:100px;width:200px;padding:10px;position:relative;" + display + scrollerStyle + "}"
            + ".i{flex:none;width:100px;height:200px}";
        InteractivePageHolder h = new("<div id=s class=s>" + item.Replace("@", itemStyle, System.StringComparison.Ordinal) + "</div>", css);
        return h.ScrollHeightOf("s");
    }

    private sealed class InteractivePageHolder
    {
        private readonly OneRender.Interaction.InteractivePage _p;

        public InteractivePageHolder(string body, string css) => _p = Ix.Page(body, 400, 300, css);

        public int ScrollHeightOf(string id) => _p.Layout.ScrollHeight(Ix.Id(_p, id));
    }

    [Theory]
    [InlineData("")]
    [InlineData("display:flex;flex-direction:column;")]
    [InlineData("display:flex;")]
    [InlineData("display:grid;")]
    public void EndPaddingFollowsTheMarginEdgeOfTheLastItemSoANegativeMarginPullsItIn(string display)
    {
        // Item border box ends at 210; its margin box ends at 180, so 180 + 10 of padding is above the border edge: 210.
        Assert.Equal(210, ScrollHeight(display, "margin-bottom:-30px"));
        // With a deeper negative margin the border edge is still what overflows.
        Assert.Equal(210, ScrollHeight(display, "margin-bottom:-60px"));
    }

    [Theory]
    [InlineData("")]
    [InlineData("display:flex;flex-direction:column;")]
    [InlineData("display:grid;")]
    public void EndPaddingIsAddedAfterTheMarginEdgeWhenThePaddingReachesPastTheItem(string display)
    {
        // 10 top padding + 200 item - 30 margin = 180 margin edge, + 40 padding = 220 > the 210 border edge.
        Assert.Equal(220, ScrollHeight(display, "margin-bottom:-30px", "padding-bottom:40px;"));
        // No negative margin: the margin edge is the border edge, plus the padding.
        Assert.Equal(250, ScrollHeight(display, "", "padding-bottom:40px;"));
    }

    [Theory]
    [InlineData("")]
    [InlineData("display:flex;flex-direction:column;")]
    public void OverflowOfADescendantOrAnOffsetGetsNoEndPadding(string display)
    {
        // The item is 50 px tall; its 200 px child overflows to 210. Padding belongs after in-flow content, not after overflow.
        const string grandchild = "<div id=a class=i style=\"height:50px;@\"><div style=\"height:200px;width:50px\"></div></div>";
        Assert.Equal(210, ScrollHeight(display, "", "padding-bottom:40px;", grandchild));
        Assert.Equal(210, ScrollHeight(display, "position:relative;top:150px;height:50px", "padding-bottom:40px;"));
        Assert.Equal(210, ScrollHeight(display, "transform:translateY(150px);height:50px", "padding-bottom:40px;"));
    }

    [Fact]
    public void AFloatIsInFlowContentForTheEndPadding()
    {
        Assert.Equal(250, ScrollHeight(string.Empty, "float:left", "padding-bottom:40px;"));
    }

    [Theory]
    [InlineData("absolute")]
    [InlineData("fixed")]
    public void APositionedBoxInColumnsCountsWhereTheColumnsPutItForAContainingBlockOutsideThem(string position)
    {
        // 650 px of content in 100 px columns: the box is in the seventh column, 50 px down, not 650 px down the uncut content.
        InteractivePageHolder h = new(
            "<div id=s><div class=m><div style=height:650px></div><div class=p></div></div></div>",
            "#s{transform:translateX(0);overflow:hidden;width:100px;height:100px}"
            + ".m{column-count:2;column-fill:auto;column-gap:0;width:100px;height:100px}"
            + ".p{position:" + position + ";width:40px;height:40px}");
        Assert.Equal(100, h.ScrollHeightOf("s"));
    }
}
