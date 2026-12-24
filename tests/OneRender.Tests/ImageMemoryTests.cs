using System.IO;
using System.Text;
using System.Threading;
using OneImage;
using OneRender.Image;
using OneRender.Painting;
using OneRender.Pdf;

namespace OneRender.Tests;

// The limit on decoded image pixels: what stays in memory, what is drawn when an image does not fit, and that both are the same every run.
public class ImageMemoryTests
{
    // Red on the left half, blue on the right.
    private static byte[] TwoColours(int width, int height, IImageFormat? format = null)
    {
        var pixels = new Rgba32[width * height];
        for (int i = 0; i < pixels.Length; i++)
        {
            pixels[i] = i % width < width / 2 ? new Rgba32(255, 0, 0, 255) : new Rgba32(0, 0, 255, 255);
        }

        var stream = new MemoryStream();
        OneImage.Image.FromPixels<Rgba32>(pixels, width, height).Save(stream, format ?? PngFormat.Instance);
        return stream.ToArray();
    }

    private static (byte R, byte G, byte B) At(RgbaImage image, int x, int y)
    {
        int i = ((y * image.Width) + x) * 4;
        return (image.Pixels[i], image.Pixels[i + 1], image.Pixels[i + 2]);
    }

    [Fact]
    public void ImagesOverTheLimitTogetherAreDroppedAndDecodedAgainToTheSamePicture()
    {
        byte[] png = TwoColours(100, 100);
        const string Html = "<style>body{margin:0}img{float:left;width:50px;height:50px}</style><img src=a><img src=b><img src=c><img src=a><img src=b><img src=c>";
        var options = new HtmlRenderOptions { Width = 400, Height = 50, Resources = _ => png };
        RgbaImage free = HtmlRender.ToImage(Html, options, TestContext.Current.CancellationToken);
        RgbaImage tight = HtmlRender.ToImage(Html, new HtmlRenderOptions { Width = 400, Height = 50, Resources = _ => png, MaxDecodedImageBytes = 70_000 }, TestContext.Current.CancellationToken);
        Assert.Equal(free.Pixels, tight.Pixels);

        var store = new ImageStore(_ => png) { MaxDecodedBytes = 100_000 };
        foreach (string address in new[] { "a", "b", "c", "a" })
        {
            Assert.True(store.TryGetImage(address, out var info));
            Assert.NotNull(store.Resolve(info.Handle));
            Assert.InRange(store.DecodedBytes, 1, 100_000);
        }
    }

    [Fact]
    public void AnImageTooLargeOnItsOwnIsDecodedSmallerAndDrawnAtItsSize()
    {
        byte[] png = TwoColours(200, 100);
        var store = new ImageStore(_ => png) { MaxDecodedBytes = 60_000 };
        Assert.True(store.TryGetImage("a", out var info));
        Assert.Equal((200, 100), ((int)info.Width, (int)info.Height));
        RgbaImage pixels = store.Resolve(info.Handle, out float scaleX, out float scaleY, TestContext.Current.CancellationToken)!;
        Assert.Equal((100, 50, 0.5f, 0.5f), (pixels.Width, pixels.Height, scaleX, scaleY));

        // A sprite position counts in the image's own pixels: the right half has to stay the right half.
        const string Html = "<style>body{margin:0}img{display:block}div{width:100px;height:100px;background:url(a) -100px 0}</style><img src=a><div></div>";
        var options = new HtmlRenderOptions { Width = 200, Height = 200, Resources = _ => png, MaxDecodedImageBytes = 60_000 };
        RgbaImage drawn = HtmlRender.ToImage(Html, options, TestContext.Current.CancellationToken);
        Assert.Equal((255, 0, 0), At(drawn, 40, 50));
        Assert.Equal((0, 0, 255), At(drawn, 160, 50));
        Assert.Equal((0, 0, 255), At(drawn, 50, 150));
    }

    [Fact]
    public void ATurnedPictureIsReducedAsStoredThenTurned()
    {
        // EXIF orientation 6: the file's left edge is the top of the picture.
        byte[] jpeg = TwoColours(200, 100, JpegFormat.Instance);
        byte[] exif =
        [
            0xFF, 0xE1, 0, 34, (byte)'E', (byte)'x', (byte)'i', (byte)'f', 0, 0,
            (byte)'M', (byte)'M', 0, 42, 0, 0, 0, 8, 0, 1, 0x01, 0x12, 0, 3, 0, 0, 0, 1, 0, 6, 0, 0, 0, 0, 0, 0,
        ];
        byte[] turned = [.. jpeg.AsSpan(0, 2), .. exif, .. jpeg.AsSpan(2)];
        var store = new ImageStore(_ => turned) { MaxDecodedBytes = 60_000 };
        Assert.True(store.TryGetImage("a", out var info));
        Assert.Equal((100, 200), ((int)info.Width, (int)info.Height));
        RgbaImage pixels = store.Resolve(info.Handle)!;
        Assert.Equal((50, 100), (pixels.Width, pixels.Height));
        Assert.True(At(pixels, 25, 10).R > 200 && At(pixels, 25, 90).B > 200);
    }

    [Fact]
    public void APictureTooLargeToDecodeWholeIsLeftOutAndSaidSo()
    {
        // A GIF header alone states the size; nothing of the picture is ever allocated.
        byte[] gif = [(byte)'G', (byte)'I', (byte)'F', (byte)'8', (byte)'9', (byte)'a', 0xE0, 0x2E, 0xE0, 0x2E, 0, 0, 0, 0x2C, 0, 0, 0, 0, 0xE0, 0x2E, 0xE0, 0x2E, 0, 2, 2, 0x4C, 0x01, 0, 0x3B];
        var output = new MemoryStream();
        var options = new HtmlPdfOptions { Resources = _ => gif, Output = new PdfOutputOptions { LeaveOpen = true } };
        HtmlPdfResult result = HtmlPdf.ToPdf("<img src=a alt=a>", output, options, TestContext.Current.CancellationToken);
        Assert.Single(result.Diagnostics, d => d.Message.Contains("too large to decode", StringComparison.Ordinal));
    }

    [Fact]
    public void PdfSaysOnceThatImagesAreEmbeddedSmaller()
    {
        byte[] png = TwoColours(200, 100);
        var output = new MemoryStream();
        var options = new HtmlPdfOptions { Resources = _ => png, Output = new PdfOutputOptions { LeaveOpen = true, MaxDecodedImageBytes = 60_000 } };
        HtmlPdfResult result = HtmlPdf.ToPdf("<img src=a alt=a><img src=b alt=b>", output, options, TestContext.Current.CancellationToken);
        Assert.Single(result.Diagnostics, d => d.Message.Contains("decoded-image limit", StringComparison.Ordinal));
        Assert.Contains("/Width 100", Encoding.Latin1.GetString(output.ToArray()), StringComparison.Ordinal);
    }

    [Fact]
    public void ACancelledTokenStopsBeforeDecoding()
    {
        byte[] png = TwoColours(100, 100);
        var store = new ImageStore(_ => png);
        Assert.True(store.TryGetImage("a", out var info));
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        Assert.ThrowsAny<OperationCanceledException>(() => { store.Resolve(info.Handle, out _, out _, cancelled.Token); });
        Assert.NotNull(store.Resolve(info.Handle)); // nothing was remembered as broken
    }

    [Fact]
    public void PixelsOfImagesThatLeaveThePageAreGivenBack()
    {
        byte[] png = TwoColours(100, 100);
        var store = new ImageStore(_ => png);
        Assert.True(store.TryGetImage("a", out var info));
        Assert.NotNull(store.Resolve(info.Handle));
        store.NoteImageVisibility([info.Handle.Value], [info.Handle.Value]);
        Assert.Equal(40_000, store.DecodedBytes);
        store.NoteImageVisibility([], []);
        Assert.Equal(0, store.DecodedBytes);
        Assert.NotNull(store.Resolve(info.Handle));
    }
}
