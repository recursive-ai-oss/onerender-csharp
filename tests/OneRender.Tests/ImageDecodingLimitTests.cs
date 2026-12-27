using System.IO;
using System.Linq;
using System.Text;
using OneRender.Image;
using OneRender.Painting;
using OneRender.Pdf;

using ImageInfo = OneRender.Painting.ImageInfo;

namespace OneRender.Tests;

// The imaging library may give up on a hostile picture only when its pixels are first asked for, after it loaded and reported its
// size. Nothing is thrown to the caller then: the picture is missing and a diagnostic says so. A version of the library without the
// limit that a case is built for draws the picture instead, which the tests allow.
public class ImageDecodingLimitTests
{
    // More paint than 1,000 times the pixels of the picture.
    private static string ManyPaintPasses() =>
        "<svg xmlns='http://www.w3.org/2000/svg' width='1024' height='1024'>"
        + string.Concat(Enumerable.Repeat("<rect width='1024' height='1024' fill-opacity='.01'/>", 1100)) + "</svg>";

    // A long attribute behind many copies of one element.
    private static string MuchInstancedContent() =>
        "<svg xmlns='http://www.w3.org/2000/svg' width='16' height='16'><defs><rect id='r' width='16' height='16' class='" + new string('a', 20_000) + "'/></defs>"
        + string.Concat(Enumerable.Repeat("<use href='#r'/>", 15_000)) + "</svg>";

    // A progressive JPEG of 2048 by 2048 gray pixels whose few bytes hold 150 scans over the whole picture (ITU-T T.81 annex G).
    private static byte[] ManyScans()
    {
        var jpeg = new MemoryStream();
        void Bytes(params byte[] b) => jpeg.Write(b);
        Bytes(0xFF, 0xD8, 0xFF, 0xDB, 0, 67, 0);
        Bytes([.. Enumerable.Repeat((byte)1, 64)]);
        Bytes(0xFF, 0xC2, 0, 11, 8, 8, 0, 8, 0, 1, 1, 0x11, 0);
        Bytes([0xFF, 0xC4, 0, 20, 0x00, 1, .. new byte[15], 0x00]); // DC: one code, no difference
        Bytes([0xFF, 0xC4, 0, 20, 0x10, 1, .. new byte[15], 0xE0]); // AC: one code, a run of empty bands
        Bytes(0xFF, 0xDA, 0, 8, 1, 1, 0, 0, 0, 0);
        Bytes(new byte[65536 / 8]);
        for (int i = 0; i < 150; i++)
        {
            Bytes(0xFF, 0xDA, 0, 8, 1, 1, 0, 1, 63, 0);
            Bytes(0, 0, 0, 0, 0, 0, 0, 0x0F);
        }

        Bytes(0xFF, 0xD9);
        return jpeg.ToArray();
    }

    private static byte[] Picture(string name) => name switch
    {
        "paint" => Encoding.UTF8.GetBytes(ManyPaintPasses()),
        "instances" => Encoding.UTF8.GetBytes(MuchInstancedContent()),
        _ => ManyScans(),
    };

    [Theory]
    [InlineData("paint")]
    [InlineData("instances")]
    [InlineData("scans")]
    public void APictureOverADecodingLimitIsDrawnOrReportedAndNeverThrows(string name)
    {
        byte[] bytes = Picture(name);
        var store = new ImageStore(_ => bytes, "http://t/");
        var diagnostics = new DiagnosticBag();
        bool drawn = false;
        if (store.TryGetImage("x", out ImageInfo info))
        {
            var list = new DisplayList();
            list.DrawImage(ItemId.Of(1), info.Handle, default, new RectF(0, 0, (float)info.Width, (float)info.Height));
            RgbaImage surface = DisplayListRasterizer.Render(list, (int)info.Width, (int)info.Height, new RasterOptions { Images = store, Diagnostics = diagnostics, Background = PaintColor.Transparent }, TestContext.Current.CancellationToken);
            drawn = surface.Pixels.Any(b => b != 0);
        }

        TestContext.Current.TestOutputHelper!.WriteLine($"loaded {info.Width}x{info.Height} drawn {drawn}: {string.Join("; ", diagnostics.Items.Select(d => d.Message))}");
        Assert.True(drawn || diagnostics.Items.Count > 0);

        var output = new MemoryStream();
        var options = new HtmlPdfOptions { Resources = _ => bytes, Output = new PdfOutputOptions { LeaveOpen = true } };
        HtmlPdfResult result = HtmlPdf.ToPdf("<img src=a alt=a style='width:100px;height:100px'>", output, options, TestContext.Current.CancellationToken);
        TestContext.Current.TestOutputHelper!.WriteLine("pdf: " + string.Join("; ", result.Diagnostics.Select(d => d.Message)));
        Assert.True(output.Length > 0);
    }

    [Theory]
    [InlineData("paint")]
    [InlineData("instances")]
    public void AnInlineSvgOverADecodingLimitIsDrawnOrReportedAndNeverThrows(string name)
    {
        var diagnostics = new DiagnosticBag();
        var list = new DisplayList();
        list.SvgImage(ItemId.Of(1), new RectF(0, 0, 1024, 1024), Encoding.UTF8.GetString(Picture(name)), PaintColor.Black);
        RgbaImage surface = DisplayListRasterizer.Render(list, 1024, 1024, new RasterOptions { Diagnostics = diagnostics, Background = PaintColor.Transparent }, TestContext.Current.CancellationToken);

        TestContext.Current.TestOutputHelper!.WriteLine(string.Join("; ", diagnostics.Items.Select(d => d.Message)));
        Assert.True(surface.Pixels.Any(b => b != 0) || diagnostics.Items.Count > 0);
    }
}
