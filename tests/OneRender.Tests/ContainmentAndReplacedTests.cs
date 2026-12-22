using System;
using OneRender.Layout;
using OneRender.Style;
using OneRender.Tests.Support;
using OneRender.Tree;
using Xunit;

namespace OneRender.Tests;

/// <summary>Layout rules of CSS Containment, CSS Overflow 3 §2.2, Flexbox §9.8 and HTML §15.4 that real pages depend on.</summary>
public class ContainmentAndReplacedTests
{
    private sealed class ImageOf(double w, double h) : IResourceResolver
    {
        public bool TryGetNaturalSize(ReplacedKind kind, ReadOnlySpan<char> source, out double width, out double height)
        {
            width = w;
            height = h;
            return source.StartsWith("ok", StringComparison.Ordinal);
        }
    }

    [Fact]
    public void ASizeContainedSvgIsAsTallAsItsPaddingAlone()
    {
        // CSS Containment 2 section 3.1: the natural size of the replaced content is zero, and it has no natural ratio, so the viewBox gives no height.
        FlexLayoutTests.Lay l = FlexLayoutTests.Run("<svg id=a width=100 viewBox='0 0 50 50' style='display:block;padding:50px 0;contain:size'><rect width=50 height=50 /></svg>");
        Assert.Equal(100, l["a"].Width, 6);
        Assert.Equal(100, l["a"].Height, 6);
    }

    [Fact]
    public void AnAspectRatioFromWidthAndHeightAttributesSurvivesSizeContainment()
    {
        // The attributes' ratio is a preferred ratio, not the image's natural one, so contain: size does not drop it.
        FlexLayoutTests.Lay l = FlexLayoutTests.Run("<img id=a src=ok.png width=60 height=60 style='display:block;width:100px;height:auto;contain:size'>", images: new ImageOf(10, 10));
        Assert.Equal(100, l["a"].Width, 6);
        Assert.Equal(100, l["a"].Height, 6);
    }

    [Fact]
    public void ASizeContainerIsSizedAsIfEmpty()
    {
        // CSS Containment 3 section 3.1: container-type: size applies size, layout and style containment, so the child does not give the ratio box its height.
        FlexLayoutTests.Lay l = FlexLayoutTests.Run("<div id=a style='container-type:size;aspect-ratio:1;width:100px'><div style='height:200px'></div></div>");
        Assert.Equal(100, l["a"].Height, 6);
    }

    [Fact]
    public void AnInlineSizeContainerFloatsAtZeroWidth()
    {
        FlexLayoutTests.Lay l = FlexLayoutTests.Run("<div id=a style='float:left;container-type:inline-size'><div style='width:150px;height:20px'></div></div>");
        Assert.Equal(0, l["a"].Width, 6);
        Assert.Equal(20, l["a"].Height, 6);
    }

    [Fact]
    public void AFormattingContextBoxBesideAnAdjoiningFloatCollapsesItsMarginWithTheParentsAndMovesTheFloat()
    {
        // CSS2 section 9.5.1 rule 4 and 8.3.1: the box fits beside the float, so the float stays adjoining and the margin collapses through.
        FlexLayoutTests.Lay l = FlexLayoutTests.Run("<div id=p style='margin-top:8px'><div id=f style='float:left;width:10px;height:50px'></div><div id=a style='contain:paint;margin:10px;width:50px;height:50px'></div></div>");
        Assert.Equal("10,10,10", l["p"].Y + "," + l["f"].Y + "," + l["a"].Y);
        // Only the border box keeps off the float: it starts at the float's right edge, the box's own margin lies under it.
        Assert.Equal(10, l["a"].X, 6);
    }

    [Fact]
    public void LayoutContainmentIsAnIndependentFormattingContext()
    {
        // CSS Containment 2 §3.2: the child's top margin stays inside the box instead of collapsing through it.
        FlexLayoutTests.Lay l = FlexLayoutTests.Run("<div id=a style='contain:layout'><div id=b style='margin-top:10px;height:30px'></div></div>");
        Assert.Equal(0, l["a"].Y, 6);
        Assert.Equal(40, l["a"].Height, 6);
        Assert.Equal(10, l["b"].Y, 6);
    }

    [Fact]
    public void LayoutContainmentIsTheContainingBlockOfAbsoluteBoxes()
    {
        FlexLayoutTests.Lay l = FlexLayoutTests.Run("<div style='height:50px'></div><div id=a style='contain:layout;width:100px;height:60px'><div id=b style='position:absolute;left:3px;top:3px;width:10px;height:10px'></div></div>");
        Assert.Equal(new Rect(3, 53, 10, 10), l["b"]);
    }

    [Fact]
    public void InlineSizeContainmentSizesTheInlineAxisAsIfEmpty()
    {
        FlexLayoutTests.Lay l = FlexLayoutTests.Run("<div id=a style='float:left;contain:inline-size'><div style='width:150px;height:20px'></div></div>");
        Assert.Equal(0, l["a"].Width, 6);
        Assert.Equal(20, l["a"].Height, 6);
    }

    [Fact]
    public void AFloatBelowItsBlockMakesTheBlocksScrollWidthAndHeightReachIt()
    {
        // CSS Overflow 3 §2.2: the float's border box is overflow of the block that is its containing block.
        FlexLayoutTests.Lay l = FlexLayoutTests.Run("<div id=a style='height:20px'><div style='float:left;width:30px;height:50px'></div></div>");
        Rect o = l.Frag("a").ScrollableOverflow;
        Assert.Equal(50, o.Bottom, 6);
    }

    [Fact]
    public void ABrokenImageWithEmptyAltThatIsAFlexItemKeepsOnlyTheSizesItWasGiven()
    {
        FlexLayoutTests.Lay l = FlexLayoutTests.Run("<div style='display:flex;align-items:flex-start'><img id=a src=missing.png alt='' style='width:50px'><img id=b src=missing.png alt='' width=40 height=30></div>", images: new ImageOf(10, 10));
        Assert.Equal(50, l["a"].Width, 6);
        Assert.Equal(0, l["a"].Height, 6);
        Assert.Equal(40, l["b"].Width, 6);
        Assert.Equal(30, l["b"].Height, 6);
    }

    [Fact]
    public void AnImageTheHostSaysIsZeroByZeroTakesNoRoom()
    {
        FlexLayoutTests.Lay l = FlexLayoutTests.Run("<div style='display:flex;align-items:flex-start'><img id=a src=ok.png alt=cover><img id=b src=ok.png width=40 height=30></div>", images: new ImageOf(0, 0));
        Assert.Equal(0, l["a"].Width, 6);
        Assert.Equal(0, l["a"].Height, 6);
        Assert.Equal(40, l["b"].Width, 6);
    }

    [Fact]
    public void AStretchedReplacedFlexItemTakesItsMainSizeFromTheNaturalRatio()
    {
        // Flexbox §9.8: the stretched cross size is definite, so the ratio carries it to the flex base size.
        FlexLayoutTests.Lay l = FlexLayoutTests.Run("<div style='display:flex;width:300px;height:80px'><img id=a src=ok.png></div>", images: new ImageOf(40, 20));
        Assert.Equal(160, l["a"].Width, 6);
        Assert.Equal(80, l["a"].Height, 6);
    }

    [Fact]
    public void AReplacedFlexItemInAnAbsolutelyPositionedContainerSizedByInsetsMatchesOneWithAnExplicitHeight()
    {
        // Flexbox §9.8 and CSS Position 3 §6.4: insets make the container's height definite, so the stretched item's ratio gives the same size either way.
        FlexLayoutTests.Lay l = FlexLayoutTests.Run("<div style='position:relative;height:200px'><div style='display:flex;position:absolute;top:0;bottom:0'><img id=a src=ok.png style='display:block'></div></div><div style='position:relative;height:200px'><div style='display:flex;height:200px'><img id=b src=ok.png style='display:block'></div></div>", images: new ImageOf(1, 1));
        Assert.Equal(l["b"].Width, l["a"].Width, 6);
        Assert.Equal(l["b"].Height, l["a"].Height, 6);
    }

    [Fact]
    public void AudioWithControlsIsA300By54BoxAndWithoutControlsOrEmbedWithoutSrcRendersNothing()
    {
        // HTML §15.4: audio with controls is a control strip; audio without controls and embed without an address are not rendered.
        FlexLayoutTests.Lay l = FlexLayoutTests.Run("<div style='display:flex;flex-direction:column;align-items:flex-start'><audio id=a controls></audio><div id=b style='display:flex'><audio></audio><embed></div></div>");
        Assert.Equal(300, l["a"].Width, 6);
        Assert.Equal(54, l["a"].Height, 6);
        Assert.Equal(0, l["b"].Height, 6);
    }

    [Fact]
    public void DetailsWithoutASummaryShowsADefaultSummaryBox()
    {
        // HTML §15.5.4: a details element with no summary child renders a user agent summary.
        Pipeline p = Pipeline.FromHtml("<details id=d></details>");
        StyledNode d = p.Styled.FindBySource(p.Document.GetElementById("d").Index);
        Assert.True(d.FirstChild.Index >= 0);
    }

    [Fact]
    public void InlineSizeContainmentDoesNotApplyToATable()
    {
        // CSS Containment 3 §4: inline-size containment does not apply to a table, which keeps its content width.
        FlexLayoutTests.Lay l = FlexLayoutTests.Run("<div style='width:200px'><div id=t style='display:table;contain:inline-size'><div style='width:100px;height:10px'></div></div></div>");
        Assert.Equal(100, l["t"].Width, 6);
    }

    [Fact]
    public void ACanvasIsReplacedUnlessScriptingIsDisabledWhenItsFallbackContentShows()
    {
        const string Html = "<canvas id=c width=80 height=40><i id=f style='display:block;width:10px;height:10px'></i></canvas>";
        FlexLayoutTests.Lay on = FlexLayoutTests.Run(Html, "body{display:flex}");
        Assert.Equal(80, on["c"].Width, 6);
        Assert.Equal(40, on["c"].Height, 6);
        // HTML §15.4.2: with scripting disabled a canvas is an unknown inline element and its content is shown.
        FlexLayoutTests.Lay off = FlexLayoutTests.Run(Html, "body{display:flex}", scripting: false);
        Assert.Equal(10, off["f"].Width, 6);
        Assert.Equal(10, off["f"].Height, 6);
    }
}
