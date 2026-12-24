using System.Text;
using OneRender.Image;
using OneRender.Interaction;
using OneRender.Painting;
using OneRender.TestSupport;
using OneRender.Tree;
using Xunit;

namespace OneRender.Tests;

/// <summary>
/// Drawing a region makes no pixel array of the region's or the surface's size. A list with a backdrop filter reads around what it draws and
/// takes the whole surface into its canvas first, which is where such an array would show.
/// </summary>
public class RasterAllocationTests
{
    private const int W = 1200, H = 1600;

    [Fact]
    public void ARegionOfAListThatReadsAroundItAllocatesLessThanTheSurfaceHolds()
    {
        var body = new StringBuilder("<div style='backdrop-filter:blur(2px);height:20px'></div>");
        for (int i = 0; i < 80; i++)
        {
            body.Append("<div style='background:#eef;height:30px;border-bottom:1px solid'></div>");
        }

        var fonts = FontProviders.CreateDefault();
        var page = InteractivePage.Create(ScrollCostTests.Doc(body.ToString()), new HtmlPageOptions(fonts) { ViewportWidth = W, ViewportHeight = H });
        var painter = new Painter();
        var list = new RetainedDisplayList();
        var options = new PaintOptions(W, H) { Fonts = fonts, Scroll = page.Page.Scroll };
        page.Repaint(painter, list, in options);

        var raster = new RasterOptions();
        RgbaImage surface = DisplayListRasterizer.Render(list.Current, W, H, raster);
        byte[] full = [.. surface.Pixels];
        long least = long.MaxValue;
        for (int i = 0; i < 12; i++)
        {
            long start = GC.GetAllocatedBytesForCurrentThread();
            DisplayListRasterizer.RenderRegion(list.Current, surface, new RectI(0, 600, W, 128), raster);
            least = Math.Min(least, GC.GetAllocatedBytesForCurrentThread() - start);
        }

        Assert.Equal(full, surface.Pixels);

        // The surface is 7.7 MB and the region 600 KB; what is left is the small objects of drawing the items.
        Assert.True(least < 400_000, $"{least} B");
    }

    [Theory]
    [InlineData("filter:blur(3px);background:#fc0")]
    [InlineData("filter:drop-shadow(3px 4px 12px #000a);background:#fc0")]
    [InlineData("backdrop-filter:blur(6px);background:#fff8")]
    [InlineData("box-shadow:0 2px 8px #0008, inset 0 0 6px #f00;margin:8px")]
    [InlineData("mask-image:linear-gradient(90deg,#000,transparent);background:#9cf")]
    public void EffectsDrawnAgainUseTheSameBuffersAndDrawTheSame(string style)
    {
        var body = new StringBuilder();
        for (int i = 0; i < 20; i++)
        {
            body.Append($"<div style='height:30px;{style}'>words</div>");
        }

        var fonts = FontProviders.CreateDefault();
        var page = InteractivePage.Create(ScrollCostTests.Doc(body.ToString()), new HtmlPageOptions(fonts) { ViewportWidth = 800, ViewportHeight = 600 });
        var painter = new Painter();
        var list = new RetainedDisplayList();
        var options = new PaintOptions(800, 600) { Fonts = fonts, Scroll = page.Page.Scroll };
        page.Repaint(painter, list, in options);

        var strip = new RgbaImage(800, 128, new byte[800 * 128 * 4]);
        DisplayListRasterizer.RenderWindow(list.Current, strip, 0, 64);
        byte[] first = [.. strip.Pixels];
        long least = long.MaxValue;
        for (int i = 0; i < 12; i++)
        {
            // Another part in between, so that the buffers come back holding other pixels.
            DisplayListRasterizer.RenderWindow(list.Current, strip, 0, 200);
            long start = GC.GetAllocatedBytesForCurrentThread();
            DisplayListRasterizer.RenderWindow(list.Current, strip, 0, 64);
            least = Math.Min(least, GC.GetAllocatedBytesForCurrentThread() - start);
        }

        Assert.Equal(first, strip.Pixels);

        // The layers of these effects take megabytes of working arrays when they are made anew.
        Assert.True(least < 6_000_000, $"{least} B");
    }
}
