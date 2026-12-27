using OneRender.Image;
using OneRender.Interaction;
using OneRender.Layout;
using OneRender.Painting;
using Xunit;

namespace OneRender.Tests;

/// <summary>An inline svg's image drawn by a rasterizer whose resolver is not an ImageStore, as a host that wraps its store has.</summary>
public class SvgImageResolverTests
{
    private sealed class Wrapper(ImageStore store) : IImageResolver
    {
        public RgbaImage? Resolve(ImageHandle handle) => store.Resolve(handle);
    }

    private static readonly byte[] Green = HtmlRender.ToImage("<body style='margin:0;background:#080'>", new HtmlRenderOptions { Width = 4, Height = 4 }).ToPng();

    [Theory]
    [InlineData("href")]
    [InlineData("xlink:href")]
    public void ThePictureIsDrawnThroughTheResolver(string attribute)
    {
        var store = new ImageStore(_ => Green, "http://a/");
        string html = "<!DOCTYPE html><body style='margin:0'><svg width=50 height=50 style='display:block'><rect width=50 height=50 fill=red /><image width=50 height=50 " + attribute + "='g.png' /></svg>";
        InteractivePage page = Ix.Page(html, 50, 50, "");
        var list = new DisplayList();
        var paint = new PaintOptions(50, 50) { Images = store };
        new Painter().Paint(page.Page.Fragments, list, in paint);
        RgbaImage drawn = DisplayListRasterizer.Render(list, 50, 50, new RasterOptions { Images = new Wrapper(store) });
        int at = ((25 * drawn.Width) + 25) * 4;
        Assert.True(drawn.Pixels[at] < 64 && drawn.Pixels[at + 1] > 96);
    }

    [Theory]
    [InlineData("auto")]
    [InlineData("min-content")]
    public void AStyledAutoSizeOfAnImageWinsOverItsAttributes(string size)
    {
        var store = new ImageStore(_ => Green, "http://a/");
        string html = "<!DOCTYPE html><body style='margin:0'><svg width=50 height=50 style='display:block'><image width=40 height=40 style='width:" + size + ";height:" + size + "' href='g.png' /></svg>";
        RgbaImage drawn = HtmlRender.ToImage(html, new HtmlRenderOptions { Width = 50, Height = 50, BaseUrl = "http://a/", Resources = _ => Green });
        // The picture is 4 px square.
        Assert.True(drawn.Pixels[((2 * drawn.Width) + 2) * 4] < 64);
        Assert.True(drawn.Pixels[((20 * drawn.Width) + 20) * 4] > 192);
    }
}
