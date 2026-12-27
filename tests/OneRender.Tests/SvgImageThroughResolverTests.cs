using System.Text;
using OneRender.Image;
using OneRender.Painting;
using Xunit;

namespace OneRender.Tests;

/// <summary>CSS Images 3 §5.3: an SVG image is drawn at the size it is shown at, also when a host's own resolver hands the picture on.</summary>
public class SvgImageThroughResolverTests
{
    private sealed class HandsOn(ImageStore store) : IImageResolver
    {
        public RgbaImage? Resolve(ImageHandle handle) => store.Resolve(handle);
    }

    [Fact]
    public void ASmallDrawingShownLargeKeepsSharpEdges()
    {
        const string svg = "<svg xmlns='http://www.w3.org/2000/svg' width='2' height='2'><rect width='1' height='2' fill='#000'/></svg>";
        var store = new ImageStore(_ => Encoding.UTF8.GetBytes(svg), "http://t/");
        Assert.True(store.TryGetImage("a.svg", out ImageInfo info));
        var list = new DisplayList();
        list.DrawImage(new ItemId(1), info.Handle, default, new RectF(0, 0, 40, 40));
        RgbaImage drawn = DisplayListRasterizer.Render(list, 40, 40, new RasterOptions { Images = new HandsOn(store), Background = PaintColor.White });
        Assert.Equal(0, drawn.Pixels[(20 * 40 + 19) * 4]);
        Assert.Equal(255, drawn.Pixels[(20 * 40 + 20) * 4]);
    }
}
