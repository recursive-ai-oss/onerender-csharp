using System.Collections.Generic;
using OneRender.Image;
using Xunit;

namespace OneRender.Tests;

/// <summary>A subgrid's percentage gaps resolve against its content box once the parent's tracks are sized.</summary>
public class SubgridPercentGapTests
{
    private static Dictionary<string, ElementBox> Lay(string body)
    {
        string html = "<!DOCTYPE html><html><head><meta charset=utf-8><style>body{margin:0;font:12px/1 monospace}"
            + ".g{display:grid;grid:repeat(4,auto)/repeat(5,auto);place-content:start;border:1px solid}"
            + ".s{display:grid;grid:subgrid/auto auto;gap:20% 20%;grid-column:2/span 5;grid-row:2/span 5;min-width:10px;min-height:0;border:0 solid;border-bottom-width:40px}"
            + "x{min-width:10px;min-height:0}e{display:block;width:20px;height:15px}</style></head><body>" + body + "</body></html>";
        var map = new Dictionary<string, ElementBox>();
        foreach (ElementBox b in GeometryProbe.LayOut(html, null, null, 800, 600, FontProviders.ForCurrentThread()))
        {
            map[b.Path] = b;
        }

        return map;
    }

    // Box Alignment 3 §8.1: 20% of the 40px content width is 8px and 20% of the 30px content height is 6px; each side of a gap
    // takes half of it out of the tracks it separates, so the second column and row start 8px and 6px later.
    [Fact]
    public void PercentGapsOfASubgridResolveAgainstItsContentBox()
    {
        var m = Lay("<div class=g><x style='grid-row:1'></x><x style='grid-row:2'></x><x style='grid-row:3'></x><x style='grid-row:4'></x><x style='grid-row:5'></x><x style='grid-row:6'></x>"
            + "<div class=s><c><e></e></c><d><e></e></d><c><e></e></c><d><e></e></d></div></div>");
        Assert.Equal(11, m["0/1/0/6/0"].X, 6);
        Assert.Equal(39, m["0/1/0/6/1"].X, 6);
        Assert.Equal(1, m["0/1/0/6/0"].Y, 6);
        Assert.Equal(19, m["0/1/0/6/2"].Y, 6);
    }

    // Grid 2 §9: the subgrid's start padding is room its first track always needs, even when an item at the edge contributes less than
    // that (here its end gets a negative extra margin from the subgrid's smaller gap): the 5px padding-top is the first track's floor.
    [Fact]
    public void EdgeExtrasAreAFloorForTheTrackOfAnItemWithANegativeExtraMargin()
    {
        var m = Lay("<div style='display:grid;grid:auto auto/auto;row-gap:60px;height:300px'>"
            + "<div style='display:grid;grid:subgrid/auto;grid-row:span 2;row-gap:40px;padding:10px;padding-top:5px'>"
            + "<div style='align-self:start;height:100%;width:100px'></div><div style='align-self:start;height:100px;width:100px'></div></div></div>");
        // Rows are 72.5 and 167.5 (floors 5 and 100, free space shared equally); the first item runs 5px in and 10px past its row.
        Assert.Equal(77.5, m["0/1/0/0/0"].Height, 6);
        Assert.Equal(122.5, m["0/1/0/0/1"].Y, 6);
    }

    // Grid 2 §11.6: the first baseline of an inline grid whose only item is a subgrid is that of the subgrid's first row item, which has no
    // baseline of its own and gets one from its bottom edge (1px border + 8px row = 9px; two rows make the grid 18px), so the line has no room for a descender below it.
    [Fact]
    public void InlineGridTakesItsBaselineFromTheSubgridInFirstRow()
    {
        var m = Lay("<div style='font:10px/1 monospace;line-height:1'><div style='display:inline-grid;grid-auto-columns:15px;border:1px solid'>"
            + "<div style='display:grid;grid-template-columns:subgrid;grid-column:1/span 2;grid-auto-rows:8px'><div></div><div></div><div></div></div></div></div><div id=n></div>");
        Assert.Equal(18, m["0/1/1"].Y, 6);
    }
}
