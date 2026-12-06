using OneRender.Image;
using OneRender.Interaction;
using OneRender.TestSupport;
using Xunit;

namespace OneRender.Tests;

/// <summary>
/// CSS Borders 4 §7 border-shape under the pointer, §3.7 flow-relative corner-*-shape properties, and the contour of a box whose
/// inset cut-outs overlap.
/// </summary>
public class BorderShapeInteractionTests
{
    private static InteractivePage Page(string body) => Ix.Page(body, 400, 400);

    [Fact]
    public void ASingleShapeIsHitInsideItsStrokeAndNotBeyondIt()
    {
        // 100 + 2 * 10 = 120 px border box; the circle takes the half-border-box (centre 60,60) with radius 45; the stroke is 10 wide.
        InteractivePage p = Page("<div id=a style='box-sizing:content-box;width:100px;height:100px;border:10px solid purple;border-shape:circle(45px at 50% 50%)'></div>");
        Assert.Equal("a", Ix.At(p, 60, 60));
        Assert.Equal("a", Ix.At(p, 60 + 49, 60));
        Assert.Equal("a", Ix.At(p, 60, 60 - 49));
        Assert.Equal("body", Ix.At(p, 60 + 51, 60));
        Assert.Equal("body", Ix.At(p, 2, 2));
        Assert.Equal("body", Ix.At(p, 117, 117));
    }

    [Fact]
    public void ABoxWithoutAShapeIsHitAtItsCorners()
    {
        InteractivePage p = Page("<div id=a style='width:100px;height:100px;border:10px solid purple'></div>");
        Assert.Equal("a", Ix.At(p, 2, 2));
    }

    [Fact]
    public void TwoShapesAreHitInsideTheOuterOne()
    {
        InteractivePage p = Page("<div id=a style='box-sizing:content-box;width:100px;height:100px;border:10px solid purple;border-shape:circle(50%) circle(30%)'></div>");
        // The outer circle takes the border box (radius 60 at 60,60); the inner one is a hole in the border but still inside the shape.
        Assert.Equal("a", Ix.At(p, 60, 60));
        Assert.Equal("a", Ix.At(p, 60 + 55, 60));
        Assert.Equal("body", Ix.At(p, 4, 4));
    }

    [Fact]
    public void AShapeThatIsNotACircleIsFollowedToo()
    {
        // A triangle in the half-border-box (5..115): apex at the top middle.
        InteractivePage p = Page("<div id=a style='width:100px;height:100px;border:10px solid purple;border-shape:polygon(50% 0,100% 100%,0 100%)'></div>");
        Assert.Equal("a", Ix.At(p, 60, 80));
        Assert.Equal("body", Ix.At(p, 10, 20));
        Assert.Equal("body", Ix.At(p, 110, 20));
    }

    [Fact]
    public void ElementsFromPointListsOnlyTheShapedBoxesThePointIsIn()
    {
        InteractivePage p = Page("<div id=a style='box-sizing:content-box;width:100px;height:100px;border:10px solid purple;border-shape:circle(45px at 50% 50%)'></div>");
        var hits = new RecursiveAI.OneHtml.Node[8];
        int inside = p.ElementsFromPoint(60, 60, hits);
        bool listed = false;
        for (int i = 0; i < inside; i++)
        {
            listed |= Ix.IdOf(hits[i]) == "a";
        }

        Assert.True(listed);
        int corner = p.ElementsFromPoint(2, 2, hits);
        for (int i = 0; i < corner; i++)
        {
            Assert.NotEqual("a", Ix.IdOf(hits[i]));
        }
    }

    [Fact]
    public void ChildrenOutsideTheInnerShapeOfAClippingBoxTakeNoHits()
    {
        // The circle (radius 95 around 100,100, stroke 10) clips the child: its top-left corner at (15,15) lies outside the shape.
        InteractivePage p = Page("<div id=a style='box-sizing:border-box;width:200px;height:200px;border:10px solid purple;overflow:hidden;border-shape:circle(50% at 50% 50%)'><div id=k style='width:100px;height:100px'></div></div>");
        Assert.Equal("k", Ix.At(p, 70, 70));
        Assert.Equal("body", Ix.At(p, 15, 15));
        Assert.Equal("a", Ix.At(p, 150, 150));
    }

    // ------------------------------------------------------------------ flow-relative corner shapes

    private static (int R, int G, int B) Px(RgbaImage img, int x, int y)
    {
        int o = ((y * img.Width) + x) * 4;
        return (img.Pixels[o], img.Pixels[o + 1], img.Pixels[o + 2]);
    }

    private static RgbaImage Render(string style) =>
        HtmlRender.ToImage("<!DOCTYPE html><html><body style='margin:0'><div style='width:40px;height:40px;border-radius:20px;background:#f00;" + style + "'></div></body></html>", new HtmlRenderOptions { Width = 60, Height = 60 });

    // The corner each declaration cuts is read from the pixel inside that corner square: a notch removes it, a round corner keeps (8,8)-like points.
    private static bool Cut(RgbaImage img, int x, int y) => Px(img, x, y) == (255, 255, 255);

    [Theory]
    [InlineData("corner-top-left-shape:notch", 8, 8)]
    [InlineData("corner-start-start-shape:notch", 8, 8)]
    [InlineData("corner-start-end-shape:notch", 32, 8)]
    [InlineData("corner-end-start-shape:notch", 8, 32)]
    [InlineData("corner-end-end-shape:notch", 32, 32)]
    [InlineData("direction:rtl;corner-start-start-shape:notch", 32, 8)]
    [InlineData("direction:rtl;corner-end-end-shape:notch", 8, 32)]
    [InlineData("writing-mode:vertical-rl;corner-start-start-shape:notch", 32, 8)]
    [InlineData("corner-block-start-shape:notch", 8, 8)]
    [InlineData("corner-block-start-shape:notch", 32, 8)]
    [InlineData("corner-inline-end-shape:notch", 32, 32)]
    [InlineData("corner-inline-start-shape:notch", 8, 32)]
    [InlineData("corner-block-end-shape:notch", 8, 32)]
    [InlineData("corner-top-shape:notch", 32, 8)]
    public void FlowRelativeCornerShapesCutTheCornerTheyNameInTheWritingMode(string style, int x, int y)
    {
        Assert.True(Cut(Render(style), x, y), style);
    }

    [Fact]
    public void ALogicalCornerShapeCutsOnlyItsOwnCorner()
    {
        RgbaImage img = Render("corner-start-end-shape:notch");
        Assert.True(Cut(img, 32, 8));
        Assert.False(Cut(img, 8, 8));
        Assert.False(Cut(img, 8, 32));
        Assert.False(Cut(img, 32, 32));
    }

    [Fact]
    public void TheLaterOfALogicalAndAPhysicalDeclarationOfTheSameCornerWins()
    {
        // CSS Cascade 5 §6.4 logical property groups: both name the top-left corner, so source order decides.
        Assert.False(Cut(Render("corner-start-start-shape:notch;corner-top-left-shape:round"), 8, 8));
        Assert.True(Cut(Render("corner-top-left-shape:round;corner-start-start-shape:notch"), 8, 8));
    }

    // ------------------------------------------------------------------ overlapping cut-outs

    // Four scoops on a bordered box: the inset cut-outs (discs of radius 120 around each corner of the 200 px box) overlap each other, so
    // the padding contour is what remains outside all four. A point is content when it is in the padding box and at least 120 px from every
    // corner, border when it is in the border box outside the four outer discs (radius 100) and not content, and nothing otherwise.
    [Theory]
    [InlineData("scoop scoop scoop scoop")]
    [InlineData("scoop scoop scoop round")]
    [InlineData("scoop scoop round scoop")]
    public void ThreeOrMoreOverlappingConcaveCutOutsAreOneBoundary(string shapes)
    {
        const int Size = 200;
        RgbaImage img = HtmlRender.ToImage(
            "<!DOCTYPE html><html><body style='margin:0'><div style='box-sizing:border-box;width:200px;height:200px;border:20px solid #00f;border-radius:100px;corner-shape:" + shapes +
            ";overflow:hidden'><div style='width:100%;height:100%;background:#0f0'></div></div></body></html>", new HtmlRenderOptions { Width = Size, Height = Size });
        string[] words = shapes.Split(' ');
        double[][] corners = [[0, 0], [Size, 0], [Size, Size], [0, Size]];
        double Dist(int c, double x, double y) => Math.Sqrt(((x - corners[c][0]) * (x - corners[c][0])) + ((y - corners[c][1]) * (y - corners[c][1])));
        int checkedPoints = 0;
        for (int y = 2; y < Size; y += 4)
        {
            for (int x = 2; x < Size; x += 4)
            {
                double px = x + 0.5, py = y + 0.5;
                double outerMargin = double.MaxValue, innerMargin = double.MaxValue;
                bool inOuter = true, inInner = px >= 20 && px <= 180 && py >= 20 && py <= 180;
                innerMargin = Math.Min(innerMargin, Math.Min(Math.Min(px - 20, 180 - px), Math.Min(py - 20, 180 - py)));
                for (int c = 0; c < 4; c++)
                {
                    if (words[c] != "scoop")
                    {
                        continue;
                    }

                    double d = Dist(c, px, py);
                    inOuter &= d >= 100;
                    outerMargin = Math.Min(outerMargin, Math.Abs(d - 100));
                    inInner &= d >= 120;
                    innerMargin = Math.Min(innerMargin, Math.Abs(d - 120));
                }

                // Round corners (radius 100) are left out of the test: only points near no round corner are checked.
                bool nearRound = false;
                for (int c = 0; c < 4; c++)
                {
                    nearRound |= words[c] != "scoop" && Dist(c, px, py) < 130;
                }

                if (nearRound || outerMargin < 3 || innerMargin < 3 || Math.Min(Math.Min(px, Size - px), Math.Min(py, Size - py)) < 3)
                {
                    continue;
                }

                (int, int, int) expected = inInner ? (0, 255, 0) : inOuter ? (0, 0, 255) : (255, 255, 255);
                Assert.True(Px(img, x, y) == expected, shapes + " at (" + x + "," + y + ") is " + Px(img, x, y) + ", expected " + expected);
                checkedPoints++;
            }
        }

        Assert.True(checkedPoints > 200);
    }
}
