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
}
