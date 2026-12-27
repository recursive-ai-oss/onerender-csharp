using System.Collections.Generic;
using OneRender.Image;
using Xunit;

namespace OneRender.Tests;

/// <summary>Box Alignment 3 section 9.1 in a vertical grid: boxes parallel to the grid have no baseline along its inline axis.</summary>
public class GridVerticalBaselineTests
{
    private static Dictionary<string, ElementBox> Lay(string body, string css)
    {
        string html = "<!DOCTYPE html><html><head><meta charset=utf-8><style>body{margin:0}" + css + "</style></head><body>" + body + "</body></html>";
        var map = new Dictionary<string, ElementBox>();
        foreach (ElementBox b in GeometryProbe.LayOut(html, null, null, 800, 600, FontProviders.ForCurrentThread()))
        {
            map[b.Path] = b;
        }

        return map;
    }

    // The inline axis of a vertical-lr grid runs down the page. Parallel items in one column share a baseline group; having none of their
    // own they take the bottom border edge (the axis-compatible mode is horizontal-tb), and the group sits at the track start.
    [Fact]
    public void ParallelItemsAlignOnTheirBottomEdgesAtTheTrackStart()
    {
        var m = Lay("<div class='g'><div style='height:100px;width:10px'></div><div style='height:60px;width:10px'></div></div>",
            ".g{display:grid;writing-mode:vertical-lr;justify-items:baseline;width:100px;height:200px}");
        Assert.Equal(0, m["0/1/0/0"].Y, 6);
        Assert.Equal(100, m["0/1/0/0"].Y + m["0/1/0/0"].Height, 6);
        Assert.Equal(40, m["0/1/0/1"].Y, 6);
        Assert.Equal(100, m["0/1/0/1"].Y + m["0/1/0/1"].Height, 6);
    }

    // The border edge, not the margin edge, is the baseline: a margin below the item stays below the shared edge.
    [Fact]
    public void BottomMarginIsOutsideTheSharedEdge()
    {
        var m = Lay("<div class='g'><div style='height:100px;width:10px'></div><div style='height:60px;width:10px;margin-bottom:8px'></div></div>",
            ".g{display:grid;writing-mode:vertical-lr;justify-items:baseline;width:100px;height:200px}");
        Assert.Equal(m["0/1/0/0"].Y + m["0/1/0/0"].Height, m["0/1/0/1"].Y + m["0/1/0/1"].Height, 6);
    }

    // Box Alignment 3 section 9.3: vertical boxes in fixed rows are as wide as their lines need at the row's height, and a shim
    // moves a box by the difference of the baselines: the over side of one line against the under side of the other.
    [Fact]
    public void VerticalItemsShareAColumnBaselineByTheirLineEdges()
    {
        var m = Lay("<div class=g><div><b style='vertical-align:top'></b></div><div><b style='vertical-align:bottom'></b></div></div>",
            ".g{display:grid;grid:50px 50px/200px;justify-items:baseline;font-size:0}.g>div{writing-mode:vertical-lr}b{display:inline-block;width:25px;height:25px}");
        Assert.Equal(25, m["0/1/0/1"].X - m["0/1/0/0"].X, 6);
    }

    [Fact]
    public void APositionedVerticalBoxStretchedByItsInsetsWrapsAtThatHeight()
    {
        var m = Lay("<div class=g><div>aaaa aaaa</div></div>",
            ".g{position:relative;height:100px;width:300px;font:10px/20px monospace}.g>div{position:absolute;top:15px;bottom:45px;writing-mode:vertical-lr}");
        Assert.Equal(40, m["0/1/0/0"].Width, 6);
    }

    // Box Alignment 3 section 9.2: a first baseline in one block direction and a last baseline in the opposite one line up from the
    // same side of the column, so they share a group.
    [Fact]
    public void OppositePreferenceInOppositeDirectionShareAColumnGroup()
    {
        var m = Lay("<div class=g><div class=a><b></b></div><div class=z><b></b></div></div>",
            ".g{display:grid;grid:50px 50px/200px;font-size:0;line-height:0}b{display:inline-block;width:25px;height:25px;vertical-align:top}"
            + ".a{writing-mode:vertical-lr;justify-self:baseline}.z{writing-mode:vertical-rl;justify-self:last baseline;padding-left:10px}");
        Assert.Equal(m["0/1/0/1"].X + m["0/1/0/1"].Width, m["0/1/0/0"].X + m["0/1/0/0"].Width, 6);
    }

    // Box Alignment 3 section 9.1: empty vertical boxes in a horizontal grid take their line-under (left) edges as baselines, and the group
    // of vertical-rl boxes sits at the end of the column.
    [Fact]
    public void EmptyVerticalItemsShareAColumnBaselineOnTheirLeftEdges()
    {
        var m = Lay("<div class=g><div style=width:20px></div><div style='width:50px;margin:0 10px'></div><div style=width:30px></div></div>",
            ".g{display:grid;grid:50px 50px 50px/100px;justify-items:baseline}.g>div{writing-mode:vertical-rl}");
        Assert.Equal(40, m["0/1/0/0"].X, 6);
        Assert.Equal(40, m["0/1/0/1"].X, 6);
        Assert.Equal(40, m["0/1/0/2"].X, 6);
    }

    // An empty box aligned on its last baseline keeps its block-start margin (here the right one) as its distance from the group's edge,
    // which is what the subgrid-baseline-009 test expects of such boxes.
    [Fact]
    public void AnEmptyLastBaselineVerticalItemIsOffsetByItsBlockStartMargin()
    {
        var m = Lay("<div class=g><div class=t><b></b></div><div class=e></div></div>",
            ".g{display:grid;grid:50px 50px/200px;font-size:0;line-height:0}.g>div{writing-mode:vertical-rl;justify-self:last baseline;margin:0 10px 0 15px}b{display:inline-block;width:25px;height:25px;vertical-align:top}.e{width:20px}");
        Assert.Equal(45, m["0/1/0/1"].X, 6);
    }
}
