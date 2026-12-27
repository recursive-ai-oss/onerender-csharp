using OneRender.Interaction;
using OneRender.TestSupport;
using Xunit;

namespace OneRender.Tests;

/// <summary>CSS Box Alignment 3 section 7.1: <c>align-content</c> of a block container, also inside columns.</summary>
public class BlockAlignContentColumnTests
{
    [Theory]
    [InlineData("center", 40, 15)]
    [InlineData("last baseline", 40, 30)]
    [InlineData("end", 5, 0)]
    public void TheContentIsAligned(string align, double height, double top)
    {
        InteractivePage p = Ix.Page("<div style='columns:2'><div style='break-inside:avoid;display:flow-root;height:" + (height + 10) + "px'>"
            + "<div style='display:flow-root;height:" + height + "px;align-content:" + align + "'><div id=t style='height:10px'></div></div></div></div>", 600, 600);
        Assert.Equal(top, p.Layout.GetBoundingClientRect(Ix.Id(p, "t")).Y);
    }
}
