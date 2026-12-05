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

    [Fact]
    public void ATransformedAnchorIsMeasuredByItsTransformedBoundingBox()
    {
        // Anchor Positioning 1 §2.2: the anchor is the bounding box of its transformed border box, in the positioned box's containing block.
        PositioningTests.Lay l = PositioningTests.Run(
            "<div style='padding-left:200px;padding-top:100px'>" +
            "<div style='width:50px;height:25px;transform:translate(-200px,-100px) scale(2);transform-origin:0 0;anchor-name:--a'></div>" +
            "<div id=t style='position:absolute;position-anchor:--a;position-area:bottom center;width:anchor-size(width);height:10px'></div></div>");
        Assert.Equal(new Rect(0, 50, 100, 10), l["t"]);
    }

    [Fact]
    public void AnAnchorInsideANestedPositionedBoxIsFoundWhateverTheQueueOrder()
    {
        // Anchor Positioning 1 §2.3: the anchor is laid out before the box that uses it, so a positioned box holding it is placed first.
        PositioningTests.Lay l = PositioningTests.Run(
            "<div style='position:fixed;left:30px;top:20px'><div style='position:fixed;left:40px;top:25px'>" +
            "<div style='anchor-name:--a;width:100px;height:70px'></div></div></div>" +
            "<div id=t style='position:fixed;position-anchor:--a;left:0;top:0;width:anchor-size(width);height:anchor-size(height)'></div>");
        Assert.Equal(new Rect(0, 0, 100, 70), l["t"]);
    }

    [Fact]
    public void ABoxTooWideForItsAreaShiftsToStayInsideTheContainingBlock()
    {
        // Box Alignment 3 §4.4.1.2: it covers the inset-modified containing block and stays within the original containing block.
        PositioningTests.Lay l = PositioningTests.Run(
            "<div style='position:relative;width:200px;height:100px'>" +
            "<div style='anchor-name:--a;position:absolute;left:150px;top:0;width:40px;height:20px'></div>" +
            "<div id=t style='position:absolute;position-anchor:--a;position-area:bottom right;width:100px;height:10px'></div></div>");
        Assert.Equal(100, l["t"].X);
    }

    [Fact]
    public void SafeNormalIsAValidSelfAlignment()
    {
        PositioningTests.Lay l = PositioningTests.Run("<div id=t style='place-self:safe normal'></div>");
        ComputedValues v = l.P.Boxes.PrincipalBox(l.P.Styled.FindBySource(l.P.Document.GetElementById("t").Index)).Values;
        Assert.Equal(AlignOverflowKind.Safe, v.AlignSelfOverflow);
    }

    [Fact]
    public void RelayoutOfAnchoredBoxesAllocatesNothingAndRepeatsTheResult()
    {
        // Anchors under a transform, a position area and anchor-size(), none with fallbacks, as a steady-state frame of an anchored page.
        PositioningTests.Lay l = PositioningTests.Run(
            "<div style='position:relative;width:300px;height:200px'><div style='transform:scale(2);transform-origin:0 0;width:30px;height:20px'>" +
            "<div style='anchor-name:--a;width:30px;height:20px'></div></div>" +
            "<div style='position:absolute;position-anchor:--a;position-area:bottom right;width:anchor-size(width);height:10px'></div>" +
            "<div style='position:absolute;position-anchor:--a;position-area:top;place-self:anchor-center;width:20px;height:10px'></div></div>");
        var input = new LayoutInput(800, 600, OneRender.Image.FontProviders.ForCurrentThread());
        string dump = l.F.Dump();
        TestSupport.Allocation.AssertZero(() => l.Engine.Layout(l.P.Boxes, input, l.F), "relayout of anchored boxes");
        Assert.Equal(dump, l.F.Dump());
    }
}
