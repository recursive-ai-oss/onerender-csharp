using System.Linq;
using OneRender.Image;
using OneRender.Interaction;
using OneRender.Painting;
using OneRender.TestSupport;
using RecursiveAI.OneHtml;
using Xunit;

namespace OneRender.Tests;

/// <summary>SVG 2 section 13.6: <c>vector-effect: non-scaling-stroke</c> keeps a stroke as wide as it was written, whatever scales the drawing.</summary>
public class SvgVectorEffectTests
{
    private const int W = 300, H = 200;

    private static RgbaImage Draw(string svg)
    {
        InteractivePage page = InteractivePage.Create("<!DOCTYPE html><html><body style='margin:0;background:#fff'>" + svg + "</body></html>",
            new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = W, ViewportHeight = H, Scrollbars = OneRender.Layout.ScrollbarMode.Hidden });
        var painter = new Painter();
        var list = new RetainedDisplayList();
        var options = new PaintOptions(W, H) { Fonts = FontProviders.CreateDefault(), Scroll = page.Page.Scroll };
        page.Repaint(painter, list, in options);
        return DisplayListRasterizer.Render(list.Current, W, H, new RasterOptions());
    }

    private static int Darkness(RgbaImage img, int x, int y)
    {
        int i = ((y * img.Width) + x) * 4;
        return 255 - img.Pixels[i];
    }

    // Total ink along a column: the sum of how dark each pixel is, in whole pixels of full black.
    private static double InkDown(RgbaImage img, int x) => Enumerable.Range(0, img.Height).Sum(y => Darkness(img, x, y)) / 255.0;

    private static double InkAcross(RgbaImage img, int y) => Enumerable.Range(0, img.Width).Sum(x => Darkness(img, x, y)) / 255.0;

    [Fact]
    public void AStretchedViewBoxLeavesAHorizontalAndAVerticalLineOneStrokeWidthThick()
    {
        // 200 x 100 over a 10 x 10 viewBox with preserveAspectRatio none: x is scaled by 20 and y by 10.
        string svg = "<svg width=200 height=100 viewBox='0 0 10 10' preserveAspectRatio=none style='display:block'>" +
            "<path d='M0 5 L10 5' stroke='black' stroke-width='2' fill='none' vector-effect='non-scaling-stroke'/>" +
            "<path d='M5 0 L5 10' stroke='black' stroke-width='3' fill='none' vector-effect='non-scaling-stroke' transform='translate(1 0)'/></svg>";
        RgbaImage img = Draw(svg);
        Assert.InRange(InkDown(img, 40), 1.9, 2.1);
        Assert.InRange(InkAcross(img, 20), 2.9, 3.1);
    }

    [Fact]
    public void WithoutTheEffectTheStrokeIsStretched()
    {
        string svg = "<svg width=200 height=100 viewBox='0 0 10 10' preserveAspectRatio=none style='display:block'>" +
            "<path d='M0 5 L10 5' stroke='black' stroke-width='2' fill='none'/></svg>";
        Assert.InRange(InkDown(Draw(svg), 40), 19.5, 20.5);
    }

    [Fact]
    public void AnEvenScaleAndAGroupTransformDivideTheWidthAndTheDashes()
    {
        // A viewBox 5 times smaller than the drawing and a group scaled by 2: a stroke of 4 is 4 px wide and a dash of 20 is 20 px long.
        string svg = "<svg width=200 height=100 viewBox='0 0 40 20' style='display:block'><g transform='scale(2)'>" +
            "<path d='M0 5 L20 5' stroke='black' stroke-width='4' stroke-dasharray='20 20' fill='none' vector-effect='non-scaling-stroke'/></g></svg>";
        RgbaImage img = Draw(svg);
        Assert.InRange(InkDown(img, 10), 3.9, 4.1);
        Assert.InRange(InkAcross(img, 50), 99, 101);
        // Five dashes of 20 px with 20 px gaps along 200 px: x = 10 inked, x = 30 not.
        Assert.True(Darkness(img, 10, 50) > 200);
        Assert.True(Darkness(img, 30, 50) < 30);
    }

    [Fact]
    public void ARedrawnShapeKeepsItsFillAndItsPlaceInTheDrawingOrder()
    {
        // A circle under a stretch: still a filled ellipse where it was, with an outline of one stroke width.
        string svg = "<svg width=200 height=100 viewBox='0 0 10 10' preserveAspectRatio=none style='display:block'>" +
            "<rect x='0' y='0' width='10' height='10' fill='#ff0000'/>" +
            "<circle cx='5' cy='5' r='3' fill='#00ff00' stroke='#000' stroke-width='2' vector-effect='non-scaling-stroke'/>" +
            "<rect x='4' y='4' width='2' height='2' fill='#0000ff'/></svg>";
        RgbaImage img = Draw(svg);
        int At(int x, int y, int c) => img.Pixels[((y * img.Width) + x) * 4 + c];
        Assert.True(At(5, 5, 0) > 200 && At(5, 5, 1) < 40, "red corner");
        Assert.True(At(100, 30, 1) > 200 && At(100, 30, 0) < 40, "green inside the circle");
        Assert.True(At(100, 50, 2) > 200 && At(100, 50, 1) < 40, "blue square drawn after the circle");
        // Along the middle row the circle's left outline is a dark band 2 px wide (the strokes of both edges together make 4), not 40.
        int dark = Enumerable.Range(0, 200).Count(x => At(x, 50, 0) < 60 && At(x, 50, 1) < 60 && At(x, 50, 2) < 60);
        Assert.InRange(dark, 3, 6);
    }
}
