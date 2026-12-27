using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using OneImage;
using OneRender.Image;
using OneRender.Painting;

namespace OneRender.Tests;

// Several pictures decoded at once: the same pixels as one at a time, one decode per picture, and a store that stays right when a picture
// is forgotten, broken or cancelled on the way.
public class ImageDecodingParallelTests
{
    private static byte[] Picture(string name)
    {
        if (name == "moving")
        {
            return AnimatedImageTests.Gif(16, 0, (0, 10), (1, 10), (2, 10));
        }

        int seed = name[0] - 'a', size = 40 + (seed * 4);
        var pixels = new Rgba32[size * size];
        for (int i = 0; i < pixels.Length; i++)
        {
            pixels[i] = new Rgba32((byte)(i + seed), (byte)(i / size), (byte)(seed * 30), 255);
        }

        var stream = new MemoryStream();
        OneImage.Image.FromPixels<Rgba32>(pixels, size, size).Save(stream, seed % 2 == 0 ? PngFormat.Instance : JpegFormat.Instance);
        byte[] bytes = stream.ToArray();
        return name == "h" ? bytes[..(bytes.Length / 2)] : bytes; // "h" is cut short
    }

    // A store that knows a to h and an animation, with the handles of all of them (the animation's three frames included).
    private static (ImageStore Store, ImageHandle[] Handles) Known(long limit = ImageStore.DefaultMaxDecodedBytes)
    {
        var store = new ImageStore(Picture) { MaxDecodedBytes = limit };
        var handles = new List<ImageHandle>();
        foreach (string name in new[] { "a", "b", "c", "d", "e", "f", "g", "h", "moving" })
        {
            Assert.True(store.TryGetImage(name, out var info));
            handles.Add(info.Handle);
        }

        handles.Add(new ImageHandle(handles[^1].Value + 1));
        handles.Add(new ImageHandle(handles[^1].Value + 1));
        return (store, [.. handles]);
    }

    private static byte[]?[] OneAtATime(long limit = ImageStore.DefaultMaxDecodedBytes)
    {
        (ImageStore store, ImageHandle[] handles) = Known(limit);
        return [.. handles.Select(h => store.Resolve(h)?.Pixels.ToArray())];
    }

    [Theory]
    [InlineData(1, ImageStore.DefaultMaxDecodedBytes)]
    [InlineData(4, ImageStore.DefaultMaxDecodedBytes)]
    [InlineData(4, 60_000)]
    public void ASetGivesWhatEachHandleGivesAlone(int degree, long limit)
    {
        byte[]?[] expected = OneAtATime(limit);
        (ImageStore store, ImageHandle[] handles) = Known(limit);
        ImageHandle[] asked = [new ImageHandle(-1), .. handles.Reverse(), .. handles, new ImageHandle(1000)];
        var images = new RgbaImage?[asked.Length + 1];
        var untouched = new RgbaImage(1, 1, new byte[4]);
        images[^1] = untouched;
        store.ResolveAll(asked, images, degree, TestContext.Current.CancellationToken);
        byte[]?[] want = [null, .. expected.Reverse(), .. expected, null, untouched.Pixels];
        Assert.Equal(want, images.Select(i => i?.Pixels));
        Assert.InRange(store.DecodedBytes, 1, limit);
        Assert.Equal(0, store.DecodingBytes);
    }

    [Fact]
    public void ManyThreadsAskingForTheSamePicturesUnderASmallLimitGetTheRightPixels()
    {
        const long Limit = 30_000;
        byte[]?[] expected = OneAtATime(Limit);
        (ImageStore store, ImageHandle[] handles) = Known(Limit);
        long most = 0;
        store.DecodeStarting = _ =>
        {
            long now = store.DecodingBytes;
            // Only a picture larger than the limit by itself may be over it, and then it is alone.
            if (now > Limit && now > 4 * 68 * 68)
            {
                Interlocked.Exchange(ref most, now);
            }
        };
        Parallel.For(0, 8, new ParallelOptions { MaxDegreeOfParallelism = 8 }, thread =>
        {
            for (int i = 0; i < 200; i++)
            {
                int n = ((i * (thread + 1)) + thread) % handles.Length;
                Assert.Equal(expected[n], store.Resolve(handles[n])?.Pixels);
            }
        });
        Assert.Equal(0, most);
        Assert.InRange(store.DecodedBytes, 1, Limit);
        Assert.Equal(0, store.DecodingBytes);
    }

    [Fact]
    public void ASecondCallerWaitsForTheDecodeThatRunsAndGetsItsPicture()
    {
        (ImageStore store, ImageHandle[] handles) = Known();
        using var started = new ManualResetEventSlim();
        using var go = new ManualResetEventSlim();
        int decodes = 0;
        store.DecodeStarting = _ =>
        {
            Interlocked.Increment(ref decodes);
            started.Set();
            go.Wait(TimeSpan.FromSeconds(30));
        };
        RgbaImage? first = null, second = null;
        var one = new Thread(() => first = store.Resolve(handles[0]));
        var two = new Thread(() => second = store.Resolve(handles[0]));
        one.Start();
        Assert.True(started.Wait(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken));
        two.Start();
        Assert.False(two.Join(100));
        go.Set();
        one.Join();
        two.Join();
        Assert.Equal(1, decodes);
        Assert.NotNull(first);
        Assert.Same(first, second);
    }

    [Fact]
    public void APictureForgottenWhileItIsDecodedIsNotKept()
    {
        (ImageStore store, ImageHandle[] handles) = Known();
        store.DecodeStarting = _ => store.Forget("a");
        Assert.Null(store.Resolve(handles[0]));
        store.DecodeStarting = null;
        Assert.Null(store.Resolve(handles[0]));
        Assert.Equal((0L, 0L), (store.DecodedBytes, store.DecodingBytes));
        Assert.True(store.TryGetImage("a", out var again));
        Assert.NotNull(store.Resolve(again.Handle));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(4)]
    public void ACancelledSetLeavesAStoreThatCanBeAskedAgain(int degree)
    {
        byte[]?[] expected = OneAtATime();
        (ImageStore store, ImageHandle[] handles) = Known();
        using var cancel = new CancellationTokenSource();
        int decodes = 0;
        store.DecodeStarting = _ =>
        {
            if (Interlocked.Increment(ref decodes) == 3)
            {
                cancel.Cancel();
            }
        };
        var images = new RgbaImage?[handles.Length];
        Assert.ThrowsAny<OperationCanceledException>(() => store.ResolveAll(handles, images, degree, cancel.Token));
        for (int i = 0; i < images.Length; i++)
        {
            Assert.True(images[i] is null || images[i]!.Pixels.AsSpan().SequenceEqual(expected[i]));
        }

        Assert.Equal(0, store.DecodingBytes);
        store.DecodeStarting = null;
        store.ResolveAll(handles, images, degree, TestContext.Current.CancellationToken);
        Assert.Equal(expected, images.Select(i => i?.Pixels));
    }

    [Fact]
    public void ASetThatIsAlreadyHeldAllocatesNothing()
    {
        (ImageStore store, ImageHandle[] handles) = Known();
        ImageHandle[] held = [.. handles.Where(h => store.Resolve(h) is not null)];
        held = [.. held, .. held];
        var images = new RgbaImage?[held.Length];
        store.ResolveAll(held, images, 4, TestContext.Current.CancellationToken);
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 100; i++)
        {
            store.ResolveAll(held, images, 4);
        }

        Assert.Equal(0, GC.GetAllocatedBytesForCurrentThread() - before);
        Assert.DoesNotContain(null, images);
    }

    [Fact]
    public void TooFewPlacesAndNoParallelismAreRefused()
    {
        (ImageStore store, ImageHandle[] handles) = Known();
        Assert.Throws<ArgumentException>(() => store.ResolveAll(handles, new RgbaImage?[1], 1));
        Assert.Throws<ArgumentOutOfRangeException>(() => store.ResolveAll(handles, new RgbaImage?[handles.Length], 0));
    }
}
