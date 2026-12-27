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

    private const string Cross = "<path d='M0 5 H10 M5 0 V10' stroke='black' stroke-width='2' fill='none' vector-effect='non-scaling-stroke'/>";

    // A horizontal and a vertical line, each 2 px wide: both cuts avoid where they cross.
    private static void TwoPixelsBothWays(string svg, int column = 40, int row = 20)
    {
        RgbaImage img = Draw(svg);
        Assert.InRange(InkDown(img, column), 1.9, 2.1);
        Assert.InRange(InkAcross(img, row), 1.9, 2.1);
    }

    [Theory]
    // A viewBox on a nested svg, one and two levels down, stretched unevenly.
    [InlineData("<svg width=200 height=100 style='display:block'><svg viewBox='0 0 10 10' preserveAspectRatio=none>" + Cross + "</svg></svg>")]
    [InlineData("<svg width=200 height=100 style='display:block'><svg width='100%' height='100%'><svg width='100%' height='100%' viewBox='0 0 10 10' preserveAspectRatio=none>" + Cross + "</svg></svg></svg>")]
    // Stretches on both viewports, a percentage size and a group between them.
    [InlineData("<svg width=200 height=100 viewBox='0 0 100 100' preserveAspectRatio=none style='display:block'><g transform='scale(1 2)'><svg width='100%' height='50%' viewBox='0 0 10 10' preserveAspectRatio=none>" + Cross + "</svg></g></svg>")]
    // An even scale that only the nested viewport has.
    [InlineData("<svg width=200 height=100 style='display:block'><svg viewBox='0 0 10 10' preserveAspectRatio='xMinYMin meet'>" + Cross + "</svg></svg>")]
    // An instance of a symbol, stretched by its own viewBox.
    [InlineData("<svg width=200 height=100 style='display:block'><defs><symbol id=s viewBox='0 0 10 10' preserveAspectRatio=none>" + Cross + "</symbol></defs><use href='#s'/></svg>")]
    public void TheStrokeKeepsItsWidthUnderEveryViewport(string svg) => TwoPixelsBothWays(svg);

    [Fact]
    public void ANestedViewportPlacesAndSizesByPercentages()
    {
        string svg = "<svg width=200 height=100 style='display:block'><svg x='10%' y='20' width='50%' height='60' viewBox='0 0 10 10' preserveAspectRatio=none>" +
            "<line x1=0 y1='50%' x2='100%' y2='50%' stroke='black' stroke-width='4' vector-effect='non-scaling-stroke'/></svg></svg>";
        RgbaImage img = Draw(svg);
        Assert.InRange(InkDown(img, 60), 3.9, 4.1);
        Assert.True(Darkness(img, 21, 50) > 200);
        Assert.True(Darkness(img, 118, 50) > 200);
        Assert.Equal(0, Darkness(img, 18, 50));
        Assert.Equal(0, Darkness(img, 122, 50));
    }

    [Theory]
    [InlineData("gradientUnits='userSpaceOnUse' x1=0 y1=0 x2=0 y2='100%'", "")]
    [InlineData("gradientUnits='userSpaceOnUse' x1=0 y1=0 x2=0 y2=10", "")]
    [InlineData("x1=0 y1=0 x2=0 y2=1", " transform='rotate(0.001)'")]
    public void AGradientStrokeKeepsItsWidthAndItsColours(string gradient, string transform)
    {
        string svg = "<svg width=200 height=100 style='display:block'><svg width='100%' height='100%' viewBox='0 0 10 10' preserveAspectRatio=none>" +
            "<linearGradient id=g " + gradient + "><stop stop-color=black /><stop offset=1 stop-color=black /></linearGradient>" +
            "<path d='M0 0H10V10' stroke='url(#g)' stroke-width=4 fill='none' vector-effect='non-scaling-stroke'" + transform + "/></svg></svg>";
        RgbaImage img = Draw(svg);
        Assert.InRange(InkDown(img, 100), 1.9, 2.1);
        Assert.InRange(InkAcross(img, 50), 1.9, 2.1);
    }

    // The copy of a redrawn shape's gradient still runs where the gradient ran: red at the left of the box, blue at the right.
    [Fact]
    public void AMovedGradientRunsWhereItRan()
    {
        string svg = "<svg width=200 height=100 viewBox='0 0 10 10' preserveAspectRatio=none style='display:block'>" +
            "<linearGradient id=g gradientUnits='userSpaceOnUse' x1=0 y1=0 x2='100%' y2=0><stop stop-color='#f00' /><stop offset=1 stop-color='#00f' /></linearGradient>" +
            "<rect width=10 height=10 fill='url(#g)' stroke='none' vector-effect='non-scaling-stroke'/></svg>";
        RgbaImage img = Draw(svg);
        int Channel(int x, int channel) => img.Pixels[(((50 * img.Width) + x) * 4) + channel];
        Assert.True(Channel(4, 0) > 230 && Channel(4, 2) < 25);
        Assert.True(Channel(195, 0) < 25 && Channel(195, 2) > 230);
    }

    // A clip path in the shape's own units still cuts where it did.
    [Fact]
    public void AClippedShapeKeepsItsWidthAndItsClip()
    {
        string svg = "<svg width=200 height=100 viewBox='0 0 10 10' preserveAspectRatio=none style='display:block'><clipPath id=c><rect width=5 height=10 /></clipPath>" +
            "<path d='M0 5H10' clip-path='url(#c)' stroke=black stroke-width=2 fill=none vector-effect='non-scaling-stroke'/></svg>";
        RgbaImage img = Draw(svg);
        Assert.InRange(InkDown(img, 40), 1.9, 2.1);
        Assert.Equal(0, InkDown(img, 140));
    }

    // Symbols that use each other, or use the one below many times over, must still end.
    [Fact]
    public void InstancesThatExpandWithoutEndAreBounded()
    {
        var svg = new System.Text.StringBuilder("<svg width=200 height=100 style='display:block'><defs><symbol id=a><use href='#b'/></symbol><symbol id=b><use href='#a'/></symbol><g id=s0>" + Cross + "</g>");
        for (int level = 1; level <= 8; level++)
        {
            svg.Append("<g id=s").Append(level).Append('>');
            for (int i = 0; i < 10; i++)
            {
                svg.Append("<use href='#s").Append(level - 1).Append("'/>");
            }

            svg.Append("</g>");
        }

        Draw(svg.Append("</defs><use href='#a'/><use href='#s8'/></svg>").ToString());
    }

    // A redrawn shape lands where its own transform and its groups' put it, with and without a clip in its own units.
    [Theory]
    [InlineData("")]
    [InlineData(" clip-path='url(#c)'")]
    public void ARedrawnShapeStaysWhereItsTransformsPutIt(string clip)
    {
        string svg = "<svg width=200 height=100 viewBox='0 0 10 10' preserveAspectRatio=none style='display:block'><clipPath id=c><rect x=-5 width=10 height=10 /></clipPath>" +
            "<g transform='translate(1 0)'><path d='M0 0V10' transform='translate(2 0) scale(2 1)'" + clip + " stroke=black stroke-width=2 fill=none vector-effect='non-scaling-stroke'/></g></svg>";
        RgbaImage img = Draw(svg);
        Assert.InRange(InkAcross(img, 50), 1.9, 2.1);
        Assert.True(Darkness(img, 59, 50) > 200 && Darkness(img, 60, 50) > 200);
    }

    // CSS zoom makes the line as much thicker as everything else, as Chrome draws it.
    [Theory]
    [InlineData("")]
    [InlineData(" viewBox='0 0 10 10' preserveAspectRatio=none")]
    public void ZoomScalesTheStrokeToo(string viewBox)
    {
        string svg = "<div style='zoom:2'><svg width=100 height=50" + viewBox + " style='display:block'><path d='M0 5H100' stroke=black stroke-width=2 fill=none vector-effect='non-scaling-stroke'/></svg></div>";
        Assert.InRange(InkDown(Draw(svg), 5), 3.9, 4.1);
    }
}
