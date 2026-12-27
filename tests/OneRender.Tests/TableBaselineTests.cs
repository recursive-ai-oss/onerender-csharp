using OneRender.Interaction;
using OneRender.TestSupport;
using Xunit;

namespace OneRender.Tests;

/// <summary>CSS2 section 17.5.3: where a table's baselines are, seen through the items aligned with it.</summary>
public class TableBaselineTests
{
    private const string Style = "<style>body{margin:0}.f{display:flex}table{border-spacing:0}td{padding:5px}#a{width:10px;height:10px}</style>";

    [Theory]
    [InlineData("baseline", 30)]
    [InlineData("last baseline", 80)]
    public void RowsWithNoBaselineContentUseTheLowestContentEdge(string align, double top)
    {
        const string Row = "<tr><td style='border:10px solid'></td><td style='border:5px solid'></td><td style='border:20px solid'></td></tr>";
        InteractivePage p = Ix.Page(Style + "<div class=f style='align-items:" + align + "'><div id=a></div><table>" + Row + Row + "</table></div>", 600, 600);
        Assert.Equal(top, p.Layout.GetBoundingClientRect(Ix.Id(p, "a")).Y);
    }

    [Fact]
    public void ALastBaselineItemSitsOnTheLastRowNotTheFirst()
    {
        InteractivePage p = Ix.Page(Style + "<div class=f style='align-items:last baseline'><div id=a></div><table><tr><td>one</td></tr><tr><td><div style='height:30px'></div></td></tr></table></div>", 600, 600);
        var table = p.Layout.GetBoundingClientRect(Ix.Id(p, "a"));
        Assert.True(table.Y > 30, $"item at {table.Y}");
    }

    [Fact]
    public void AMulticolBaselineOnAColumnsBottomEdgeStaysInThatColumn()
    {
        const string Column = "<div style='break-before:column'><span></span><br><span></span></div>";
        InteractivePage p = Ix.Page("<style>body{margin:0}.f{display:flex;align-items:baseline;line-height:0}.m{columns:2;column-fill:auto;padding-top:10px}"
            + "span{display:inline-block;width:10px;height:10px}#a{width:10px;height:30px}</style>"
            + "<div class=f><div id=a><span style='height:30px'></span></div><div class=m style='width:100px'>" + Column + Column + "</div></div>", 600, 600);
        Assert.Equal(0, p.Layout.GetBoundingClientRect(Ix.Id(p, "a")).Y);
    }
}
