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
    public void CalcSizeOnMinHeightUsesTheContentHeight()
    {
        RgbaImage img = Render(
            "<div style='background:red;width:50px;min-height:calc-size(min-content, size * 2)'><div style='height:20px'></div></div>");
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
    public void ColumnBackgroundCoversASpanningCellThatStartsInIt()
    {
        // CSS2 section 17.5.1 layer 3: a column's background fills the cells of the column, and a spanning cell starts in the first one.
        RgbaImage img = Render(
            "<table style='border-spacing:0'><colgroup><col style='background:red;width:50px'><col style='width:50px'></colgroup>"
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
}
