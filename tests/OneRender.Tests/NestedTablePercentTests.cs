using OneRender.Interaction;
using OneRender.TestSupport;
using Xunit;

namespace OneRender.Tests;

/// <summary>Percentage columns of a table inside a cell.</summary>
public class NestedTablePercentTests
{
    [Fact]
    public void TheyWidenTheirOwnTableAndNotTheOuterColumn()
    {
        InteractivePage p = Ix.Page("<style>td{padding:0}table{border-spacing:0}</style><table style='width:300px'><tr><td><table><tr><td id=c style='width:1%'><div style='width:20px;height:5px'></div></td></tr></table></td>"
            + "<td id=b><div style='width:40px;height:5px'></div></td></tr></table>", 600, 600);
        Assert.Equal(100, p.Layout.GetBoundingClientRect(Ix.Id(p, "c")).Width);
        Assert.Equal(200, p.Layout.GetBoundingClientRect(Ix.Id(p, "b")).Width);
    }
}
