using OneRender.Layout;
using Xunit;

namespace OneRender.Tests;

/// <summary>
/// Small pages for sizing and grid rules that were wrong once: aspect-ratio transferring a definite height to an auto width
/// (CSS Sizing 4 §5.1), size containment with <c>contain-intrinsic-size</c> (§6), static positions inside the grid area (Grid 2 §10.2),
/// collapsed <c>auto-fit</c> tracks under content distribution (Grid 2 §7.2.3.2) and <c>align-self: auto</c> (Box Alignment 3 §6.2).
/// </summary>
public class GridSizingRegressionTests
{
    private static ElementBox[] Lay(string body) =>
        [.. GeometryProbe.LayOut(
            "<!DOCTYPE html><html><head><style>body{margin:0;font:16px/20px Arial,sans-serif}</style></head><body>" + body + "</body></html>",
            null, null, 800, 600, OneRender.Image.FontProviders.CreateDefault())];

    private static ElementBox At(ElementBox[] boxes, string path)
    {
        foreach (ElementBox b in boxes)
        {
            if (b.Path == path)
            {
                return b;
            }
        }

        throw new Xunit.Sdk.XunitException("no box at " + path);
    }

    [Fact]
    public void AnAutoWidthFollowsADefiniteHeightThroughTheAspectRatio()
    {
        ElementBox[] b = Lay("<div style='height:100px;aspect-ratio:1/1'></div><div style='height:40px;aspect-ratio:auto 4/1;padding:0 10px'></div>");
        Assert.Equal(100, At(b, "0/1/0").Width);
        // CSS Sizing 4 §4.1: with `auto`, ratio calculations work with the content box: 40 * 4 plus the padding.
        Assert.Equal(180, At(b, "0/1/1").Width);
    }

    [Fact]
    public void AbsolutelyPositionedGridChildrenWithAutoInsetsSitInTheirGridArea()
    {
        ElementBox[] b = Lay("<div style='position:relative;display:grid;grid:150px 100px/200px 300px;width:500px'><div style='position:absolute;grid-area:2/2;width:10px;height:10px'></div></div>");
        ElementBox a = At(b, "0/1/0/0");
        Assert.Equal(200, a.X);
        Assert.Equal(150, a.Y);
    }

    [Fact]
    public void SizeContainmentReplacesTheContentSizeByContainIntrinsicSize()
    {
        ElementBox[] b = Lay("<div style='width:max-content;contain:size;contain-intrinsic-size:111px 222px'>some text that would be wider</div>");
        Assert.Equal(111, At(b, "0/1/0").Width);
        Assert.Equal(222, At(b, "0/1/0").Height);
    }

    [Fact]
    public void CollapsedAutoFitTracksTakeNoRoomWhenSpaceIsDistributed()
    {
        ElementBox[] b = Lay(
            "<div style='display:grid;width:200px;height:200px;grid-template-columns:repeat(auto-fit,20px);grid-template-rows:repeat(auto-fit,20px);gap:10px;justify-content:space-evenly;align-content:space-evenly'>"
            + "<div style='grid-area:1/1'></div><div style='grid-area:2/2'></div></div>");
        Assert.Equal(50, At(b, "0/1/0/0").X);
        Assert.Equal(130, At(b, "0/1/0/1").X);
    }

    [Fact]
    public void AlignSelfAutoDefersToTheContainersAlignItems()
    {
        ElementBox[] b = Lay("<div style='display:grid;height:100px;align-items:end'><div style='align-self:auto;height:10px'></div></div>");
        Assert.Equal(90, At(b, "0/1/0/0").Y);
    }
}
