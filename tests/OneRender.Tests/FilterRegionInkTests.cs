using OneRender.Image;
using Xunit;

namespace OneRender.Tests;

/// <summary>
/// The bounding box of a <c>url()</c> filter is the filtered box together with what its descendants paint, through their
/// transforms (Filter Effects 1 §15.1: the region's fractions refer to the object bounding box of the filtered group), and a
/// <c>backdrop-filter</c> element's group renders like the same element without one.
/// </summary>
public class FilterRegionInkTests
{
    private const string Head = "<!DOCTYPE html><html><body style='margin:0'>";

    private static RgbaImage Render(string body, int w, int h) =>
        HtmlRender.ToImage(Head + body, new HtmlRenderOptions { Width = w, Height = h });

    private static (int R, int G, int B) Px(RgbaImage img, int x, int y)
    {
        int o = ((y * img.Width) + x) * 4;
        return (img.Pixels[o], img.Pixels[o + 1], img.Pixels[o + 2]);
    }

    private static void Near((int R, int G, int B) expected, RgbaImage img, int x, int y, int tol = 2)
    {
        (int r, int g, int b) = Px(img, x, y);
        Assert.True(
            Math.Abs(r - expected.R) <= tol && Math.Abs(g - expected.G) <= tol && Math.Abs(b - expected.B) <= tol,
            "pixel (" + x + "," + y + ") is " + r + "," + g + "," + b + ", expected " + expected.R + "," + expected.G + "," + expected.B);
    }

    [Fact]
    public void ChildrenOnBothSidesOfAnEmptyFilteredParentAreInsideTheRegion()
    {
        // The parent has no height (its children are out of flow); the filter region is 120% of the bounding box of both children,
        // so the inverted green box below the parent's top edge is as visible as the blue one above it.
        RgbaImage img = Render(
            "<svg width='0' height='0' style='position:absolute'><filter id='f1' color-interpolation-filters='sRGB'>"
            + "<feColorMatrix type='matrix' values='-1 0 0 0 1  0 -1 0 0 1  0 0 -1 0 1  0 0 0 1 0'/></filter></svg>"
            + "<div style='filter:url(#f1);background:#fff;position:relative;top:100px'>"
            + "<div style='width:100px;height:100px;position:absolute;background:green'></div>"
            + "<div style='width:100px;height:100px;position:absolute;background:blue;top:-100px'></div></div>",
            200,
            260);
        Near((255, 255, 0), img, 50, 50);
        Near((255, 127, 255), img, 50, 150);
        Near((255, 127, 255), img, 50, 195);
    }

    [Fact]
    public void ATransformedChildCountsWithItsTransformedBox()
    {
        const string defs = "<svg width='0' height='0' style='position:absolute'><filter id='f' x='25%' y='0%' width='50%' height='100%'>"
            + "<feComponentTransfer><feFuncR type='linear' intercept='0' slope='1'/><feFuncG type='linear' intercept='0' slope='0'/>"
            + "<feFuncB type='linear' intercept='0' slope='0'/><feFuncA type='linear' intercept='0' slope='1'/></feComponentTransfer></filter></svg>";
        const string child = "background:gray;width:50px;height:50px;position:absolute;will-change:transform;";
        RgbaImage img = Render(
            defs
            + "<div style='position:absolute;left:50px;top:50px;filter:url(#f)'><div style='" + child + "transform:translate(0px,25px)'></div></div>"
            + "<div style='position:absolute;left:150px;top:50px;filter:url(#f)'><div style='" + child + "transform:translate(0px,-25px)'></div></div>",
            260,
            160);
        // The first child covers y 75..125 and the second y 25..75; the region keeps the middle half of each one's width.
        Near((128, 0, 0), img, 75, 100);
        Near((255, 255, 255), img, 75, 60);
        Near((128, 0, 0), img, 175, 30);
        Near((128, 0, 0), img, 175, 70);
        Near((255, 255, 255), img, 155, 60);
    }

    [Fact]
    public void ABackdropFilterElementGroupsItsContentLikeItsPlainTwin()
    {
        // The element is a backdrop root, so its content composites as one unit whether or not a descendant reads the backdrop:
        // the rounded corners rasterize identically either way.
        const string start = "<div style='position:relative;width:200px;height:100px;background:#0f0;border-radius:20px;overflow:hidden;backdrop-filter:opacity(1)'>"
            + "<div style='position:absolute;inset:0;transform:translateX(-10px)'><div style='position:absolute;left:50px;top:20px;width:100px;height:60px;";
        RgbaImage test = Render(start + "backdrop-filter:invert(1)'></div></div></div>", 220, 120);
        RgbaImage reference = Render(start + "background:#f0f'></div></div></div>", 220, 120);
        Assert.Equal(reference.Pixels, test.Pixels);
    }
}
