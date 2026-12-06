using System.Linq;
using OneRender.Image;
using OneRender.Layout;
using OneRender.Paged;
using OneRender.Painting;
using Xunit;

namespace OneRender.Tests;

/// <summary>
/// A surface asked for from a document or a caller is checked against the rasterizer's limits before anything is allocated: a page strip wider than a
/// surface, a huge @page size and a device-pixel ratio that pushes the viewport past the limit all give the typed <see cref="SurfaceTooLargeException"/>.
/// </summary>
public class SurfaceLimitTests
{
    private static PagedDocument Doc(string html) =>
        PagedDocument.Create("<!DOCTYPE html><html><head><style>html,body{margin:0}" + html, new PagedOptions(FontProviders.CreateDefault()) { DefaultPage = new PageGeometry(600, 300, 0, 0, 0, 0) });

    [Fact]
    public void APageStripWiderThanASurfaceIsTheTypedExceptionAndEachPageDrawsInItsOwnWindow()
    {
        // 40 pages of 600 px side by side are 24000 px wide: more than one surface.
        PagedDocument doc = Doc("div{height:300px;break-after:page}</style><body>" + string.Concat(Enumerable.Repeat("<div>x</div>", 40)));
        Assert.True(doc.PageCount >= 40);
        var strip = new DisplayList();
        doc.PaintContent(strip);
        int width = 0;
        for (int i = 0; i < doc.PageCount; i++)
        {
            width = Math.Max(width, (int)Math.Ceiling(doc.GetPage(i).ContentRegion.Right));
        }

        Assert.True(width > DisplayListRasterizer.MaxDimension);
        var ex = Assert.Throws<SurfaceTooLargeException>(() => DisplayListRasterizer.Render(strip, width, 300));
        Assert.IsAssignableFrom<ArgumentOutOfRangeException>(ex);
        Assert.Equal(width, ex.Width);

        // A window from the page's own origin is one page wide and draws.
        var window = new DisplayList();
        doc.PaintContent(window, doc.GetPage(39).ContentRegion.X);
        RgbaImage page = DisplayListRasterizer.Render(window, 600, 300);
        Assert.Equal(600, page.Width);
    }

    [Fact]
    public void AHugePageSizeIsClampedAndAnImageOfItIsTheTypedException()
    {
        PagedDocument doc = Doc("@page{size:1000000px 1000000px}</style><body>x");
        PageGeometry g = doc.GetPage(0).Geometry;
        Assert.True(g.Width <= 14400 && g.Height <= 14400, "page size " + g.Width + " x " + g.Height);
        var list = new DisplayList();
        doc.PaintContent(list);
        int w = (int)Math.Ceiling(g.Width), h = (int)Math.Ceiling(g.Height);
        // 14400 x 14400 is under the edge limit and over the pixel limit.
        Assert.Throws<SurfaceTooLargeException>(() => DisplayListRasterizer.Render(list, w, h));
    }

    [Fact]
    public void ADeviceRatioThatPushesTheViewportPastTheLimitFailsBeforeLayout()
    {
        var ex = Assert.Throws<SurfaceTooLargeException>(() => HtmlRender.ToImage("<p>x</p>", new HtmlRenderOptions { Width = 10000, Height = 10000, DevicePixelRatio = 2 }));
        Assert.Equal(20000, ex.Width);
    }

    [Fact]
    public void ASizeBelowOneIsAnOrdinaryArgumentError()
    {
        var list = new DisplayList();
        Exception ex = Assert.ThrowsAny<ArgumentOutOfRangeException>(() => DisplayListRasterizer.Render(list, 0, 10));
        Assert.IsNotType<SurfaceTooLargeException>(ex);
    }
}
