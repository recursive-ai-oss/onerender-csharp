using OneRender.Interaction;
using Xunit;

namespace OneRender.Tests;

/// <summary>
/// A cell that spans rows and is taller than them raises the rows it covers (CSS2 §17.5.3). The spec leaves the split open;
/// Chrome 156 shares the shortfall in proportion to the spanned rows' heights, and gives all of it to the last row when every
/// spanned row is empty. Expected heights are what Chrome reports for the same tables.
/// </summary>
public class TableRowspanHeightTests
{
    private static string Cell(int height) => height == 0 ? "<td></td>" : "<td><div style=\"height:" + height + "px\"></div></td>";

    private static InteractivePage Table(int spanHeight, params int[] rowContent)
    {
        string rows = "<tr id=r0><th id=th rowspan=" + rowContent.Length + "><div style=\"height:" + spanHeight + "px\"></div></th>" + Cell(rowContent[0]) + "</tr>";
        for (int i = 1; i < rowContent.Length; i++)
        {
            rows += "<tr id=r" + i + ">" + Cell(rowContent[i]) + "</tr>";
        }

        return Ix.Page("<table style=\"border-spacing:0\">" + rows + "</table>", 400, 300, "td,th{padding:0}table{display:table}");
    }

    private static double RowHeight(InteractivePage p, int row) => p.Layout.GetBoundingClientRect(Ix.Id(p, "r" + row)).Height;

    [Fact]
    public void ShortfallOfASpanningCellIsSharedInProportionToTheRowHeights()
    {
        InteractivePage p = Table(100, 40, 20);
        Assert.Equal(100.0 * 40 / 60, RowHeight(p, 0), 0.02);
        Assert.Equal(100.0 * 20 / 60, RowHeight(p, 1), 0.02);
        InteractivePage three = Table(100, 10, 30, 20);
        Assert.Equal(100.0 / 6, RowHeight(three, 0), 0.02);
        Assert.Equal(50, RowHeight(three, 1), 0.02);
        Assert.Equal(100.0 / 3, RowHeight(three, 2), 0.02);
    }

    [Fact]
    public void AnEmptyRowStaysEmptyWhenAnotherSpannedRowHasContent()
    {
        InteractivePage p = Table(100, 20, 0);
        Assert.Equal(100, RowHeight(p, 0), 0.02);
        Assert.Equal(0, RowHeight(p, 1), 0.02);
        InteractivePage q = Table(100, 0, 20);
        Assert.Equal(0, RowHeight(q, 0), 0.02);
        Assert.Equal(100, RowHeight(q, 1), 0.02);
    }

    [Fact]
    public void TheLastRowTakesAllOfTheShortfallWhenEverySpannedRowIsEmpty()
    {
        InteractivePage p = Table(100, 0, 0);
        Assert.Equal(0, RowHeight(p, 0), 0.02);
        Assert.Equal(100, RowHeight(p, 1), 0.02);
    }

    [Fact]
    public void EqualRowsStillShareTheShortfallEqually()
    {
        InteractivePage p = Table(100, 20, 20);
        Assert.Equal(50, RowHeight(p, 0), 0.02);
        Assert.Equal(50, RowHeight(p, 1), 0.02);
    }
}
