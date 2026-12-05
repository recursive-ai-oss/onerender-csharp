using OneRender.Layout;
using OneRender.Style;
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

    [Fact]
    public void APopoverIsAnchoredToItsInvoker()
    {
        PositioningTests.Lay l = PositioningTests.Run(
            "<button id=inv popovertarget=pop style='position:absolute;left:100px;top:50px;width:60px;height:40px;margin:0;padding:0;border:0'></button>" +
            "<div id=pop popover style='position:absolute;inset:auto;margin:0;padding:0;border:0;width:20px;height:10px;position-area:bottom right'></div>",
            "[popover]{display:block !important}");
        Assert.Equal(160, l["pop"].X);
        Assert.Equal(90, l["pop"].Y);
    }

    [Fact]
    public void AnchorPropertiesReadBackAsComputedText()
    {
        PositioningTests.Lay l = PositioningTests.Run("<div id=t style='anchor-name:--a, --b;position-area:top span-all;position-try-fallbacks:flip-block, --x;position-visibility:no-overflow'></div>");
        ComputedValues v = l.P.Boxes.PrincipalBox(l.P.Styled.FindBySource(l.P.Document.GetElementById("t").Index)).Values;
        Assert.Equal("--a, --b", ComputedValueText.Get(PropertyId.AnchorName, in v));
        Assert.Equal("flip-block, --x", ComputedValueText.Get(PropertyId.PositionTryFallbacks, in v));
        Assert.Equal("no-overflow", ComputedValueText.Get(PropertyId.PositionVisibility, in v));
        Assert.Equal("top span-all", ComputedValueText.Get(PropertyId.PositionArea, in v));
    }
}
