using System.Collections.Generic;
using OneRender.Image;
using OneRender.Interaction;
using OneRender.Painting;
using OneRender.Style;
using OneRender.Text;
using RecursiveAI.OneHtml.Mutation;
using Xunit;

namespace OneRender.Tests;

/// <summary>paint() (CSS Painting API 1): the host draws a bitmap for the size of the area, from the styles of the box.</summary>
public class PaintImageTests
{
    private const int W = 120, H = 80;

    // A worklet host that fills the asked size with red, or with green when the box's --c says so.
    private sealed class Worklet : IImageSource, IImageResolver
    {
        private readonly List<RgbaImage> _drawn = [];

        public List<string> Asked { get; } = [];

        // Set once the picture a worklet draws has arrived.
        public bool PictureArrived { get; set; }

        public bool TryGetImage(string address, out ImageInfo image)
        {
            image = default;
            if (!PictureArrived || address != "p.png")
            {
                return false;
            }

            _drawn.Add(new RgbaImage(1, 1, [0, 0, 255, 255]));
            image = new ImageInfo(new ImageHandle(_drawn.Count), 1, 1);
            return true;
        }

        public bool TryGetPaintImage(in PaintImageRequest request, out ImageInfo image)
        {
            image = default;
            if (request.Name != "fill")
            {
                return false;
            }

            Asked.Add($"{request.Width}x{request.Height}@{request.Zoom} [{string.Join('|', request.Arguments)}]");
            bool green = request.GetPropertyValue("--c") == "g" || (request.Arguments.Count == 1 && request.TryGetImage(request.Arguments[0], out _));
            int w = (int)Math.Ceiling(request.Width * request.Zoom), h = (int)Math.Ceiling(request.Height * request.Zoom);
            var pixels = new byte[w * h * 4];
            for (int i = 0; i < w * h; i++)
            {
                pixels[(i * 4) + (green ? 1 : 0)] = 255;
                pixels[(i * 4) + 3] = 255;
            }

            _drawn.Add(new RgbaImage(w, h, pixels));
            image = new ImageInfo(new ImageHandle(_drawn.Count), w, h);
            return true;
        }

        public RgbaImage? Resolve(ImageHandle handle) => _drawn[handle.Value - 1];
    }

    private static (InteractivePage Page, Worklet Host, Func<(int R, int G)> Pixel) Open(string body)
    {
        var host = new Worklet();
        var fonts = FontProviders.CreateDefault();
        InteractivePage page = InteractivePage.Create(MutableDocument.Parse("<!DOCTYPE html><body style='margin:0'>" + body), new HtmlPageOptions(fonts) { Images = host, ViewportWidth = W, ViewportHeight = H });
        var painter = new Painter();
        var list = new RetainedDisplayList();
        var options = new PaintOptions(W, H) { Fonts = fonts, Images = host };
        return (page, host, () =>
        {
            page.Repaint(painter, list, in options);
            byte[] p = DisplayListRasterizer.Render(list.Current, W, H, new RasterOptions { Images = host }).Pixels;
            int o = ((10 * W) + 10) * 4;
            return (p[o], p[o + 1]);
        });
    }

    [Theory]
    [InlineData("background-image:paint(fill, 1px 2px, f(a, b))", "40x20@1 [1px 2px|f(a, b)]")]
    [InlineData("border:solid 0 transparent;border-width:2px;border-image:paint(fill) 0 fill", "44x24@1 []")]
    [InlineData("mask-image:paint(fill);background:red", "40x20@1 []")]
    [InlineData("background-image:paint(fill);zoom:2", "40x20@2 []")]
    public void TheHostIsAskedForTheAreaAndItsBitmapIsDrawn(string style, string asked)
    {
        var (_, host, pixel) = Open("<div style='width:40px;height:20px;" + style + "'></div>");
        Assert.Equal((255, 0), pixel());
        Assert.Equal(asked, host.Asked[^1]);
    }

    [Fact]
    public void APropertyOnlyTheWorkletReadsPaintsAgainWhenItChanges()
    {
        var (page, host, pixel) = Open("<div id=d style='width:40px;height:20px;--c:r;background-image:paint(fill)'></div>");
        Assert.Equal((255, 0), pixel());
        page.MutableDocument!.GetElementById("d").SetAttribute("style", "width:40px;height:20px;--c:g;background-image:paint(fill)");
        page.Flush();
        Assert.Equal((0, 255), pixel());
    }

    [Fact]
    public void ARegisteredNameIsAskedForAfterInvalidation()
    {
        var (page, host, pixel) = Open("<div style='width:40px;height:20px;background-image:paint(fill)'></div>");
        pixel();
        int before = host.Asked.Count;
        page.InvalidatePaintImages();
        pixel();
        Assert.Equal(before + 1, host.Asked.Count);
    }

    [Fact]
    public void APictureTheWorkletAskedForPaintsAgainWhenItArrives()
    {
        var (page, host, pixel) = Open("<div style='width:40px;height:20px;background-image:paint(fill, p.png)'></div>");
        Assert.Equal((255, 0), pixel());
        host.PictureArrived = true;
        page.ImageAvailable();
        Assert.Equal((0, 255), pixel());
    }

    [Theory]
    [InlineData("paint( fill )", "paint(fill)")]
    [InlineData("paint(fill, 1px , {a})", "paint(fill, 1px, {a})")]
    [InlineData("paint()", "none")]
    [InlineData("paint(1px)", "none")]
    [InlineData("paint(fill,)", "none")]
    [InlineData("paint(fill a)", "none")]
    public void ComputedValueText(string value, string computed)
    {
        var (page, _, _) = Open("<div id=d style='background-image:" + value + "'></div>");
        Assert.Equal(computed, page.GetResolvedValue(page.MutableDocument!.GetElementById("d"), "background-image"));
    }
}
