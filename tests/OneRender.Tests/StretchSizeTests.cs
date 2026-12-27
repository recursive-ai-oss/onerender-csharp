using OneRender.Interaction;
using OneRender.TestSupport;
using Xunit;

namespace OneRender.Tests;

/// <summary>CSS Sizing 4 section 4.2: what a stretch size fills, and the area of a positioned child of a grid (Grid 2 section 9.4).</summary>
public class StretchSizeTests
{
    [Theory]
    [InlineData("height:50px", "<input id=t style='height:stretch;margin:2px 0 3px'>", 45, false)]
    [InlineData("width:100px;position:relative", "<div id=t style='position:absolute;width:0;min-width:stretch;left:10px;height:5px'></div>", 90, true)]
    [InlineData("display:flex;flex-flow:row wrap;width:100px", "<div id=t style='height:stretch;margin:2px 0 3px'></div><div style='height:60px;width:10px'></div>", 55, false)]
    [InlineData("display:grid;grid-template-columns:40px 40px;gap:10px;position:relative", "<div id=t style='position:absolute;grid-column:1/2;width:100%;height:5px'></div>", 40, true)]
    public void TheSizeFillsWhatIsLeft(string container, string child, double size, bool width)
    {
        InteractivePage p = Ix.Page("<div style='" + container + "'>" + child + "</div>", 600, 600);
        var box = p.Layout.GetBoundingClientRect(Ix.Id(p, "t"));
        Assert.Equal(size, width ? box.Width : box.Height);
    }
}
