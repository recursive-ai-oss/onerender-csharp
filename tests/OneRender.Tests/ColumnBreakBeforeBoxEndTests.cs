using OneRender.Interaction;
using OneRender.Layout;
using OneRender.TestSupport;
using Xunit;

namespace OneRender.Tests;

/// <summary>A column ending among a box's bottom padding and border takes both to the next column.</summary>
public class ColumnBreakBeforeBoxEndTests
{
    [Theory]
    [InlineData("block", "<div id=b style='border-bottom:8px solid;padding-bottom:4px'><div style='height:36px'></div></div>")]
    [InlineData("empty", "<div id=b style='border-bottom:8px solid;padding-bottom:4px;height:48px'></div>")]
    [InlineData("grid", "<div id=b style='display:grid;border-bottom:8px solid;padding-bottom:4px'><div style='height:36px'></div></div>")]
    public void TheFirstPieceEndsAtTheContent(string kind, string box)
    {
        InteractivePage p = Ix.Page("<div style='columns:2;column-fill:auto;width:200px;height:40px'>" + box + "</div>", 600, 600);
        var pieces = new Rect[4];
        Assert.True(2 == p.Layout.GetClientRects(Ix.Id(p, "b"), pieces), kind);
        Assert.Equal(36, pieces[0].Height);
        Assert.Equal(12, pieces[1].Height);
    }
}
