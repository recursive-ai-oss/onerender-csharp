using OneRender.Interaction;
using OneRender.TestSupport;
using Xunit;

namespace OneRender.Tests;

/// <summary>The static position of a positioned child of an aligned table cell.</summary>
public class CellStaticPositionTests
{
    [Fact]
    public void ItMovesWithTheCellsAlignment()
    {
        InteractivePage p = Ix.Page("<div style='position:relative;display:table-cell;vertical-align:middle;width:100px;height:100px'><div id=t style='position:absolute;width:10px;height:10px'></div></div>", 600, 600);
        Assert.Equal(50, p.Layout.GetBoundingClientRect(Ix.Id(p, "t")).Y);
    }
}
