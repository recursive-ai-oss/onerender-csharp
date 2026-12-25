using System.IO;
using OneImage;
using OneRender.Image;
using OneRender.Interaction;
using OneRender.Painting;
using RecursiveAI.OneHtml;
using Xunit;
using ImageInfo = OneRender.Painting.ImageInfo;

namespace OneRender.Tests;

/// <summary>
/// Pixels that change under a filter or behind a backdrop filter change others too: drawing only the damage over the last picture gives what
/// drawing all of it does.
/// </summary>
public class SpreadDamageTests
{
    private const string Canvas = "<canvas id=c width=100 height=100 style='position:absolute;left:40px;top:40px'></canvas>";
    private const string Bar = "<div style='position:fixed;left:0;top:0;width:400px;height:60px;backdrop-filter:blur(15px)'></div>";
    private const string Over = Canvas + Bar;
    private const string Filtered = "<div style='filter:blur(6px)'><div style='position:absolute;left:30px;top:30px;width:110px;height:110px;overflow:hidden'>" + Canvas + "</div></div>";
    private const string Shadow = "<div style='filter:drop-shadow(150px 20px 3px black)'>" + Canvas + "</div>";
    private const string Frame = "<iframe style='position:absolute;left:30px;top:30px;width:110px;height:110px;border:0;filter:blur(8px)' srcdoc=\"<body style=margin:0><img src=a style=display:block;width:110px;height:110px>\"></iframe>";

    private sealed class Bitmaps : IImageSource, IImageResolver
    {
        public RgbaImage Picture = Filled(255, 0, 0);

        public static RgbaImage Filled(byte r, byte g, byte b)
        {
            var picture = new RgbaImage(100, 100, new byte[100 * 100 * 4]);
            for (int i = 0; i < picture.Pixels.Length; i += 4)
            {
                (picture.Pixels[i], picture.Pixels[i + 1], picture.Pixels[i + 2], picture.Pixels[i + 3]) = (r, g, b, 255);
            }

            return picture;
        }

        public bool TryGetImage(string address, out ImageInfo image)
        {
            image = new ImageInfo(new ImageHandle(1), 100, 100);
            return true;
        }

        public bool TryGetCanvas(Node element, out ImageInfo image)
        {
            image = new ImageInfo(new ImageHandle(1), 100, 100);
            return true;
        }

        public RgbaImage? Resolve(ImageHandle handle) => Picture;
    }

    private static (InteractivePage, Painter, RetainedDisplayList, PaintOptions, Bitmaps) Page(string markup)
    {
        var bitmaps = new Bitmaps();
        InteractivePage p = InteractivePage.Create("<!DOCTYPE html><body style='margin:0;font:12px Liberation Sans'>" + markup, new(FontProviders.CreateDefault())
        {
            ViewportWidth = 400,
            ViewportHeight = 300,
            Images = bitmaps,
        });
        var painter = new Painter();
        var retained = new RetainedDisplayList();
        var options = new PaintOptions(400, 300) { Scroll = p.Page.Scroll, Images = bitmaps };
        p.Repaint(painter, retained, in options);
        return (p, painter, retained, options, bitmaps);
    }

    private static void DamageDrawsItAll(RetainedDisplayList retained, IImageResolver images, Action change)
    {
        var raster = new RasterOptions { Images = images };
        RgbaImage surface = DisplayListRasterizer.Render(retained.Current, 400, 300, raster);
        byte[] old = [.. surface.Pixels];
        retained.ClearDamage();
        change();
        DisplayListRasterizer.RenderDamage(retained.Current, surface, retained.Damage, raster);
        RgbaImage full = DisplayListRasterizer.Render(retained.Current, 400, 300, raster);
        Assert.False(full.Pixels.AsSpan().SequenceEqual(old), "nothing changed");
        int stale = 0;
        for (int i = 0; i < full.Pixels.Length; i++)
        {
            stale += full.Pixels[i] != surface.Pixels[i] ? 1 : 0;
        }

        Assert.True(stale == 0, $"{stale} bytes are old; damage {retained.Damage.Bounds}");
    }

    [Theory]
    [InlineData(Over)]
    [InlineData(Filtered)]
    [InlineData(Shadow)]
    [InlineData(Frame)]
    public void ABitmapThatChangedIsDrawnEverywhereItShows(string markup)
    {
        (InteractivePage _, Painter _, RetainedDisplayList retained, PaintOptions _, Bitmaps bitmaps) = Page(markup);
        DamageDrawsItAll(retained, bitmaps, () =>
        {
            bitmaps.Picture = Bitmaps.Filled(0, 0, 255);
            Assert.Equal(1, retained.InvalidateImage(new ImageHandle(1)));
        });

        // And with the host's own matrices.
        var damage = new DamageRegion();
        retained.Current.InvalidateImage(new ImageHandle(1), default(ReadOnlySpan<TransformOverride>), damage);
        Assert.False(damage.IsEmpty);

        retained.InvalidateImage(new ImageHandle(1));
        retained.ClearDamage();
        long start = GC.GetAllocatedBytesForCurrentThread();
        retained.InvalidateImage(new ImageHandle(1));
        Assert.Equal(0, GC.GetAllocatedBytesForCurrentThread() - start);
    }

    [Fact]
    public void WithoutSuchEffectsOnlyThePictureIsDamaged()
    {
        (InteractivePage _, Painter _, RetainedDisplayList retained, PaintOptions _, Bitmaps _) = Page(
            Canvas + "<div style='position:fixed;left:0;top:0;width:400px;height:60px;opacity:.5;background:#000'></div>");
        retained.ClearDamage();
        retained.InvalidateImage(new ImageHandle(1));
        Assert.Equal(1, retained.Damage.Count);
        Assert.Equal(new RectF(40, 40, 100, 100), retained.Damage[0]);
    }

    [Theory]
    [InlineData("<p id=t style='margin:40px 0 0 30px'>under the bar</p>" + Bar)]
    [InlineData("<div style='filter:blur(6px)'><p id=t style='margin:40px 0 0 30px;width:80px'>blurred</p></div>")]
    public void AnyOtherChangeUnderThemIsDrawnEverywhereToo(string markup)
    {
        (InteractivePage p, Painter painter, RetainedDisplayList retained, PaintOptions options, Bitmaps bitmaps) = Page(markup);
        foreach (string style in new[] { "color:red", "color:blue;font-weight:bold" })
        {
            DamageDrawsItAll(retained, bitmaps, () =>
            {
                p.SetAttribute(p.Page.Document.GetElementById("t"), "style", "margin:40px 0 0 30px;width:80px;" + style);
                p.Repaint(painter, retained, in options);
            });

            // A full paint into the list, as a host without patching makes it.
            DamageDrawsItAll(retained, bitmaps, () =>
            {
                p.SetAttribute(p.Page.Document.GetElementById("t"), "style", "margin:40px 0 0 30px;width:80px;color:green");
                p.Flush();
                new Painter().Paint(p.Page.Fragments, retained, in options);
            });
        }
    }

    [Theory]
    [InlineData("<img src=a style='position:absolute;left:40px;top:40px;width:100px;height:100px'>" + Bar)]
    [InlineData("<div style='filter:blur(6px)'><img src=a style='display:block;margin:40px;width:100px;height:100px'></div>")]
    public void ANewFrameOfAnAnimatedPictureIsDrawnEverywhereItShows(string markup)
    {
        var store = new ImageStore(_ => AnimatedImageTests.Gif(4, 0, (0, 10), (1, 10), (2, 10)));
        InteractivePage p = InteractivePage.Create("<!DOCTYPE html><body style=margin:0>" + markup, new(FontProviders.CreateDefault())
        {
            ViewportWidth = 400,
            ViewportHeight = 300,
            Images = store,
            Replaced = store,
        });
        var painter = new Painter();
        var retained = new RetainedDisplayList();
        var options = new PaintOptions(400, 300) { Scroll = p.Page.Scroll, Images = store };
        p.Advance(0);
        p.Repaint(painter, retained, in options);
        for (int step = 1; step <= 3; step++)
        {
            DamageDrawsItAll(retained, store, () =>
            {
                p.Advance((step * 100) + 5);
                p.Repaint(painter, retained, in options);
            });
        }
    }
}
