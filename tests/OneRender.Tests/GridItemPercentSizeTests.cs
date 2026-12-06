using System.Collections.Generic;
using OneRender.Image;
using Xunit;

namespace OneRender.Tests;

/// <summary>Minimized cases for percentage minimum and maximum sizes of grid items in auto tracks.</summary>
public class GridItemPercentSizeTests
{
    private static Dictionary<string, ElementBox> Lay(string body)
    {
        string html = "<!DOCTYPE html><html><head><meta charset=utf-8><style>body{margin:0}</style></head><body>" + body + "</body></html>";
        var map = new Dictionary<string, ElementBox>();
        foreach (ElementBox b in GeometryProbe.LayOut(html, null, null, 800, 600, FontProviders.ForCurrentThread()))
        {
            map[b.Path] = b;
        }

        return map;
    }

    private const string Grid = "<div style='display:grid;width:10px;height:10px;grid:1px auto 2px / 3px auto 4px;place-items:start'>";

    // Grid 2 §6.6: a percentage min-height is not auto, so the item has no content-based minimum and the auto track takes the free
    // space (7px); §6.2: the percentage then resolves against that track, clamping the 30px of content.
    [Fact]
    public void PercentMinAndMaxHeightResolveAgainstTheSizedTrack()
    {
        var m = Lay(Grid + "<div style='grid-area:2/2;min-height:100%;max-height:100%;min-width:100%;max-width:100%'><div style='width:30px;height:30px'></div></div></div>");
        Assert.Equal(7, m["0/1/0/0"].Height, 6);
        Assert.Equal(3, m["0/1/0/0"].Width, 6);
    }

    // The automatic minimum still applies without a percentage minimum: the track grows to the content.
    [Fact]
    public void PercentMaxHeightAloneKeepsTheContentBasedMinimum()
    {
        var m = Lay(Grid + "<div style='grid-area:2/2;max-height:100%'><div style='width:30px;height:30px'></div></div></div>");
        Assert.Equal(30, m["0/1/0/0"].Height, 6);
    }

    // Grid 3 §6: an orthogonal item in row lanes with only a percentage maximum height is as tall as its content: the lane is as tall
    // as the content makes it, so the percentage does not cap it at the lanes container's own 10px.
    [Fact]
    public void OrthogonalLanesItemWithPercentMaxHeightIsNotCappedByTheContainer()
    {
        var m = Lay("<div style='display:grid-lanes;width:10px;height:10px;grid-template-rows:3px auto 4px;place-items:start'>"
            + "<div style='grid-area:2/2;writing-mode:vertical-rl;max-height:100%;max-width:100%'><div style='width:30px;height:30px'></div></div></div>");
        Assert.Equal(30, m["0/1/0/0"].Height, 6);
    }

    // Grid 2 §7.2.1: the height of a container with a percentage row is found with the row treated as auto (20px of content); the row then
    // resolves against that height (10px), and the container keeps the height found.
    [Fact]
    public void PercentRowResolvesAgainstTheFoundHeightWhichTheContainerKeeps()
    {
        var m = Lay("<div style='display:grid;grid:50% / 1fr;align-items:start'><div style='height:20px'></div></div>");
        Assert.Equal(20, m["0/1/0"].Height, 6);
    }

    // Grid 2 §10.1: an unnamed span after a definite line counts from it, so the box's area is the six implicit tracks of the in-flow item
    // that spans eight (a quarter of the 400px grid is left of the area), not everything out to the padding edge.
    [Fact]
    public void AbsoluteBoxSpanFromANegativeLineCountsImplicitTracks()
    {
        var m = Lay("<div style='display:grid;position:relative;width:400px;height:50px'><div style='position:absolute;width:100%;height:100%;grid-column:-3/span 6;grid-row:1/2'></div>"
            + "<div style='grid-column:-5/span 8'></div></div>");
        Assert.Equal(300, m["0/1/0/0"].Width, 6);
    }
}
