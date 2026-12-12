using OneImage;
using OneRender.Image;

namespace OneRender.Tests;

/// <summary>
/// An axis-aligned box whose edges fall on device pixels paints exactly those pixels: no anti-aliased fringe outside a corner or an edge
/// (CSS Backgrounds 3 paints a rectangle's edges where its geometry puts them; browsers snap box edges to device pixels).
/// </summary>
public class EdgeCrispTests
{
    private static RgbaImage Render(string body, int w, int h, float dpr) =>
        HtmlRender.ToImage("<!DOCTYPE html><html><body style='margin:0'>" + body, new HtmlRenderOptions { Width = w, Height = h, DevicePixelRatio = dpr });

    private static (byte R, byte G, byte B) Px(RgbaImage img, int x, int y)
    {
        int o = ((y * img.Width) + x) * 4;
        return (img.Pixels[o], img.Pixels[o + 1], img.Pixels[o + 2]);
    }

    [Theory]
    [InlineData(1f)]
    [InlineData(2f)]
    [InlineData(1.5f)]
    public void ABoxAtIntegerCoordinatesHasNoFringe(float dpr)
    {
        // 50x50 CSS px at (200,20): device edges fall on integers at every ratio here.
        RgbaImage img = Render("<div style='position:absolute;left:200px;top:20px;width:50px;height:50px;background:#f00'></div>", 300, 100, dpr);
        int x0 = (int)(200 * dpr), y0 = (int)(20 * dpr), x1 = (int)(250 * dpr), y1 = (int)(70 * dpr);
        for (int y = y0 - 2; y < y1 + 2; y++)
        {
            for (int x = x0 - 2; x < x1 + 2; x++)
            {
                bool inside = x >= x0 && x < x1 && y >= y0 && y < y1;
                (byte, byte, byte) want = inside ? ((byte)255, (byte)0, (byte)0) : ((byte)255, (byte)255, (byte)255);
                Assert.True(Px(img, x, y) == want, "pixel (" + x + "," + y + ") is " + Px(img, x, y) + ", expected " + want);
            }
        }
    }

    [Theory]
    [InlineData(1f)]
    [InlineData(2f)]
    [InlineData(1.5f)]
    public void AnInteractivePageShowsTheSameCrispBox(float dpr)
    {
        var (page, painter, list, options) = ScrollCostTests.Open("<!DOCTYPE html><body style='margin:0'><div style='position:absolute;left:200px;top:20px;width:50px;height:50px;background:#f00'></div></body>");
        var ro = new RasterOptions { DevicePixelRatio = dpr };
        RgbaImage img = DisplayListRasterizer.Render(list.Current, (int)(600 * dpr), (int)(400 * dpr), ro);
        Assert.Equal(((byte)255, (byte)255, (byte)255), Px(img, (int)(200 * dpr) - 1, (int)(20 * dpr) - 1));
        Assert.Equal(((byte)255, (byte)0, (byte)0), Px(img, (int)(200 * dpr), (int)(20 * dpr)));
    }

    [Fact]
    public void ABorderedBoxAtIntegerCoordinatesHasCrispInnerAndOuterCorners()
    {
        RgbaImage img = Render("<div style='position:absolute;left:20px;top:20px;width:100px;height:60px;border:1px solid #000;box-sizing:content-box'></div>", 200, 120, 1f);
        // Outer box is 102x62 at (20,20); border pixels are black, the corners included.
        Assert.Equal(((byte)0, (byte)0, (byte)0), Px(img, 20, 20));
        Assert.Equal(((byte)0, (byte)0, (byte)0), Px(img, 121, 81));
        Assert.Equal(((byte)255, (byte)255, (byte)255), Px(img, 19, 19));
        Assert.Equal(((byte)255, (byte)255, (byte)255), Px(img, 122, 82));
        Assert.Equal(((byte)255, (byte)255, (byte)255), Px(img, 21, 21));
        Assert.Equal(((byte)255, (byte)255, (byte)255), Px(img, 120, 80));
    }
}
