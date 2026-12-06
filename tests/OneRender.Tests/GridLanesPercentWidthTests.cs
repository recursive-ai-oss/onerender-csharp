using OneRender.Interaction;
using OneRender.TestSupport;
using Xunit;

namespace OneRender.Tests;

/// <summary>Grid 3 section 6: in row lanes a percentage width resolves against the container's content box, also for an orthogonal item whose width is its block size.</summary>
public class GridLanesPercentWidthTests
{
    [Theory]
    [InlineData("horizontal-tb")]
    [InlineData("vertical-rl")]
    public void MaxWidthWithAPercentageCalcIsBoundByTheContainerWidth(string mode)
    {
        InteractivePage p = Ix.Page("<!DOCTYPE html><style>body{margin:0}.g{box-sizing:content-box;display:grid-lanes;grid-template-rows:3px auto 4px;width:10px;height:10px;place-items:start}"
            + ".i{writing-mode:" + mode + ";max-width:calc(2px + 100%)}.c{width:30px;height:30px}</style><div class=g><div class=i id=i><div class=c></div></div></div>", 800, 600);
        Layout.Rect r = p.Layout.GetBoundingClientRect(Ix.Id(p, "i"));
        Assert.Equal(12, r.Width, 2);
    }
}
