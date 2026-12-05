using System.Diagnostics;
using System.Text;
using Xunit;

namespace OneRender.Tests;

/// <summary>Grid containers nested in grid containers: layout cost grows with depth, not with 2^depth.</summary>
public class GridNestingTests
{
    [Fact]
    public void FortyNestedGridsLayOutInBoundedTime()
    {
        var sb = new StringBuilder();
        for (int i = 0; i < 40; i++)
        {
            sb.Append("<div style='display:grid'>");
        }

        sb.Append("<div style='height:7px'>x</div>");
        for (int i = 0; i < 40; i++)
        {
            sb.Append("</div>");
        }

        var sw = Stopwatch.StartNew();
        FlexLayoutTests.Lay l = FlexLayoutTests.Run(sb.ToString());
        sw.Stop();
        Assert.True(l.P.Boxes.Count >= 40);
        Assert.True(sw.ElapsedMilliseconds < 5000, "40 nested grids took " + sw.ElapsedMilliseconds + " ms");
    }
}
