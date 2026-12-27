using System.Buffers.Binary;
using System.IO;
using System.Text;
using OneImage;
using OneRender.Image;
using OneRender.Interaction;
using OneRender.Layout;
using OneRender.Painting;
using OneRender.Style;
using OneRender.TestSupport;
using Xunit;

namespace OneRender.Tests;

/// <summary>
/// Animated GIF and WebP: frames follow their delays with the browsers' 100 ms floor for 10 ms and less, loops play as often as the file
/// says, a repaint happens only when a frame changes, and an image nobody can see waits.
/// </summary>
public class AnimatedImageTests
{
    private static readonly (byte R, byte G, byte B)[] Palette = [(255, 0, 0), (0, 200, 0), (0, 0, 255), (255, 255, 0)];

    // A GIF89a with a 4 colour palette; every frame is one solid palette colour. loop < 0 writes no NETSCAPE2.0 block (plays once).
    internal static byte[] Gif(int size, int loop, params (int Colour, int DelayCs)[] frames)
    {
        var o = new List<byte>();
        o.AddRange(Encoding.ASCII.GetBytes("GIF89a"));
        o.AddRange([(byte)size, 0, (byte)size, 0, 0x81, 0, 0]);
        foreach ((byte r, byte g, byte b) in Palette)
        {
            o.AddRange([r, g, b]);
        }

        if (loop >= 0)
        {
            o.AddRange([0x21, 0xFF, 11]);
            o.AddRange(Encoding.ASCII.GetBytes("NETSCAPE2.0"));
            o.AddRange([3, 1, (byte)loop, (byte)(loop >> 8), 0]);
        }

        foreach ((int colour, int delay) in frames)
        {
            o.AddRange([0x21, 0xF9, 4, 0, (byte)delay, (byte)(delay >> 8), 0, 0]);
            o.AddRange([0x2C, 0, 0, 0, 0, (byte)size, 0, (byte)size, 0, 0, 2]);
            byte[] lzw = Lzw(colour, size * size);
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

    // Minimum code size 2: codes are three bits wide. A clear code every second pixel keeps the table from ever needing a fourth bit.
    private static byte[] Lzw(int colour, int pixels)
    {
        var bits = new List<(int Code, int Width)>();
        for (int i = 0; i < pixels; i++)
        {
            if (i % 2 == 0)
            {
                bits.Add((4, 3));
            }

            bits.Add((colour, 3));
        }

        bits.Add((5, 3));
        var bytes = new List<byte>();
        int acc = 0, have = 0;
        foreach ((int code, int width) in bits)
        {
            acc |= code << have;
            have += width;
            while (have >= 8)
            {
                bytes.Add((byte)acc);
                acc >>= 8;
                have -= 8;
            }
        }

        if (have > 0)
        {
            bytes.Add((byte)acc);
        }

        return [.. bytes];
    }

    // An animated WebP from lossless single-frame files: the container of the WebP specification (VP8X, ANIM, one ANMF per frame).
    private static byte[] AnimatedWebP(int size, int loopCount, params (int Colour, int DelayMs)[] frames)
    {
        var body = new List<byte>();
        body.AddRange(Encoding.ASCII.GetBytes("WEBP"));
        Chunk(body, "VP8X", [0x12, 0, 0, 0, (byte)(size - 1), 0, 0, (byte)(size - 1), 0, 0]);
        Chunk(body, "ANIM", [0xFF, 0xFF, 0xFF, 0xFF, (byte)loopCount, (byte)(loopCount >> 8)]);
        foreach ((int colour, int delay) in frames)
        {
            (byte r, byte g, byte b) = Palette[colour];
            var px = new Rgba32[size * size];
            Array.Fill(px, new Rgba32(r, g, b, 255));
            string path = Path.Combine(Path.GetTempPath(), "anim-" + Guid.NewGuid().ToString("N") + ".webp");
            try
            {
                OneImage.Image.FromPixels<Rgba32>(px, size, size).Save(path, new SaveOptions());
                byte[] file = File.ReadAllBytes(path);
                var anmf = new List<byte> { 0, 0, 0, 0, 0, 0, (byte)(size - 1), 0, 0, (byte)(size - 1), 0, 0, (byte)delay, (byte)(delay >> 8), (byte)(delay >> 16), 0b00000010 };
                // The picture data of the single-frame file: everything after its 12-byte RIFF header, which is the frame's own chunks.
                anmf.AddRange(file.AsSpan(12).ToArray());
                Chunk(body, "ANMF", [.. anmf]);
            }
            finally
            {
                File.Delete(path);
            }
        }

        var all = new List<byte>(Encoding.ASCII.GetBytes("RIFF"));
        all.AddRange(BitConverter.GetBytes(body.Count));
        all.AddRange(body);
        return [.. all];
    }

    private static void Chunk(List<byte> o, string id, byte[] data)
    {
        o.AddRange(Encoding.ASCII.GetBytes(id));
        var len = new byte[4];
        BinaryPrimitives.WriteInt32LittleEndian(len, data.Length);
        o.AddRange(len);
        o.AddRange(data);
        if (data.Length % 2 == 1)
        {
            o.Add(0);
        }
    }

    private sealed class Harness
    {
        public readonly ImageStore Store;
        public readonly InteractivePage Page;
        public readonly Painter Painter = new();
        public readonly RetainedDisplayList List = new();
        public readonly PaintOptions Paint;

        public Harness(byte[] file, string body = "<img id=i src=a style='display:block'>", double height = 40)
        {
            Store = new ImageStore(a => a == "a" ? file : null);
            Page = InteractivePage.Create("<!DOCTYPE html><body style='margin:0'>" + body, new HtmlPageOptions(FontProviders.CreateDefault())
            {
                ViewportWidth = 40,
                ViewportHeight = height,
                Images = Store,
                Replaced = Store,
                Scrollbars = ScrollbarMode.Hidden,
            });
            Paint = new PaintOptions(40, height) { Scroll = Page.Page.Scroll, Images = Store };
            Page.Repaint(Painter, List, in Paint);
            List.ClearDamage();
        }

        // Advances to the time, repaints when the page asked for it, and returns the pixel at (x, y) as the rasterizer draws it.
        public (InputOutcome Outcome, int R, int G, int B) At(double ms, int x = 1, int y = 1)
        {
            InputOutcome o = Page.Advance(ms);
            if ((o & InputOutcome.Animated) != 0)
            {
                Page.Repaint(Painter, List, in Paint);
            }

            RgbaImage img = DisplayListRasterizer.Render(List.Current, 40, 40, new RasterOptions { Images = Store });
            int at = (((y * img.Width) + x) * 4);
            return (o, img.Pixels[at], img.Pixels[at + 1], img.Pixels[at + 2]);
        }
    }

    [Fact]
    public void AGifShowsEachFrameForItsDelayAndLoopsForever()
    {
        var h = new Harness(Gif(4, 0, (0, 10), (1, 20), (2, 30)));
        Assert.Equal((255, 0, 0), Rgb(h.At(0)));
        Assert.Equal((255, 0, 0), Rgb(h.At(90)));
        (InputOutcome change, int r, int g, int b) = h.At(110);
        Assert.Equal((0, 200, 0), (r, g, b));
        Assert.NotEqual(InputOutcome.None, change & InputOutcome.Animated);
        Assert.Equal((0, 200, 0), Rgb(h.At(290)));
        Assert.Equal((0, 0, 255), Rgb(h.At(310)));
        Assert.Equal((0, 0, 255), Rgb(h.At(590)));
        Assert.Equal((255, 0, 0), Rgb(h.At(610))); // 600 ms is one round of 100 + 200 + 300
        Assert.Equal((0, 200, 0), Rgb(h.At(1350))); // later rounds keep going
    }

    // Lossless WebP is exact to within the encoder's rounding of a flat colour.
    private static (int, int, int) Rgb((InputOutcome Outcome, int R, int G, int B) p) => (Snap(p.R), Snap(p.G), Snap(p.B));

    private static int Snap(int v) => v < 8 ? 0 : v > 247 ? 255 : v;

    // Frames are written over the old ones in the list: nothing else is painted again, on a page with boxes painted from their parts too.
    [Theory]
    [InlineData("")]
    [InlineData("<iframe style='display:block;width:20px;height:8px;border:0' srcdoc='<img src=a style=display:block>'></iframe>")]
    [InlineData("<svg width=20 height=8 style='display:block'><image width=20 height=8 href=a /></svg>")]
    public void ANewFrameIsPatchedIntoTheListAndEqualsAFullPaint(string frame)
    {
        var h = new Harness(Gif(4, 0, (0, 10), (1, 10), (2, 10)), "<img id=i src=a style='display:block'><div style='width:30px;height:8px;background:url(a)'></div>"
            + "<div style='width:30px;overflow:hidden;white-space:nowrap;text-overflow:ellipsis'>a long line cut short</div>" + frame);
        h.At(0);
        int before = h.Painter.PatchedPaints;
        for (int step = 1; step <= 6; step++)
        {
            h.List.ClearDamage();
            h.At((step * 100) + 5);
            Assert.False(h.List.Damage.IsEmpty);
            var full = new RetainedDisplayList();
            PaintOptions framed = h.Paint with { Frames = h.Page.Page.NestedFrames };
            new Painter().Paint(h.Page.Page.Fragments, full, in framed);
            Assert.Equal(full.Current.Count, h.List.Current.Count);
            for (int k = 0; k < full.Current.Count; k++)
            {
                Assert.Equal((full.Current[k].Id, full.Current[k].ContentHash, full.Current[k].RootBounds), (h.List.Current[k].Id, h.List.Current[k].ContentHash, h.List.Current[k].RootBounds));
            }
        }

        Assert.Equal(before + 6, h.Painter.PatchedPaints);
    }

    [Fact]
    public void AnAdvanceThatChangesNoFrameDrawsNothingAndTheNextFrameTimeIsKnown()
    {
        var h = new Harness(Gif(4, 0, (0, 20), (1, 20)));
        h.At(0);
        (InputOutcome o, _, _, _) = h.At(50);
        Assert.Equal(InputOutcome.None, o & (InputOutcome.Animated | InputOutcome.Relaid));
        Assert.True(h.List.Damage.IsEmpty);
        Assert.Equal(200, h.Page.NextImageFrameTime);
        Assert.True(h.Page.IsAnimating);
        h.At(210);
        Assert.False(h.List.Damage.IsEmpty); // the frame change damaged the image's box
    }

    [Fact]
    public void ADelayOfTwentyMillisecondsOrLessShowsForOneHundredAndFiftyIsKept()
    {
        var h = new Harness(Gif(4, 0, (0, 0), (1, 2)));
        Assert.Equal((255, 0, 0), Rgb(h.At(0)));
        Assert.Equal((255, 0, 0), Rgb(h.At(99)));
        Assert.Equal((0, 200, 0), Rgb(h.At(101)));
        Assert.Equal((0, 200, 0), Rgb(h.At(199)));
        Assert.Equal((255, 0, 0), Rgb(h.At(201)));

        var g = new Harness(Gif(4, 0, (0, 5), (1, 5)));
        Assert.Equal((255, 0, 0), Rgb(g.At(0)));
        Assert.Equal((0, 200, 0), Rgb(g.At(60)));
        Assert.Equal((255, 0, 0), Rgb(g.At(110)));
    }

    [Fact]
    public void ALoopCountPlaysThatManyTimesMoreThenRestsOnTheLastFrameAndTheIdlePageStopsAsking()
    {
        // NETSCAPE2.0 stores the repeats after the first play: 1 means two plays.
        var h = new Harness(Gif(4, 1, (0, 10), (1, 10)));
        h.At(0);
        Assert.Equal((255, 0, 0), Rgb(h.At(210))); // second play, first frame
        Assert.Equal((0, 200, 0), Rgb(h.At(310)));
        Assert.Equal((0, 200, 0), Rgb(h.At(400))); // finished: the last frame stays
        Assert.Equal((0, 200, 0), Rgb(h.At(60_000)));
        Assert.False(h.Page.IsAnimating);
        Assert.Equal(double.PositiveInfinity, h.Page.NextImageFrameTime);
        Assert.Equal(InputOutcome.None, h.Page.Advance(61_000) & (InputOutcome.Animated | InputOutcome.Relaid));
    }

    [Fact]
    public void AGifWithoutALoopBlockPlaysOnce()
    {
        var h = new Harness(Gif(4, -1, (0, 10), (1, 10)));
        h.At(0);
        Assert.Equal((0, 200, 0), Rgb(h.At(250)));
        Assert.Equal((0, 200, 0), Rgb(h.At(5000)));
        Assert.False(h.Page.IsAnimating);
    }

    [Fact]
    public void AnImageOutsideTheViewportWaitsAndPicksUpWhereItStoppedWhenScrolledIn()
    {
        var h = new Harness(Gif(4, 0, (0, 10), (1, 10)), "<div style='height:300px'></div><img id=i src=a style='display:block'>", 40);
        h.At(0);
        Assert.False(h.Page.IsAnimating); // nothing in view animates
        Assert.Equal(double.PositiveInfinity, h.Page.NextImageFrameTime);
        Assert.Equal(InputOutcome.None, h.Page.Advance(5000) & InputOutcome.Animated);
        h.Page.ScrollViewportTo(0, 300);
        h.Painter.PatchScroll(h.List); // what a host does on InputOutcome.Scrolled
        Assert.True(h.Page.IsAnimating);
        Assert.Equal((255, 0, 0), Rgb(h.At(5050, 1, 37))); // the 5 s offscreen were not played: still the first frame
        Assert.Equal((0, 200, 0), Rgb(h.At(5150, 1, 37)));
    }

    [Fact]
    public void APausedHostHoldsTheFrameAndLosesNoTimeToTheGap()
    {
        var h = new Harness(Gif(4, 0, (0, 10), (1, 10)));
        h.At(0);
        h.Page.AnimationsPaused = true;
        Assert.Equal((255, 0, 0), Rgb(h.At(5000)));
        Assert.False(h.Page.IsAnimating);
        h.Page.AnimationsPaused = false;
        Assert.Equal((255, 0, 0), Rgb(h.At(5050)));
        Assert.Equal((0, 200, 0), Rgb(h.At(5150)));
    }

    [Fact]
    public void ReducedMotionDoesNotStopAnImage()
    {
        // Browsers keep animating images under prefers-reduced-motion; the setting is for the page's own animations.
        var store = new ImageStore(_ => Gif(4, 0, (0, 10), (1, 10)));
        InteractivePage p = InteractivePage.Create("<!DOCTYPE html><body style='margin:0'><img src=a style='display:block'>", new HtmlPageOptions(FontProviders.CreateDefault())
        {
            ViewportWidth = 40,
            ViewportHeight = 40,
            Images = store,
            Replaced = store,
            PrefersReducedMotion = true,
        });
        p.Advance(0);
        Assert.NotEqual(InputOutcome.None, p.Advance(150) & InputOutcome.Animated);
    }

    [Fact]
    public void AnAnimatedWebPPlaysLikeAGif()
    {
        var h = new Harness(AnimatedWebP(4, 0, (0, 100), (2, 200)));
        Assert.Equal((255, 0, 0), Rgb(h.At(0)));
        Assert.Equal((0, 0, 255), Rgb(h.At(150)));
        Assert.Equal((255, 0, 0), Rgb(h.At(320))); // 300 ms round, loop count 0 is forever
    }

    [Fact]
    public void AnAnimatedWebPWithALoopCountPlaysThatOftenAndRests()
    {
        var h = new Harness(AnimatedWebP(4, 2, (0, 100), (2, 100)));
        h.At(0);
        Assert.Equal((255, 0, 0), Rgb(h.At(250))); // second play
        Assert.Equal((0, 0, 255), Rgb(h.At(450))); // done after 400 ms, resting on the last frame
        Assert.Equal((0, 0, 255), Rgb(h.At(9000)));
        Assert.False(h.Page.IsAnimating);
    }

    [Fact]
    public void AStillImageNeverAsksForFrames()
    {
        var h = new Harness(Gif(4, 0, (0, 10)));
        h.At(0);
        Assert.False(h.Page.IsAnimating);
        Assert.Equal(double.PositiveInfinity, h.Page.NextImageFrameTime);
    }
}
