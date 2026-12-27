using System.Linq;
using System.Threading.Tasks;
using OneRender.Image;
using OneRender.Interaction;
using OneRender.Layout;
using OneRender.Painting;
using OneRender.Tree;
using Xunit;

namespace OneRender.Tests;

/// <summary>The glyph outlines kept between drawings: repeated draws allocate little, pixels do not change, and the store stays in bounds.</summary>
public class GlyphPathCacheTests
{
    private const int W = 600, H = 400;

    private static readonly string Text = ScrollCostTests.Doc(string.Concat(Enumerable.Range(0, 12).Select(i =>
        $"<p style='margin:4px;font-size:{13 + (i % 4)}px'>Row {i}: the quick brown fox jumps over the lazy dog, <b>boldly \u2605</b> and <i>slanted</i>.</p>"
        + "<p style='margin:2px;letter-spacing:-3px'>overlapping glyphs WAVY</p>"))
        + "<div style='position:absolute;left:380px;top:20px;transform:rotate(90deg)'>turned a quarter</div>"
        + "<div style='position:absolute;left:300px;top:120px;font-size:30px;text-shadow:2px 3px 4px #c00'>shadowed</div>");

    private static DisplayList Open()
    {
        var fonts = FontProviders.CreateDefault();
        var page = InteractivePage.Create(Text, new HtmlPageOptions(fonts) { ViewportWidth = W, ViewportHeight = H });
        var painter = new Painter();
        var list = new RetainedDisplayList();
        var options = new PaintOptions(W, H) { Fonts = fonts, Scroll = page.Page.Scroll };
        page.Repaint(painter, list, in options);
        return list.Current;
    }

    private static RgbaImage Blank(int width, int height) => new(width, height, new byte[width * height * 4]);

    [Fact]
    public void ARegionDrawnAgainAllocatesLittle()
    {
        DisplayList list = Open();
        RgbaImage strip = Blank(W, 200);
        DisplayListRasterizer.RenderWindow(list, strip, 0, 40);
        byte[] first = strip.Pixels.ToArray();
        // The arrays the blur of the shadow works in are pooled for each thread it runs on, and the glyph path store is shared with tests that
        // clear it while this one runs, so a drawing now and then still refills one of them: the cheapest of several drawings is what a
        // drawing costs once nothing needs refilling. A drawing that allocates every time still fails.
        long[] allocated = new long[9];
        for (int i = -6; i < allocated.Length; i++)
        {
            long before = GC.GetAllocatedBytesForCurrentThread();
            DisplayListRasterizer.RenderWindow(list, strip, 0, 40);
            if (i >= 0)
            {
                allocated[i] = GC.GetAllocatedBytesForCurrentThread() - before;
            }
        }

        Assert.Equal(first, strip.Pixels);
        Assert.True(allocated.Min() < 32 * 1024, $"{string.Join(", ", allocated)} bytes");
    }

    [Theory]
    [InlineData(1f)]
    [InlineData(2f)]
    public void BandsDrawnAtOnceHaveThePixelsOfTheWholeSurface(float dpr)
    {
        DisplayList list = Open();
        var options = new RasterOptions { DevicePixelRatio = dpr };
        int width = (int)(W * dpr), height = (int)(H * dpr);
        GlyphPathCache.Clear();
        RgbaImage whole = DisplayListRasterizer.Render(list, width, height, options);
        for (int round = 0; round < 3; round++)
        {
            // The first round fills the store from all threads at once.
            GlyphPathCache.Clear();
            for (int again = 0; again < 2; again++)
            {
                Parallel.For(0, 8, i =>
                {
                    int top = height * i / 8, rows = (height * (i + 1) / 8) - top;
                    RgbaImage band = Blank(width, rows);
                    DisplayListRasterizer.RenderWindow(list, band, 0, top, options: options);
                    Assert.True(whole.Pixels.AsSpan(top * width * 4, band.Pixels.Length).SequenceEqual(band.Pixels), $"band {i}");
                });
            }
        }
    }

    [Fact]
    public void TheStoreStaysUnderItsLimitAndRefusesAHugeRun()
    {
        var paths = new GlyphPaths([], null);
        var key = new GlyphRunKey(-1, 1f, 0f, false, false, false);
        PlacedGlyph[] huge = [new(1, 2, 3)];
        int hugeHash = GlyphPathCache.Hash(in key, huge);
        GlyphPathCache.Store(hugeHash, in key, huge, paths, GlyphPathCache.MaxEntryBytes);
        Assert.Null(GlyphPathCache.Find(hugeHash, in key, huge));

        for (int i = 0; i < 4 * GlyphPathCache.MaxBytes / GlyphPathCache.MaxEntryBytes; i++)
        {
            PlacedGlyph[] run = [new(i, 0, 0)];
            int hash = GlyphPathCache.Hash(in key, run);
            GlyphPathCache.Store(hash, in key, run, paths, GlyphPathCache.MaxEntryBytes / 2);
            Assert.Same(paths, GlyphPathCache.Find(hash, in key, run));
            Assert.InRange(GlyphPathCache.Bytes, 1, GlyphPathCache.MaxBytes);
        }

        GlyphPathCache.Clear();
    }
}
