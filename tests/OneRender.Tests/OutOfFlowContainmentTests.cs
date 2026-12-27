using OneRender.Interaction;
using Xunit;

namespace OneRender.Tests;

// What an absolutely positioned box does not do to the boxes around it in the markup.
public class OutOfFlowContainmentTests
{
    [Theory]
    [InlineData("<span></span><div class=a></div>")]
    [InlineData("<div class=a></div><span> </span>")]
    [InlineData("<div class=a></div><span></span>")]
    [InlineData("<div class=a></div> <span></span>")]
    public void AnEmptyInlineBesideAnAbsoluteBoxLetsMarginsCollapseThrough(string content)
    {
        InteractivePage p = Ix.Page(
            "<p></p><div>" + content + "</div><p id=after></p>",
            extraStyle: "p{margin:20px 0;height:10px}.a{position:absolute;width:5px;height:5px}");

        Assert.Equal(30 + 20, p.Layout.GetBoundingClientRect(Ix.Id(p, "after")).Y);
    }

    [Theory]
    [InlineData("", 10)]
    [InlineData("position:relative", 160)]
    [InlineData("transform:translate(0)", 160)]
    public void ScrollHeightTakesInOnlyTheBoxesTheElementContains(string style, int expected)
    {
        InteractivePage p = Ix.Page(
            "<div id=outer style='" + style + "'><div style='height:10px'></div><div style='position:absolute;top:120px;width:20px;height:40px'></div></div>");

        Assert.Equal(expected, p.Layout.ScrollHeight(Ix.Id(p, "outer")));
    }
}
