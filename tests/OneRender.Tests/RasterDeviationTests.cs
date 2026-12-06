using OneRender.Image;
using Xunit;

namespace OneRender.Tests;

/// <summary>
/// Small pixel checks for paint and sizing rules found by reftests: calc-size(), table layer painting, image(color) and
/// single-stop gradients.
/// </summary>
public class RasterDeviationTests
{
    private static RgbaImage Render(string body, int w = 160, int h = 120) =>
        HtmlRender.ToImage("<!DOCTYPE html><html><body style='margin:0'>" + body, new HtmlRenderOptions { Width = w, Height = h });

    private static string Px(RgbaImage img, int x, int y)
    {
        int o = ((y * img.Width) + x) * 4;
        return img.Pixels[o] + "," + img.Pixels[o + 1] + "," + img.Pixels[o + 2];
    }

    private static void AssertColor(RgbaImage img, int x, int y, string expected) =>
        Assert.Equal(expected, Px(img, x, y));

    [Fact]
    public void CalcSizeOnWidthSubstitutesTheIntrinsicSize()
    {
        // Values 2 section on calc-size(): `size` is the fit-content width (40px of content) and the result adds 20px.
        RgbaImage img = Render(
            "<div style='float:left;background:red;width:calc-size(fit-content, size + 20px)'><div style='width:40px;height:10px'></div></div>");
        AssertColor(img, 55, 5, "255,0,0");
        AssertColor(img, 65, 5, "255,255,255");
    }

    [Fact]
    public void CalcSizeOnHeightUsesTheContentHeight()
    {
        RgbaImage img = Render(
            "<div style='background:red;width:50px;height:calc-size(auto, size * 2)'><div style='height:20px'></div></div>");
        AssertColor(img, 10, 35, "255,0,0");
        AssertColor(img, 10, 45, "255,255,255");
    }

    [Fact]
    public void TableBackgroundExcludesTheCaption()
    {
        // CSS2 section 17.5.1: the table's background paints the table box, which does not include its captions.
        RgbaImage img = Render(
            "<table style='background:lime;border-spacing:0'><caption style='height:20px'></caption>"
            + "<tr><td style='width:50px;height:50px;padding:0'></td></tr></table>");
        AssertColor(img, 10, 10, "255,255,255");
        AssertColor(img, 10, 40, "0,255,0");
    }

    [Fact]
    public void TableBorderSurroundsTheGridAndNotTheCaptions()
    {
        // CSS Tables 3 section 2: the captions sit in the wrapper outside the table's border, so the border starts below a top caption.
        RgbaImage img = Render(
            "<table style='border:10px solid blue;border-spacing:0'><caption style='height:20px;background:white'></caption>"
            + "<tr><td style='width:50px;height:50px;padding:0'></td></tr></table>");
        AssertColor(img, 30, 5, "255,255,255");
        AssertColor(img, 30, 25, "0,0,255");
    }

    [Fact]
    public void ColumnBackgroundCoversASpanningCellThatStartsInIt()
    {
        // CSS2 section 17.5.1 layer 3: a column's background fills the cells of the column, and a spanning cell starts in the first one.
        RgbaImage img = Render(
            "<table style='border-spacing:1px 0'><colgroup><col style='background:red;width:50px'><col style='width:50px'></colgroup>"
            + "<tr><td colspan='2' style='padding:0;height:20px'></td></tr></table>");
        AssertColor(img, 25, 10, "255,0,0");
        AssertColor(img, 75, 10, "255,0,0");
    }

    [Fact]
    public void CollapsedBordersPaintOverCellBackgrounds()
    {
        // CSS2 section 17.6.2: collapsed borders are painted above the cell backgrounds, and half of each lies inside the cell box.
        RgbaImage img = Render(
            "<table style='border-collapse:collapse'><tr><td style='background:lime;border:10px solid blue;width:40px;height:40px;padding:0'></td></tr></table>");
        AssertColor(img, 25, 5, "0,0,255");
        AssertColor(img, 40, 40, "0,255,0");
    }

    [Fact]
    public void ImageFunctionWithAColorIsAnImage()
    {
        // CSS Images 4 section 2.2: image(<color>) is a solid-colour image.
        RgbaImage img = Render("<div style='width:50px;height:50px;background-image:image(lime)'></div>");
        AssertColor(img, 25, 25, "0,255,0");
    }

    [Fact]
    public void SingleStopGradientIsASolidColor()
    {
        // CSS Images 3 section 3.4.3: a gradient with one colour stop fills with that colour.
        RgbaImage img = Render("<div style='width:50px;height:50px;background-image:linear-gradient(lime)'></div>");
        AssertColor(img, 5, 5, "0,255,0");
        AssertColor(img, 45, 45, "0,255,0");
    }

    [Fact]
    public void BorderAreaClipShowsTheLayersOnlyUnderTheBorder()
    {
        // Backgrounds 4 section 3.7: border-area is the border box without the padding box, for the colour and for image layers.
        RgbaImage img = Render(
            "<div style='box-sizing:border-box;width:100px;height:100px;border:20px solid transparent;background-clip:border-area;"
            + "background-color:red;background-image:linear-gradient(lime,lime)'></div>");
        AssertColor(img, 10, 50, "0,255,0");
        AssertColor(img, 50, 50, "255,255,255");
        AssertColor(img, 50, 90, "0,255,0");
    }

    [Fact]
    public void NestedRotatedPlanesWithABlendedChildLeaveNoFringe()
    {
        // Three rotations that cancel out: the blended red child over lime stays lime, so red anywhere is the coverage fringe c(1 - c) of
        // blending along an antialiased clip edge. The rotated elements composite in nested planes (Transforms 1 section 6, Compositing 1
        // section 3); the child's own blend still sees the lime behind it inside its parent's plane.
        RgbaImage img = Render(
            "<div style='position:absolute;left:0;top:0;width:160px;height:120px;background:black'></div>"
            + "<div style='position:absolute;left:60px;top:20px;width:100px;height:100px;background:lime;overflow:hidden;transform:rotate(30deg)'>"
            + "<div style='width:100px;height:100px;background:lime;overflow:hidden;transform:rotate(20deg)'>"
            + "<div style='width:100px;height:100px;background:red;transform:rotate(-50deg);mix-blend-mode:overlay;will-change:transform'></div></div></div>");
        int max = 0;
        for (int i = 0; i < img.Width * img.Height; i++)
        {
            max = Math.Max(max, img.Pixels[i * 4]);
        }

        Assert.True(max <= 2, "red fringe " + max);
    }

    [Fact]
    public void ElementsOwnBlendModeStillSeesTheBackdropWhenRotated()
    {
        // The element's own mix-blend-mode blends with the page behind it, so a rotated multiply of yellow over red is red.
        RgbaImage img = Render(
            "<div style='position:absolute;left:0;top:0;width:160px;height:120px;background:red'></div>"
            + "<div style='position:absolute;left:40px;top:30px;width:60px;height:60px;background:yellow;transform:rotate(30deg);mix-blend-mode:multiply'>"
            + "<div style='width:10px;height:10px;background:lime'></div></div>");
        AssertColor(img, 70, 60, "255,0,0");
    }

    [Fact]
    public void BorderShapeContentClipMeetsTheBorderRingExactly()
    {
        // Borders 4 section 3.9.4: the content of a shaped box is clipped to the inner edge of its border. The ring is a rounded-rectangle
        // border, so the clip is the same curve. Where both edges are antialiased the ring's white-backed gray shows through at the clip's
        // coverage, at most c(1 - c) of white, 64 of 255 at half coverage; a clip a little off the ring's edge adds to that (74 before).
        RgbaImage img = Render(
            "<div style='margin:20px;width:100px;height:100px;border:10px solid black;border-shape:circle(50%);overflow:hidden'>"
            + "<div style='width:100%;height:100%;background:lime'></div></div>", 160, 160);
        int max = 0;
        for (int i = 0; i < img.Width * img.Height; i++)
        {
            int r = img.Pixels[i * 4], g = img.Pixels[(i * 4) + 1];
            if (g > r)
            {
                max = Math.Max(max, r);
            }
        }

        Assert.True(max <= 66, "fringe " + max);
    }

    [Fact]
    public void CalcSizeGivesAFlexColumnItsMainSizeAfterLineBreaking()
    {
        // Flexbox section 9.2: lines break against the indefinite size; the calc-size() result (100px, from min(size, 100px) with a 120px
        // content size) is then the size the two 60px items shrink into, so they end at 100px and not at 120px.
        RgbaImage img = Render(
            "<div style='display:flex;flex-direction:column;flex-wrap:wrap;width:100px;height:calc-size(auto, min(size, 100px));background:red'>"
            + "<div style='width:100px;height:60px;background:lime'></div><div style='width:100px;height:60px;background:lime'></div></div>");
        AssertColor(img, 50, 95, "0,255,0");
        AssertColor(img, 50, 105, "255,255,255");
    }

    [Fact]
    public void CalcSizeScalesItsLengthsByTheEffectiveZoom()
    {
        // CSS Viewport 1 section 4: with zoom 2 the 40px child is 80px wide and the calculation's own 10px is 20px, so the box is 100px.
        RgbaImage img = Render(
            "<div style='zoom:2;float:left;background:red;width:calc-size(fit-content, size + 10px)'><div style='width:40px;height:10px'></div></div>");
        AssertColor(img, 95, 5, "255,0,0");
        AssertColor(img, 105, 5, "255,255,255");
    }

    [Fact]
    public void BorderAreaClipFollowsTheStripesOfADoubleBorder()
    {
        // Backgrounds 4 section 3.7: the border area is where the border is drawn, so the gap of a double border shows nothing.
        RgbaImage img = Render(
            "<div style='box-sizing:border-box;width:100px;height:100px;border:30px double transparent;background:lime;background-clip:border-area'></div>");
        AssertColor(img, 5, 50, "0,255,0");
        AssertColor(img, 15, 50, "255,255,255");
        AssertColor(img, 25, 50, "0,255,0");
        AssertColor(img, 50, 50, "255,255,255");
    }

    [Fact]
    public void BorderAreaTextIsTheUnionOfTheBorderAndTheText()
    {
        RgbaImage img = Render(
            "<div style='box-sizing:border-box;width:100px;height:60px;border:10px solid transparent;color:transparent;background:lime;background-clip:border-area text'></div>");
        AssertColor(img, 5, 30, "0,255,0");
        AssertColor(img, 50, 30, "255,255,255");
    }

    [Fact]
    public void PlanesOfAPreserve3dContextPaintBackToFront()
    {
        // Transforms 2 section 8: the blue sibling is 20px behind the plane of the red box, so red covers it where they overlap although the
        // sibling comes later in the document.
        RgbaImage img = Render(
            "<style>div{position:absolute;width:60px;height:60px;left:0;top:0}</style>"
            + "<div style='transform-style:preserve-3d'><div style='background:red'></div>"
            + "<div style='background:blue;transform:translate3d(30px,30px,-20px)'></div></div>");
        AssertColor(img, 40, 40, "255,0,0");
        AssertColor(img, 75, 75, "0,0,255");
    }

    [Fact]
    public void FilterNamingAFilterInADataAddressBlurs()
    {
        // Filter Effects 1 section 4.2: url() may name a <filter> in another document, here one given as a data address.
        RgbaImage img = Render(
            "<div style=\"margin:20px;width:50px;height:50px;background:lime;filter:url(&quot;data:image/svg+xml;utf8,<svg xmlns='http://www.w3.org/2000/svg'>"
            + "<filter id='b'><feGaussianBlur stdDeviation='4' /></filter></svg>#b&quot;)\"></div>");
        string edge = Px(img, 69, 45);
        Assert.NotEqual("0,255,0", edge);
        Assert.True(img.Pixels[((45 * img.Width) + 45) * 4 + 1] > 250, "centre " + Px(img, 45, 45));
    }

    [Fact]
    public void MinHeightCalculationCountsPercentagesAsZeroInAnAutoHeightContainer()
    {
        // CSS2 section 10.7: the percentage has nothing to refer to, so calc(25px + 50%) is 25px.
        RgbaImage img = Render("<div style='width:50px'><div style='background:red;min-height:calc(25px + 50%)'></div></div>");
        AssertColor(img, 10, 20, "255,0,0");
        AssertColor(img, 10, 30, "255,255,255");
    }

    [Fact]
    public void LightDarkPicksAnImageByTheColorScheme()
    {
        // CSS Color 5 section 4: light-dark() also takes images.
        RgbaImage img = Render(
            "<style>div{width:40px;height:40px;background-image:light-dark(linear-gradient(lime), linear-gradient(red))}</style>"
            + "<div style='color-scheme:light'></div><div style='color-scheme:dark'></div>");
        AssertColor(img, 20, 20, "0,255,0");
        AssertColor(img, 20, 60, "255,0,0");
    }

    [Fact]
    public void CoverScalesAgainstAZeroWidthPositioningArea()
    {
        // CSS Backgrounds 3 section 3.9: with a zero-width content box the height decides the cover scale, and the border box clips the image.
        RgbaImage img = Render(
            "<div style=\"height:50px;width:0;padding-right:50px;background-origin:content-box;background-repeat:no-repeat;background-size:cover;"
            + "background-image:url('data:image/svg+xml,<svg xmlns=%22http://www.w3.org/2000/svg%22 width=%2210%22 height=%2210%22><rect width=%2210%22 height=%2210%22 fill=%22lime%22/></svg>')\"></div>");
        AssertColor(img, 25, 25, "0,255,0");
    }

    [Fact]
    public void BorderImageDrawsWithoutABorder()
    {
        // CSS Backgrounds 3 section 6.2: the border image area exists whatever the border style and width, here outside a box with none.
        RgbaImage img = Render(
            "<div style='margin:20px;width:40px;height:40px;border-style:none;border-image-source:linear-gradient(lime,lime);"
            + "border-image-slice:1;border-image-width:10px;border-image-outset:10px'></div>");
        AssertColor(img, 15, 40, "0,255,0");
        AssertColor(img, 40, 40, "255,255,255");
    }

    [Fact]
    public void CalcSizeFlexBasisOfARowItemRunsOnItsContentWidth()
    {
        // Values 5 calc-size() on flex-basis: auto is the item's width, or its content when that is auto (40px here), so the basis is 80px.
        RgbaImage img = Render(
            "<div style='display:flex;width:150px'><div style='flex:0 0 calc-size(auto, size * 2);background:red'><div style='width:40px;height:10px'></div></div></div>");
        AssertColor(img, 75, 5, "255,0,0");
        AssertColor(img, 85, 5, "255,255,255");
    }

    [Fact]
    public void CalcSizeFlexBasisOfAColumnItemRunsOnItsContentHeight()
    {
        RgbaImage img = Render(
            "<div style='display:flex;flex-direction:column;height:110px;width:50px'><div style='flex:0 0 calc-size(content, size * 3);background:red'><div style='height:20px'></div></div></div>");
        AssertColor(img, 10, 55, "255,0,0");
        AssertColor(img, 10, 65, "255,255,255");
    }

    [Fact]
    public void CalcSizeHeightBetweenTwoInsetsRunsOnTheRoomTheyLeave()
    {
        // Position 3 section 5.3: an auto height between top and bottom is the room left, here 100px, so half of it is 50px.
        RgbaImage img = Render(
            "<div style='position:relative;width:100px;height:100px'><div style='position:absolute;left:0;top:0;bottom:0;width:10px;background:red;height:calc-size(auto, size / 2)'></div></div>");
        AssertColor(img, 5, 45, "255,0,0");
        AssertColor(img, 5, 55, "255,255,255");
    }

    [Fact]
    public void CalcSizeWidthOfAStartAlignedGridItemRunsOnItsFitContentWidth()
    {
        // Grid 2 section 6.2: an item that does not stretch has its fit-content width as auto (40px of content), not the area's.
        RgbaImage img = Render(
            "<div style='display:grid;justify-items:start;width:150px'><div style='background:red;width:calc-size(auto, size * 2)'><div style='width:40px;height:10px'></div></div></div>");
        AssertColor(img, 75, 5, "255,0,0");
        AssertColor(img, 85, 5, "255,255,255");
    }

    [Fact]
    public void CalcSizeWidthOfATableCellRunsOnItsContentWidth()
    {
        RgbaImage img = Render(
            "<table style='border-spacing:0;background:red'><tr><td style='padding:0;width:calc-size(auto, size * 2);height:10px'><div style='width:40px;height:10px'></div></td></tr></table>");
        AssertColor(img, 75, 5, "255,0,0");
        AssertColor(img, 85, 5, "255,255,255");
    }

    [Fact]
    public void ASelectWithAnAutomaticMinimumWidthGrowsToItsContentWhateverItsRatioSays()
    {
        // Sizing 4 section 5.2: min-width auto holds a ratio box open at its content size, so the select is wider than the 50px its
        // height and ratio give; a select with min-width 0 stays 50px wide.
        RgbaImage img = Render(
            "<select style='position:absolute;left:0;top:0;margin:0;height:50px;aspect-ratio:1/1;background:lime'><option>The long text is selected</option></select>"
            + "<select style='position:absolute;left:0;top:60px;margin:0;height:50px;aspect-ratio:1/1;background:lime;min-width:0'><option>The long text is selected</option></select>", 300, 120);
        AssertColor(img, 120, 3, "0,255,0");
        AssertColor(img, 120, 63, "255,255,255");
    }

    [Fact]
    public void ABorderImageOfAnEmptyBoxDrawsOutsideIt()
    {
        // Backgrounds 3 section 6.2: with a border-image-outset the image area can lie wholly outside a box that has no area.
        RgbaImage img = Render(
            "<div style='margin:50px;width:0;height:0;border:0 none;border-image-source:linear-gradient(lime,lime);border-image-slice:1;border-image-width:50px;border-image-outset:50px'></div>", 160, 160);
        AssertColor(img, 10, 10, "0,255,0");
        AssertColor(img, 90, 90, "0,255,0");
        AssertColor(img, 110, 110, "255,255,255");
    }

    [Fact]
    public void AnInlineTableSitsOnTheBaselineOfItsFirstRowEvenWithEmptyCells()
    {
        // CSS2 section 17.5.3: an empty cell's baseline is the bottom of its content, so a 64px first row puts the baseline 64px down and the
        // small box beside it ends there, not at the bottom of the 100px table.
        RgbaImage img = Render(
            "<div style='line-height:0'><div style='display:inline-table;background:blue;height:100px;width:50px'><div style='display:table-row'><div style='display:table-cell;height:64px;width:50px'></div></div>"
            + "<div style='display:table-row'><div style='display:table-cell'></div></div></div><span style='display:inline-block;width:10px;height:5px;background:red'></span></div>");
        AssertColor(img, 55, 61, "255,0,0");
        AssertColor(img, 55, 70, "255,255,255");
    }

    [Fact]
    public void CalcSizeMinimumWidthOfAGridItemWorksOnItsAutomaticMinimum()
    {
        // Grid 2 section 6.6: the automatic minimum is the 40px of content (the 10px width limits it to 10px), so the 40px calculation gives 50px.
        RgbaImage img = Render(
            "<div style='display:grid;grid-template-columns:auto 1fr;justify-items:start;width:150px'><div style='background:red;min-width:calc-size(auto, size + 40px);width:10px'><div style='width:40px;height:10px'></div></div><div></div></div>");
        AssertColor(img, 45, 5, "255,0,0");
        AssertColor(img, 55, 5, "255,255,255");
    }
}
