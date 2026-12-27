using OneImage;
using OneRender.Image;
using OneRender.Painting;
using System.IO;
using System.Linq;
using System.Text;

using ImageInfo = OneRender.Painting.ImageInfo;

namespace OneRender.Tests;

/// <summary>Which bytes are taken for an SVG image.</summary>
public class SvgSniffTests
{
    private const string Icon = "<svg xmlns='http://www.w3.org/2000/svg' width='8' height='8'><rect width='8' height='8'/></svg>";

    private static (int Width, int Height) SizeOf(byte[] bytes)
    {
        var store = new ImageStore(_ => bytes, "http://t/");
        return store.TryGetImage("x", out ImageInfo info) ? ((int)info.Width, (int)info.Height) : (0, 0);
    }

    private static byte[] Picture(bool jpeg)
    {
        var pixels = new Rgba32[12 * 9];
        Array.Fill(pixels, new Rgba32(200, 100, 50, 255));
        using var stream = new MemoryStream();
        OneImage.Image.FromPixels<Rgba32>(pixels, 12, 9).Save(stream, jpeg ? JpegFormat.Instance : PngFormat.Instance);
        return stream.ToArray();
    }

    // A JPEG marker segment right after the start-of-image marker.
    private static byte[] WithSegment(byte marker, string text)
    {
        byte[] jpeg = Picture(true);
        byte[] data = Encoding.ASCII.GetBytes(text);
        int length = data.Length + 2;
        return [.. jpeg[..2], 0xFF, marker, (byte)(length >> 8), (byte)length, .. data, .. jpeg[2..]];
    }

    private static byte[] WithTextChunk(string text)
    {
        byte[] png = Picture(false);
        byte[] chunk = Encoding.ASCII.GetBytes("tEXtComment\0" + text);
        uint crc = 0xFFFFFFFF;
        foreach (byte b in chunk)
        {
            crc ^= b;
            for (int k = 0; k < 8; k++)
            {
                crc = (crc >> 1) ^ (0xEDB88320 & (0u - (crc & 1)));
            }
        }

        crc = ~crc;
        int length = chunk.Length - 4;

        // The signature and the header chunk are the first 33 bytes.
        return [.. png[..33], 0, 0, (byte)(length >> 8), (byte)length, .. chunk, (byte)(crc >> 24), (byte)(crc >> 16), (byte)(crc >> 8), (byte)crc, .. png[33..]];
    }

    [Theory]
    [InlineData(0xFE)]
    [InlineData(0xE1)]
    [InlineData(0xEB)]
    public void SvgTextInAJpegSegmentLeavesItAJpeg(int marker) => Assert.Equal((12, 9), SizeOf(WithSegment((byte)marker, "Exif\0\0" + Icon)));

    [Fact]
    public void SvgTextInAPngTextChunkLeavesItAPng() => Assert.Equal((12, 9), SizeOf(WithTextChunk(Icon)));

    [Theory]
    [InlineData("")]
    [InlineData("\uFEFF")]
    [InlineData(" \r\n\t")]
    [InlineData("<?xml version='1.0' encoding='UTF-8'?>\n<!-- made by <svg width='1'> tool -->\n<!DOCTYPE svg PUBLIC \"-//W3C//DTD SVG 1.1//EN\" \"http://www.w3.org/Graphics/SVG/1.1/DTD/svg11.dtd\" [ <!ENTITY a \"]>\"> <!-- ]> --> ]>\n")]
    public void SvgWithAPrologIsAnSvg(string prolog) => Assert.Equal((8, 8), SizeOf(Encoding.UTF8.GetBytes(prolog + Icon)));

    [Fact]
    public void SvgAfterALongCommentIsAnSvg() => Assert.Equal((8, 8), SizeOf(Encoding.UTF8.GetBytes("<!--" + new string('a', 5000) + "-->" + Icon)));

    [Theory]
    [InlineData("<!DOCTYPE html><html><body>Not found <svg width='8' height='8'></svg></body></html>")]
    [InlineData("<html><svg width='8' height='8'></svg></html>")]
    [InlineData("Error: <svg width='8' height='8'></svg>")]
    public void AnErrorPageIsNotAnSvg(string page) => Assert.Equal((0, 0), SizeOf(Encoding.UTF8.GetBytes(page)));

    [Fact]
    public void AnSvgThatCannotBeDrawnIsReportedOnce()
    {
        byte[] broken = Encoding.UTF8.GetBytes("<svg width='8' height='8'><rect></svg");
        var store = new ImageStore(_ => broken, "http://t/");
        Assert.True(store.TryGetImage("x", out ImageInfo info));
        var list = new DisplayList();
        list.DrawImage(ItemId.Of(1), info.Handle, default, new RectF(0, 0, 8, 8));
        list.DrawImage(ItemId.Of(2), info.Handle, default, new RectF(8, 0, 16, 16));
        var diagnostics = new DiagnosticBag();

        DisplayListRasterizer.Render(list, 32, 32, new RasterOptions { Images = store, Diagnostics = diagnostics });

        Assert.Single(diagnostics.Items, d => d.Message.Contains("SVG image", StringComparison.Ordinal));
    }
}
