using System.Linq;
using OneRender.Image;
using OneRender.Interaction;
using OneRender.Layout;
using OneRender.Painting;
using Xunit;

namespace OneRender.Tests;

/// <summary>A region with a layer, drawn again as under scrolling, must not leave the layer's pixels to the garbage collector.</summary>
public class LayerAllocationTests
{
    [Theory]
    [InlineData("opacity:.5")]
    [InlineData("mix-blend-mode:multiply")]
    [InlineData("backdrop-filter:invert(1)")]
    [InlineData("box-shadow:0 4px 16px black")]
    [InlineData("filter:blur(3px)")]
    public void ALayerDrawnAgainAllocatesLittle(string style)
    {
        var fonts = FontProviders.CreateDefault();
        var page = InteractivePage.Create(ScrollCostTests.Doc($"<div style='{style};width:500px;height:150px;background:rgba(0,136,204,.8)'>group</div>"), new HtmlPageOptions(fonts) { ViewportWidth = 600, ViewportHeight = 400 });
        var list = new RetainedDisplayList();
        var options = new PaintOptions(600, 400) { Fonts = fonts, Scroll = page.Page.Scroll };
        page.Repaint(new Painter(), list, in options);
        var strip = new RgbaImage(600, 200, new byte[600 * 200 * 4]);

        // The layer's tiles alone are over 300 KB; the middle of several drawings, since a pool now and then grows for another thread.
        long[] allocated = new long[9];
        for (int i = -6; i < allocated.Length; i++)
        {
            long before = GC.GetAllocatedBytesForCurrentThread();
            DisplayListRasterizer.RenderWindow(list.Current, strip, 0, 0);
            if (i >= 0)
            {
                allocated[i] = GC.GetAllocatedBytesForCurrentThread() - before;
            }
        }

        Assert.True(allocated.Order().ElementAt(allocated.Length / 2) < 64 * 1024, $"{string.Join(", ", allocated)} bytes");
    }
}
