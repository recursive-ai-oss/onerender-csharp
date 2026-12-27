using System.Collections.Generic;
using OneRender.Image;
using Xunit;

namespace OneRender.Tests;

/// <summary>Minimized cases for percentage heights of content inside buttons and flex items.</summary>
public class ReplacedPercentSizingTests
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

    // HTML rendering §15.5.2: the button's content is centred in the button, but a percentage height inside it still resolves against
    // the button's own height.
    [Fact]
    public void PercentHeightInsideAButtonResolvesAgainstTheButton()
    {
        var m = Lay("<button style='padding:0;border:0;height:100px'><canvas width='10' height='10' style='height:100%'></canvas></button>");
        Assert.Equal(100, m["0/1/0/0"].Height, 6);
    }

    // CSS Sizing 3 §5.2.1: a percentage max-height of a replaced element is capped by its container's used height, and the ratio carries
    // that into the width the container asks for.
    [Fact]
    public void PercentMaxHeightOfReplacedContentCapsTheContainerWidth()
    {
        var m = Lay("<div style='display:flex;flex-direction:column;width:100px;height:100px;align-items:center'><div style='max-height:100%'><canvas width='200' height='200' style='max-height:100%'></canvas></div></div>");
        Assert.Equal(100, m["0/1/0/0"].Width, 6);

        // The width attribute of an svg is a presentational hint (SVG 2 section 8.2), so it is a CSS width and the ratio does not change it.
        m = Lay("<div style='display:flex;flex-direction:column;width:100px;height:100px;align-items:center'><div style='max-height:100%'><svg width='200' height='200' style='max-height:100%'></svg></div></div>");
        Assert.Equal(200, m["0/1/0/0"].Width, 6);
    }

    // CSS Tables 3 §3.6: a cell with a percentage height in a one-row table of specified height is as tall as that row, so a percentage
    // height inside it resolves against the row.
    [Fact]
    public void PercentHeightInsideACellOfASpecifiedHeightTableResolves()
    {
        var m = Lay("<div style='display:table;width:min-content;height:100px'><div style='display:table-cell;height:100%'><canvas width='10' height='4' style='height:40%;vertical-align:top'></canvas></div></div>");
        Assert.Equal(40, m["0/1/0/0/0"].Height, 6);
    }
}
