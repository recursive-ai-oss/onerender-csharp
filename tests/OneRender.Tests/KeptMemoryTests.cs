using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using OneRender.Image;
using OneRender.Text;
using Rgba32 = OneImage.Rgba32;

namespace OneRender.Tests;

/// <summary>What the image package keeps for the whole process can be let go, at any time, and pictures stay the same.</summary>
[Collection("ProcessMemory")]
public class KeptMemoryTests
{
    // Blur and shadow (effect arrays), text (glyph outlines), text in an SVG picture (parsed fonts) and hyphenation (patterns).
    private const string Html = "<!DOCTYPE html><body style='margin:8px'>"
        + "<div style='width:200px;height:120px;background:#c33;filter:blur(6px)'></div>"
        + "<div style='width:200px;height:40px;box-shadow:3px 3px 9px #000;text-shadow:2px 2px 3px #00c'>shadowed words</div>"
        + "<p lang='en' style='width:80px;hyphens:auto'>extraordinarily representative internationalization</p>"
        + "<svg width='200' height='40'><text x='0' y='24' font-size='20'>drawn by the picture</text></svg>";

    private static byte[] Draw() => HtmlRender.ToImage(Html, new HtmlRenderOptions { Width = 320, Height = 420 }).Pixels;

    private static long ArrayBytes() => EffectArrays<byte>.HeldBytes + EffectArrays<float>.HeldBytes + EffectArrays<Rgba32>.HeldBytes;

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference[] Kept()
    {
        TextFontProvider provider = FontProviders.ForCurrentThread();
        return
        [
            new(provider), new(provider.Catalog), new(Rasterizer.SvgLoadOptions), new(PatternHyphenator.English),
        ];
    }

    private static void Collect()
    {
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
    }

    [Fact]
    public void EverythingKeptCanBeCollectedAfterTheCall()
    {
        byte[] first = Draw();
        WeakReference[] kept = Kept();
        Assert.True(ArrayBytes() > 0, "no effect arrays were kept");
        Assert.True(GlyphPathCache.Bytes > 0, "no glyph outlines were kept");
        Collect();
        Assert.All(kept, k => Assert.True(k.IsAlive));

        ImageMemory.Trim();
        Assert.Equal(0, ArrayBytes());
        Assert.Equal(0, GlyphPathCache.Bytes);
        Collect();
        Assert.All(kept, k => Assert.False(k.IsAlive));
        Assert.Equal(first, Draw());
    }

    [Fact]
    public void AProviderTheCallerHasChangedIsKept()
    {
        Exception? failure = null;
        // A thread of its own: the changed provider must not stay with a thread that runs other tests.
        var thread = new Thread(() =>
        {
            try
            {
                TextFontProvider provider = FontProviders.ForCurrentThread();
                ImageMemory.Trim();
                TextFontProvider next = FontProviders.ForCurrentThread();
                Assert.NotSame(provider, next);
                next.Catalog.SetGenericFamily(GenericFamily.SansSerif, "Liberation Mono");
                ImageMemory.Trim();
                Assert.Same(next, FontProviders.ForCurrentThread());
            }
            catch (Exception ex)
            {
                failure = ex;
            }
        });
        thread.Start();
        thread.Join();
        Assert.Null(failure);
    }

    [Fact]
    public async Task ThreadsDrawingWhileItIsCalledGetTheSamePixels()
    {
        byte[] expected = Draw();
        using var done = new CancellationTokenSource();
        Task trimming = Task.Factory.StartNew(
            () =>
            {
                while (!done.IsCancellationRequested)
                {
                    ImageMemory.Trim();
                    Thread.Sleep(1);
                }
            },
            TaskCreationOptions.LongRunning);
        Task[] drawing = [.. Enumerable.Range(0, 4).Select(_ => Task.Factory.StartNew(
            () =>
            {
                for (int i = 0; i < 8; i++)
                {
                    Assert.Equal(expected, Draw());
                }
            },
            TaskCreationOptions.LongRunning))];
        try
        {
            await Task.WhenAll(drawing);
        }
        finally
        {
            await done.CancelAsync();
            await trimming;
        }
    }

    [Fact]
    public void LoweredLimitsKeepLessAndDrawTheSame()
    {
        byte[] expected = Draw();
        long arrays = ImageMemory.EffectArrayLimit, outlines = ImageMemory.GlyphOutlineLimit;
        try
        {
            ImageMemory.EffectArrayLimit = 0;
            ImageMemory.GlyphOutlineLimit = 0;
            Assert.Equal(expected, Draw());
            Assert.Equal(0, ArrayBytes());
            Assert.Equal(0, GlyphPathCache.Bytes);

            ImageMemory.GlyphOutlineLimit = 64 << 10;
            Assert.Equal(expected, Draw());
            Assert.InRange(GlyphPathCache.Bytes, 1, 64 << 10);
            Assert.Throws<ArgumentOutOfRangeException>(() => ImageMemory.EffectArrayLimit = arrays + 1);
            Assert.Throws<ArgumentOutOfRangeException>(() => ImageMemory.GlyphOutlineLimit = -1);
        }
        finally
        {
            ImageMemory.EffectArrayLimit = arrays;
            ImageMemory.GlyphOutlineLimit = outlines;
        }
    }
}
