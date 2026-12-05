using OneRender.Tests.Support;
using Xunit;

namespace OneRender.Tests;

/// <summary>A table cell's specified height is a minimum: content taller than it grows the cell and its row (CSS2 17.5.3).</summary>
public class TableCellHeightTests
{
    [Fact]
    public void ACellGrowsPastItsSpecifiedHeightToFitItsContent()
    {
        TableLayoutTests.Lay l = TableLayoutTests.Run(
            "<table id=t><tr><td id=a style='height:10px'><div style='height:40px'></div></table>", "td{padding:0}table{border-spacing:0}");
        Assert.Equal(40, l["a"].Height, 2);
        Assert.Equal(40, l["t"].Height, 2);
    }

    [Fact]
    public void ACellKeepsASpecifiedHeightLargerThanItsContent()
    {
        TableLayoutTests.Lay l = TableLayoutTests.Run(
            "<table id=t><tr><td id=a style='height:50px'><div style='height:40px'></div></table>", "td{padding:0}table{border-spacing:0}");
        Assert.Equal(50, l["a"].Height, 2);
    }

    [Fact]
    public void AChildPercentageHeightDoesNotGrowTheCell()
    {
        // CSS Tables 3 (cyclic percentages): 200% of the cell's own 20px height is not content the cell must grow to hold.
        TableLayoutTests.Lay l = TableLayoutTests.Run(
            "<table id=t><tr><td id=a style='height:20px'><div style='width:5px;height:200%'></div></table>", "td{padding:0}table{border-spacing:0}");
        Assert.Equal(20, l["a"].Height, 2);
    }
}
