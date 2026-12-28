using System.Text;
using OneImage;
using OneRender.Image;
using OneRender.Interaction;
using OneRender.Painting;
using OneRender.Style;
using OneRender.TestSupport;
using OneRender.Tree;
using Xunit;

namespace OneRender.Tests;

/// <summary>
/// CSS Borders 4 <c>corner-shape</c> and <c>border-shape</c> through the whole pipeline. Expected colors are written down from the geometry:
/// a bevel cuts the corner along the chord between the radius's end points, a notch removes the radius's square, a scoop removes the disc
/// centered on the corner.
/// </summary>
public class CornerShapeTests
{
    private const string Head = "<!DOCTYPE html><html><body style='margin:0'>";

    private static RgbaImage Render(string body, int w = 160, int h = 160) =>
        HtmlRender.ToImage(Head + body, new HtmlRenderOptions { Width = w, Height = h });

    private static (int R, int G, int B) Px(RgbaImage img, int x, int y)
    {
        int o = ((y * img.Width) + x) * 4;
        return (img.Pixels[o], img.Pixels[o + 1], img.Pixels[o + 2]);
    }

    private static void Is((int R, int G, int B) expected, RgbaImage img, int x, int y, int tol = 4)
    {
        (int r, int g, int b) = Px(img, x, y);
        Assert.True(
            Math.Abs(r - expected.R) <= tol && Math.Abs(g - expected.G) <= tol && Math.Abs(b - expected.B) <= tol,
            "pixel (" + x + "," + y + ") is " + r + "," + g + "," + b + ", expected " + expected.R + "," + expected.G + "," + expected.B);
    }

    private static readonly (int, int, int) Red = (255, 0, 0);
    private static readonly (int, int, int) Blue = (0, 0, 255);
    private static readonly (int, int, int) White = (255, 255, 255);
    private static readonly (int, int, int) Green = (0, 128, 0);
    private static readonly (int, int, int) Purple = (128, 0, 128);

    // ------------------------------------------------------------------ the contour of the box

    [Fact]
    public void BevelCutsTheCornerAlongTheChordWhereRoundKeepsMoreOfIt()
    {
        // The corner box is 20 x 20: the bevel's chord is x + y = 20 (relative to the corner), so (8,8) is cut away. A round corner of the
        // same radius keeps it: its distance to the arc's center (20,20) is 17 < 20.
        const string Box = "<div style='width:40px;height:40px;border-radius:20px;background:#f00;";
        RgbaImage bevel = Render(Box + "corner-shape:bevel'></div>");
        Is(White, bevel, 8, 8);
        Is(Red, bevel, 14, 14);
        Is(Red, bevel, 20, 20);
        RgbaImage round = Render(Box + "'></div>");
        Is(Red, round, 8, 8);
    }

    [Fact]
    public void NotchRemovesTheRadiusSquare()
    {
        // The top-right corner (x 20..40, y 0..20) is gone; a round corner would keep (30,10), 14 px from its arc's center.
        RgbaImage notch = Render("<div style='width:40px;height:40px;border-radius:20px;background:#f00;corner-shape:round notch round round'></div>");
        Is(White, notch, 30, 10);
        Is(Red, notch, 10, 10);
        Is(Red, notch, 30, 30);
        RgbaImage plain = Render("<div style='width:40px;height:40px;border-radius:20px;background:#f00'></div>");
        Is(Red, plain, 30, 10);
    }

    [Fact]
    public void ScoopRemovesTheDiscAroundTheCorner()
    {
        // Top-right scoop of radius 20 around (40,0): (30,5) is 11 px from it and gone, (22,17) is 25 px away and stays.
        RgbaImage img = Render("<div style='width:40px;height:40px;border-radius:20px;background:#f00;corner-shape:round scoop round round'></div>");
        Is(White, img, 30, 5);
        Is(Red, img, 22, 17);
        Is(Red, img, 20, 20);
    }

    [Fact]
    public void OneConcaveCornerAmongSquareOnesKeepsItsRadius()
    {
        // The opposite corner is square, so nothing can meet the scoop: it takes the disc of its whole radius.
        RgbaImage img = Render("<div style='width:100px;height:50px;border-radius:0 40px 0 0;corner-top-right-shape:scoop;background:#f00'></div>");
        Is(White, img, 90, 10);
        Is(Red, img, 10, 10);
        Is(Red, img, 90, 45);
    }

    [Fact]
    public void AClipPathMarginBoxFollowsTheCornerShape()
    {
        // The margin box is 60 x 60 at the origin; a bevel grown from a 20px radius by a 10px margin still cuts (4,4) off.
        RgbaImage img = Render("<div style='width:40px;height:40px;margin:10px;border-radius:20px;corner-shape:bevel;clip-path:margin-box;box-shadow:0 0 0 30px #f00'></div>");
        Is(White, img, 4, 4);
        Is(Red, img, 30, 3);
    }

    [Fact]
    public void ABorderAreaBackgroundFollowsTheCornerShape()
    {
        RgbaImage img = Render("<div style='box-sizing:border-box;width:80px;height:80px;border:10px solid transparent;border-radius:30px;corner-shape:bevel;background:#f00 border-area;background-clip:border-area'></div>");
        Is(White, img, 6, 6);
        Is(Red, img, 40, 4);
        Is(Red, img, 18, 18);
        Is(White, img, 40, 40);
    }

    [Fact]
    public void ARowBackgroundIsCutByTheShapeOfEachCell()
    {
        RgbaImage img = Render("<table style='border-collapse:separate;border-spacing:0'><tr style='background:#f00'><td style='box-sizing:border-box;width:60px;height:60px;padding:0;border-radius:30px;corner-shape:bevel'></td></tr></table>");
        Is(White, img, 5, 5);
        Is(Red, img, 30, 30);
    }

    [Fact]
    public void TheBorderFollowsTheShapeAndTheBackgroundStaysInsideIt()
    {
        // A 4 px blue ring on a bevelled box with a green background: the top edge is blue, the middle green, the bevelled corner empty.
        RgbaImage img = Render("<div style='width:48px;height:48px;box-sizing:border-box;border:4px solid #00f;background:#008000;border-radius:24px;corner-shape:bevel'></div>");
        Is(Blue, img, 24, 1);
        Is(Blue, img, 1, 24);
        Is(Green, img, 24, 24);
        Is(White, img, 5, 5);
    }

    [Fact]
    public void ASpreadShadowGrowsFromTheShapeNotFromTheRectangle()
    {
        // A 6 px spread shadow beside the left edge, and none in the cut corner: the chord is 14 px from (22,22).
        RgbaImage img = Render("<div style='margin:20px;width:40px;height:40px;border-radius:20px;background:#00f;corner-shape:bevel;box-shadow:0 0 0 6px #f00'></div>");
        Is(Red, img, 17, 40);
        Is(Blue, img, 40, 40);
        Is(White, img, 22, 22);
    }

    [Fact]
    public void OverflowClipsChildrenToTheShape()
    {
        RgbaImage img = Render("<div style='width:40px;height:40px;overflow:hidden;border-radius:20px;corner-shape:bevel'><div style='width:40px;height:40px;background:#f00'></div></div>");
        Is(White, img, 8, 8);
        Is(Red, img, 20, 20);
    }

    [Fact]
    public void OverlappingInsetCutOutsOfConcaveCornersAreOneBoundary()
    {
        // A 200 px box with a 20 px border, a scoop at the top right (outer disc of radius 100 around (200,0)) and a notch at the bottom
        // right (outer quadrant x > 100, y > 100). Their inset cut-outs (a disc of radius 120 and the quadrant x > 80, y > 80) overlap, so the
        // inset contour loops over itself. (150,95) and (160,96) are inside both insets and outside both outer cut-outs: border, never content.
        RgbaImage img = Render("<div style='width:200px;height:200px;box-sizing:border-box;border:20px solid #00f;border-radius:50%;corner-shape:bevel scoop notch square;overflow:hidden'><div style='width:100%;height:100%;background:#0f0'></div></div>", 220, 220);
        Is(Blue, img, 150, 95);
        Is(Blue, img, 160, 96);
        Is((0, 255, 0), img, 40, 150);
    }

    [Fact]
    public void PolygonsAcceptMoreThanSixtyFourPoints()
    {
        var sb = new StringBuilder("polygon(");
        for (int i = 0; i < 100; i++)
        {
            double a = 2 * Math.PI * i / 100;
            if (i > 0)
            {
                sb.Append(',');
            }

            sb.Append(((int)Math.Round(30 + (25 * Math.Cos(a)))).ToString(System.Globalization.CultureInfo.InvariantCulture)).Append("px ")
                .Append(((int)Math.Round(30 + (25 * Math.Sin(a)))).ToString(System.Globalization.CultureInfo.InvariantCulture)).Append("px");
        }

        sb.Append(')');
        RgbaImage img = Render("<div style='width:60px;height:60px;background:#f00;clip-path:" + sb + "'></div>");
        Is(Red, img, 30, 30);
        Is(White, img, 2, 2);
        Is(White, img, 57, 57);
    }

    // ------------------------------------------------------------------ border-shape

    [Fact]
    public void ASingleCircleIsStrokedAlongItsPathAndFillsTheBackground()
    {
        // circle() takes the half-border-box (90 x 90 inside a 100 x 100 border box at 10,10): radius 45 around (60,60), stroked 10 wide.
        RgbaImage img = Render("<div style='margin:10px;width:80px;height:80px;border:10px solid #00f;background:#008000;border-shape:circle()'></div>");
        Is(Blue, img, 105, 60);
        Is(Green, img, 60, 60);
        Is(White, img, 112, 60);
        Is(White, img, 14, 14);
    }

    [Fact]
    public void ACrossingPathIsOneStrokeNotTheRingBetweenTwoOffsets()
    {
        // A bow-tie polygon stroked 10 wide: the stroke at the crossing is solid, and nothing is drawn between the crossing and the top edge.
        RgbaImage img = Render("<div style='margin:20px;width:80px;height:80px;border:10px solid #008000;border-shape:polygon(0 0,100% 100%,100% 0,0 100%) border-box'></div>");
        Is(Green, img, 70, 70);
        Is(White, img, 70, 35);
        Is(Green, img, 118, 70);
    }

    [Fact]
    public void ABorderShapeCastsItsBoxShadow()
    {
        RgbaImage img = Render("<div style='margin:10px;width:50px;height:50px;background:#f00;border-shape:xywh(0 0 100% 100%);box-shadow:10px 10px 0 #800080'></div>");
        Is(Red, img, 30, 30);
        Is(Purple, img, 65, 65);
        Is(White, img, 65, 15);
    }

    [Fact]
    public void ACollapsedInnerShapeClipsTheBackgroundAway()
    {
        RgbaImage img = Render("<div style='width:60px;height:60px;border:10px solid transparent;background:#f00;border-shape:inset(0) circle(0%)'></div>");
        Is(White, img, 40, 40);
    }

    // ------------------------------------------------------------------ properties

    [Fact]
    public void CornerShapeShorthandsExpandAndInvalidValuesAreRejected()
    {
        static ComputedValues Compute(string css)
        {
            var tree = new StyledTree();
            var d = new StyleDeclaration();
            int colon = css.IndexOf(':', StringComparison.Ordinal);
            Assert.True(d.TrySet(css[..colon].Trim(), css[(colon + 1)..].Trim()), css);
            return tree.AddElement(tree.AddRoot("html", new StyleDeclaration()), "div", d).Values;
        }

        // Two values: top-left and bottom-right, then top-right and bottom-left. bevel is 0, scoop -1, notch -infinity, square +infinity.
        ComputedValues two = Compute("corner-shape: bevel scoop");
        Assert.Equal(0, two.Ext.CornerK(0));
        Assert.Equal(-1, two.Ext.CornerK(1));
        Assert.Equal(0, two.Ext.CornerK(2));
        Assert.Equal(-1, two.Ext.CornerK(3));
        Assert.Equal(double.NegativeInfinity, Compute("corner-top-right-shape: notch").Ext.CornerK(1));
        Assert.Equal(double.PositiveInfinity, Compute("corner-bottom-left-shape: square").Ext.CornerK(3));
        Assert.Equal(2, Compute("corner-shape: superellipse(2)").Ext.CornerK(0));
        Assert.Equal(1, Compute("corner-shape: round").Ext.CornerK(0));

        // Invalid values are rejected.
        Assert.False(new StyleDeclaration().TrySet("corner-shape", "bevel bevel bevel bevel bevel"), "five values");
        Assert.Equal(1, Compute("corner-top-left-shape: triangle").Ext.CornerK(0));
        Assert.Equal(1, Compute("corner-top-left-shape: bevel bevel").Ext.CornerK(0));
    }

    [Fact]
    public void AnOverflowVisibleSvgPaintsOutsideItsViewport()
    {
        RgbaImage visible = Render("<svg width='20' height='20' style='display:block;margin:20px;overflow:visible'><rect x='-10' y='-10' width='15' height='15' fill='#f00'/></svg>");
        Is(Red, visible, 15, 15);
        Is(Red, visible, 22, 22);
        RgbaImage clipped = Render("<svg width='20' height='20' style='display:block;margin:20px'><rect x='-10' y='-10' width='15' height='15' fill='#f00'/></svg>");
        Is(White, clipped, 15, 15);
        Is(Red, clipped, 22, 22);
    }

    [Fact]
    public void RepaintingShapedBoxesAllocatesNothing()
    {
        // A corner-shaped box with a border, shadow and clipped child and a border-shaped box with a stroke and shadow: a restyle that
        // repaints them builds every contour in reused buffers.
        static StyleDeclaration D(string css)
        {
            var d = new StyleDeclaration();
            foreach (string part in css.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                int colon = part.IndexOf(':', StringComparison.Ordinal);
                Assert.True(d.TrySet(part[..colon].Trim(), part[(colon + 1)..].Trim()), part);
            }

            return d;
        }

        var tree = new StyledTree();
        StyledNode root = tree.AddRoot("html", D("display:block;width:300px;height:400px"));
        const string Corner = "display:block;width:90px;height:90px;margin:10px;border:6px solid #00f;border-radius:30px;corner-shape:bevel scoop notch square;box-shadow:4px 4px 0 #800080;overflow:hidden;";
        StyledNode shaped = tree.AddElement(root, "div", D(Corner + "background:#f00"));
        tree.AddElement(shaped, "div", D("display:block;width:100%;height:100%;background:#0f0"));
        const string Stroked = "display:block;width:80px;height:80px;margin:10px;border:10px solid #080;border-shape:polygon(0 0,100% 100%,100% 0,0 100%) border-box;box-shadow:6px 6px 0 #888;";
        StyledNode stroked = tree.AddElement(root, "div", D(Stroked + "background:#fe0"));
        var page = new LivePage(tree, new LivePageOptions(OneRender.Image.FontProviders.CreateDefault()) { ViewportWidth = 300, ViewportHeight = 400 });
        StyleDeclaration a = D(Corner + "background:#f00"), b = D(Corner + "background:#e00");
        StyleDeclaration c = D(Stroked + "background:#fe0"), e = D(Stroked + "background:#ed0");
        bool flip = false;
        void Step()
        {
            flip = !flip;
            tree.SetDeclaration(shaped, flip ? a : b);
            tree.SetDeclaration(stroked, flip ? c : e);
            page.Flush();
        }

        Allocation.AssertZero(Step, "restyling corner- and border-shaped boxes", warmup: 100, iterations: 50);
    }

    [Fact]
    public void HitTestingFollowsACornerShape()
    {
        InteractivePage p = Ix.Page("<div id=a style='width:40px;height:40px;border-radius:20px;corner-shape:bevel'></div>");
        Assert.Equal("a", Ix.At(p, 20, 20));
        Assert.NotEqual("a", Ix.At(p, 8, 8));
    }
}
