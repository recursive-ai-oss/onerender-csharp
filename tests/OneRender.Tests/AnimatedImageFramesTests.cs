using System.Text;
using OneRender.Image;
using OneRender.Interaction;
using OneRender.Layout;
using OneRender.Painting;
using OneRender.Style;
using OneRender.TestSupport;
using Xunit;

namespace OneRender.Tests;

/// <summary>
/// Animated images inside iframe, object and embed documents follow the same clock as the page that embeds them, and GIF frames are
/// composited as GIF89a says (disposal methods and transparent pixels).
/// </summary>
public class AnimatedImageFramesTests
{
    private static readonly (byte R, byte G, byte B)[] Palette = [(255, 0, 0), (0, 200, 0), (0, 0, 255), (255, 255, 0)];

    /// <summary>One GIF frame: a rectangle of palette indices (row by row), what happens to it afterwards, how long it shows and its transparent index.</summary>
    internal readonly record struct GifFrame(int X, int Y, int Width, int Height, int[] Pixels, int Disposal, int DelayCs, int Transparent = -1);

    internal static GifFrame Solid(int x, int y, int w, int h, int colour, int disposal, int delayCs = 100, int transparent = -1)
    {
        var px = new int[w * h];
        Array.Fill(px, colour);
        return new GifFrame(x, y, w, h, px, disposal, delayCs, transparent);
    }

    // A GIF89a on a size x size screen with a four colour global table that loops forever. Codes are 3 bits wide with a clear code after every
    // second pixel, so the table never grows past the width.
    internal static byte[] Gif(int size, params GifFrame[] frames)
    {
        var o = new List<byte>();
        o.AddRange(Encoding.ASCII.GetBytes("GIF89a"));
        o.AddRange([(byte)size, 0, (byte)size, 0, 0x81, 0, 0]);
        foreach ((byte r, byte g, byte b) in Palette)
        {
            o.AddRange([r, g, b]);
        }

        o.AddRange([0x21, 0xFF, 11]);
        o.AddRange(Encoding.ASCII.GetBytes("NETSCAPE2.0"));
        o.AddRange([3, 1, 0, 0, 0]);
        foreach (GifFrame f in frames)
        {
            int packed = (f.Disposal << 2) | (f.Transparent >= 0 ? 1 : 0);
            o.AddRange([0x21, 0xF9, 4, (byte)packed, (byte)f.DelayCs, (byte)(f.DelayCs >> 8), (byte)Math.Max(0, f.Transparent), 0]);
            o.AddRange([0x2C, (byte)f.X, 0, (byte)f.Y, 0, (byte)f.Width, 0, (byte)f.Height, 0, 0, 2]);
            byte[] lzw = Lzw(f.Pixels);
            for (int i = 0; i < lzw.Length; i += 255)
            {
                int n = Math.Min(255, lzw.Length - i);
                o.Add((byte)n);
                o.AddRange(lzw.AsSpan(i, n).ToArray());
            }

            o.Add(0);
        }

        o.Add(0x3B);
        return [.. o];
    }

    private static byte[] Lzw(int[] pixels)
    {
        var bytes = new List<byte>();
        int acc = 0, have = 0;
        void Put(int code)
        {
            acc |= code << have;
            have += 3;
            while (have >= 8)
            {
                bytes.Add((byte)acc);
                acc >>= 8;
                have -= 8;
            }
        }

        for (int i = 0; i < pixels.Length; i++)
        {
            if (i % 2 == 0)
            {
                Put(4);
            }

            Put(pixels[i]);
        }

        Put(5);
        if (have > 0)
        {
            bytes.Add((byte)acc);
        }

        return [.. bytes];
    }

    // The test pictures; each frame shows for one second.
    internal static byte[] RestoreToBackground() => Gif(8, Solid(0, 0, 8, 8, 0, 0), Solid(2, 2, 4, 4, 2, 2), Solid(0, 0, 2, 2, 1, 0));

    internal static byte[] RestoreToPrevious() => Gif(8, Solid(0, 0, 8, 8, 0, 0), Solid(2, 2, 4, 4, 2, 3), Solid(0, 0, 2, 2, 1, 0));

    internal static byte[] TransparentPixels()
    {
        var px = new int[64];
        Array.Fill(px, 3);
        px[0] = px[1] = px[8] = px[9] = 2;
        return Gif(8, Solid(0, 0, 8, 8, 0, 0), new GifFrame(0, 0, 8, 8, px, 0, 100, 3));
    }

    // The page paints on white, the colour a cleared GIF pixel lets through.
    private static (int R, int G, int B) Pixel(RgbaImage img, int x, int y)
    {
        int at = ((y * img.Width) + x) * 4;
        return (Snap(img.Pixels[at]), Snap(img.Pixels[at + 1]), Snap(img.Pixels[at + 2]));
    }

    private static int Snap(int v) => v < 8 ? 0 : v > 247 ? 255 : v;

    private sealed class Harness
    {
        public readonly ImageStore Store;
        public readonly InteractivePage Page;
        public readonly Painter Painter = new();
        public readonly RetainedDisplayList List = new();
        public readonly PaintOptions Paint;

        public Harness(byte[] gif, string body)
        {
            const string doc = "<!DOCTYPE html><body style='margin:0;background:#fff'><img src='a.gif' style='display:block'>";
            Store = new ImageStore(a => a.EndsWith("a.gif", StringComparison.Ordinal) ? gif : a.EndsWith("doc.html", StringComparison.Ordinal) ? Encoding.UTF8.GetBytes(doc) : null);
            Page = InteractivePage.Create("<!DOCTYPE html><body style='margin:0;background:#fff'>" + body, new HtmlPageOptions(FontProviders.CreateDefault())
            {
                ViewportWidth = 40,
                ViewportHeight = 40,
                BaseUrl = "https://t.example/",
                Images = Store,
                Replaced = Store,
                Scrollbars = ScrollbarMode.Hidden,
            });
            Paint = new PaintOptions(40, 40) { Scroll = Page.Page.Scroll, Images = Store };
            Page.Repaint(Painter, List, in Paint);
            List.ClearDamage();
        }

        public RgbaImage At(double ms)
        {
            InputOutcome o = Page.Advance(ms);
            if ((o & InputOutcome.Animated) != 0)
            {
                Page.Repaint(Painter, List, in Paint);
            }

            return DisplayListRasterizer.Render(List.Current, 40, 40, new RasterOptions { Images = Store });
        }
    }

    [Theory]
    [InlineData("<iframe src='doc.html' style='border:0;width:20px;height:20px;display:block'></iframe>")]
    [InlineData("<object data='doc.html' type='text/html' style='width:20px;height:20px;display:block'></object>")]
    [InlineData("<embed src='doc.html' type='text/html' style='width:20px;height:20px;display:block'>")]
    public void AnAnimatedImageInANestedDocumentPlaysWithThePageClock(string body)
    {
        var h = new Harness(AnimatedImageTests.Gif(4, 0, (0, 10), (1, 20), (2, 30)), body);
        Assert.Equal((255, 0, 0), Pixel(h.At(0), 1, 1));
        Assert.Equal((255, 0, 0), Pixel(h.At(90), 1, 1));
        Assert.Equal((0, 200, 0), Pixel(h.At(110), 1, 1));
        Assert.Equal((0, 0, 255), Pixel(h.At(310), 1, 1));
        Assert.Equal((255, 0, 0), Pixel(h.At(610), 1, 1));
        Assert.True(h.Page.IsAnimating);
        Assert.True(h.Page.NextImageFrameTime < double.PositiveInfinity);
    }

    [Fact]
    public void AnAnimatedImageInANestedDocumentOutOfViewWaits()
    {
        var h = new Harness(AnimatedImageTests.Gif(4, 0, (0, 10), (1, 10)),
            "<div style='height:300px'></div><iframe src='doc.html' style='border:0;width:20px;height:20px;display:block'></iframe>");
        h.At(0);
        Assert.False(h.Page.IsAnimating);
    }

    [Fact]
    public void RestoreToBackgroundClearsTheFrameRectangleToTransparent()
    {
        var h = new Harness(RestoreToBackground(), "<img src='a.gif' style='display:block'>");
        RgbaImage first = h.At(0);
        Assert.Equal((255, 0, 0), Pixel(first, 3, 3));
        RgbaImage second = h.At(1100);
        Assert.Equal((0, 0, 255), Pixel(second, 3, 3));
        Assert.Equal((255, 0, 0), Pixel(second, 7, 7));
        RgbaImage third = h.At(2100);
        Assert.Equal((255, 255, 255), Pixel(third, 3, 3)); // the blue rectangle was cleared, not left and not painted red again
        Assert.Equal((0, 200, 0), Pixel(third, 0, 0));
        Assert.Equal((255, 0, 0), Pixel(third, 7, 7));
    }

    [Fact]
    public void RestoreToPreviousBringsBackWhatWasThereBeforeTheFrame()
    {
        var h = new Harness(RestoreToPrevious(), "<img src='a.gif' style='display:block'>");
        h.At(0);
        Assert.Equal((0, 0, 255), Pixel(h.At(1100), 3, 3));
        RgbaImage third = h.At(2100);
        Assert.Equal((255, 0, 0), Pixel(third, 3, 3));
        Assert.Equal((0, 200, 0), Pixel(third, 0, 0));
    }

    [Fact]
    public void TransparentPixelsOfALaterFrameLetThePreviousOnesShowThrough()
    {
        var h = new Harness(TransparentPixels(), "<img src='a.gif' style='display:block'>");
        h.At(0);
        RgbaImage second = h.At(1100);
        Assert.Equal((0, 0, 255), Pixel(second, 0, 0));
        Assert.Equal((255, 0, 0), Pixel(second, 5, 5));
    }
}
