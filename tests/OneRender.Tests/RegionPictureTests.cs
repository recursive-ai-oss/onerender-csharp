using System;
using OneRender.Image;
using OneRender.Interaction;
using OneRender.Painting;
using RecursiveAI.OneHtml.Mutation;
using Xunit;

namespace OneRender.Tests;

/// <summary>A region that is drawn again has the pixels that a drawing of the whole surface has there.</summary>
public class RegionPictureTests
{
    [Theory]
    // Edges of tiles that fall on pixel centers.
    [InlineData("<div style='width:190.5px;height:90.3px;margin:2.7px;background:url(a) 1.3px 2px/13.3px 9.1px'></div>")]
    // The seam of a conic gradient on a column of pixel centers.
    [InlineData("<div style='width:100px;height:40px;background:conic-gradient(red,blue)'></div>")]
    // Sampling between source pixels.
    [InlineData("<img src=a style='width:37.3px;height:23.7px;margin:3.3px'><img src=a style='width:141px;height:77px'>")]
    // A vector picture whose edges lie half way between two device pixels.
    [InlineData("<div style='width:30px;height:18px;margin:10px;transform:translate(.4px,.4px);background:url(v) 0 0/30px 18px no-repeat'></div>")]
    public void ARegionDrawsAsTheWholeDoes(string body)
    {
        byte[] pixels = new byte[19 * 13 * 4];
        new Random(1).NextBytes(pixels);
        byte[] png = new RgbaImage(19, 13, pixels).ToPng();
        byte[] svg = "<svg xmlns='http://www.w3.org/2000/svg' width='10' height='6'><rect width='10' height='6' fill='red'/><path d='M1 0h1v6h-1zM4 0h1v6h-1zM7 0h1v6h-1zM0 1h10v1h-10zM0 4h10v1h-10z' fill='blue'/></svg>"u8.ToArray();
        var images = new ImageStore(a => a == "v" ? svg : png);
        var fonts = FontProviders.CreateDefault();
        foreach (float dpr in new[] { 1f, 1.25f, 1.5f, 2f })
        {
            var options = new HtmlPageOptions(fonts) { ViewportWidth = 220, ViewportHeight = 120, DevicePixelRatio = dpr, Images = images, Replaced = images };
            var page = InteractivePage.Create(MutableDocument.Parse("<!DOCTYPE html><body style='margin:0'>" + body), options);
            var list = new RetainedDisplayList();
            page.Repaint(new Painter(), list, new PaintOptions(220, 120) { Fonts = fonts, Images = images, DevicePixelRatio = dpr, Scroll = page.Page.Scroll });
            int w = (int)(220 * dpr), h = (int)(120 * dpr);
            var raster = new RasterOptions { Background = PaintColor.White, Images = images, DevicePixelRatio = dpr };
            byte[] whole = DisplayListRasterizer.Render(list.Current, w, h, raster).Pixels;
            var rng = new Random(7);
            var surface = new RgbaImage(w, h, (byte[])whole.Clone());
            for (int t = 0; t < 200; t++)
            {
                var region = new RectI(rng.Next(w), rng.Next(h), 1 + rng.Next(120), 1 + rng.Next(90));
                DisplayListRasterizer.RenderRegion(list.Current, surface, region, raster);
                Assert.True(whole.AsSpan().SequenceEqual(surface.Pixels), $"at {dpr}, region {region.X},{region.Y} {region.Width}x{region.Height}");
            }
        }
    }
}
