using OneRender.Layout;
using Xunit;

namespace OneRender.Tests;

/// <summary>CSS Anchor Positioning 1: anchor(), anchor-size(), position-area, fallbacks and position-visibility.</summary>
public class AnchorPositioningTests
{
    private const string Anchor = "<div id=anc style='anchor-name:--a;position:absolute;left:100px;top:50px;width:60px;height:40px'></div>";

    [Fact(Skip = "OneHtml's typed inset parsing rejects anchor() at parse time, so the declaration never reaches the engine")]
    public void AnchorFunctionsPlaceTheBoxAgainstTheAnchorEdges()
    {
        PositioningTests.Lay l = PositioningTests.Run(Anchor + "<div id=t style='position:absolute;position-anchor:--a;left:anchor(right);bottom:anchor(top);width:20px;height:10px'></div>");
        Assert.Equal(new Rect(160, 40, 20, 10), l["t"]);
    }

    [Fact]
    public void AnchorSizeSizesTheBoxFromTheAnchor()
    {
        PositioningTests.Lay l = PositioningTests.Run(Anchor + "<div id=t style='position:absolute;position-anchor:--a;left:0;top:0;width:anchor-size(width);height:calc(anchor-size(height) + 5px)'></div>");
        Assert.Equal(new Rect(0, 0, 60, 45), l["t"]);
    }

    [Fact]
    public void PositionAreaPlacesTheBoxInTheSelectedGridCell()
    {
        PositioningTests.Lay l = PositioningTests.Run(Anchor + "<div id=t style='position:absolute;position-anchor:--a;position-area:top right;width:20px;height:10px'></div>");
        Assert.Equal(160, l["t"].X);
        Assert.Equal(40, l["t"].Y);
    }

    [Fact]
    public void FallbackIsUsedWhenTheFirstOptionOverflows()
    {
        PositioningTests.Lay l = PositioningTests.Run(Anchor + "<div id=t style='position:absolute;position-anchor:--a;position-area:left;position-try-fallbacks:flip-inline;width:150px;height:10px'></div>");
        Assert.Equal(160, l["t"].X);
    }

    [Fact]
    public void PositionVisibilityHidesAnOverflowingBox()
    {
        PositioningTests.Lay l = PositioningTests.Run("<div id=t style='position:absolute;position-visibility:no-overflow;left:0;top:0;width:900px;height:10px'></div>");
        Assert.True((l.Frag("t").Traits & FragmentTraits.Hidden) != 0);
    }
}
