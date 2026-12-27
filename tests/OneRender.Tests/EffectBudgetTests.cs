using System.Linq;
using System.IO;
using System.Threading;
using System.Diagnostics;
using OneRender.Image;
using OneRender.Painting;
using OneRender.Pdf;

namespace OneRender.Tests;

/// <summary>The limit on the work of effects: what is left out beyond it, and that honest output stays under it.</summary>
public class EffectBudgetTests
{
    private const string Head = "<!DOCTYPE html><html><body style='margin:0'>";

    private static RgbaImage Render(string body, long? limit = null, int w = 64, int h = 64, CancellationToken token = default) =>
        HtmlRender.ToImage(
            Head + body,
            limit is { } l ? new HtmlRenderOptions { Width = w, Height = h, MaxEffectWork = l } : new HtmlRenderOptions { Width = w, Height = h },
            token);

    private static DisplayList Paint(string body, int w, int h)
    {
        var page = HtmlPage.Create(Head + body, new HtmlPageOptions(FontProviders.ForCurrentThread()) { ViewportWidth = w, ViewportHeight = h }, TestContext.Current.CancellationToken);
        var list = new DisplayList();
        page.Paint(list, null, TestContext.Current.CancellationToken);
        return list;
    }

    private static int LimitDiagnostics(DisplayList list, int w, int h, long? limit = null)
    {
        var bag = new DiagnosticBag();
        var options = new RasterOptions { Diagnostics = bag };
        if (limit is { } l)
        {
            options.MaxEffectWork = l;
        }

        DisplayListRasterizer.Render(list, w, h, options, TestContext.Current.CancellationToken);
        return bag.Items.Count(d => d.Kind == DiagnosticKind.LimitExceeded);
    }

    private static int Red(RgbaImage image, int x, int y) => image.Pixels[((y * image.Width) + x) * 4];

    private static int Green(RgbaImage image, int x, int y) => image.Pixels[(((y * image.Width) + x) * 4) + 1];

    [Theory]
    [InlineData("<div style='width:30px;height:30px;background:red;filter:blur(4px) brightness(.5)'></div>", "<div style='width:30px;height:30px;background:red'></div>")]
    [InlineData("<div style='width:30px;height:30px;background:red;opacity:.6'></div>", "<div style='width:30px;height:30px;background:red'></div>")]
    [InlineData("<div style='width:30px;height:30px;background:red;mask-image:linear-gradient(black,transparent)'></div>", "<div style='width:30px;height:30px;background:red'></div>")]
    [InlineData("<div style='width:20px;height:20px;margin:10px;background:red;box-shadow:0 0 8px blue'></div>", "<div style='width:20px;height:20px;margin:10px;background:red'></div>")]
    [InlineData("<div style='width:30px;height:30px;background:red'></div><div style='margin-top:-30px;width:30px;height:30px;backdrop-filter:invert(1)'></div>", "<div style='width:30px;height:30px;background:red'></div>")]
    public void AnEffectBeyondTheLimitIsNotApplied(string body, string plain)
    {
        Assert.Equal(Render(plain).Pixels, Render(body, 0).Pixels);
        Assert.NotEqual(Render(plain).Pixels, Render(body).Pixels);
        Assert.Equal(Render(body, long.MaxValue).Pixels, Render(body).Pixels);
        Assert.Equal(1, LimitDiagnostics(Paint(body, 64, 64), 64, 64, 0));
        Assert.Equal(0, LimitDiagnostics(Paint(body, 64, 64), 64, 64));
    }

    [Theory]
    [InlineData("opacity:.2")]
    [InlineData("opacity:0")]
    [InlineData("filter:opacity(0)")]
    public void ContentThatIsNearlyInvisibleStaysOut(string hidden)
    {
        RgbaImage image = Render("<div style='width:30px;height:30px;background:red;" + hidden + "'><b style='display:block;width:9px;height:9px;background:red'></b></div>", 0);

        Assert.Equal(255, Green(image, 2, 2));
        Assert.Equal(255, Green(image, 20, 20));
    }

    [Fact]
    public void ManyBlursOnOneBoxAreLeftOutAsOne()
    {
        string blurs = string.Concat(Enumerable.Repeat("blur(20px) ", 32));
        DisplayList list = Paint("<div style='width:600px;height:400px;background:red;filter:" + blurs + "'></div>", 640, 480);

        Assert.Equal(1, LimitDiagnostics(list, 640, 480));
        RgbaImage image = DisplayListRasterizer.Render(list, 640, 480, null, TestContext.Current.CancellationToken);
        Assert.Equal(0, Green(image, 1, 1));
    }

    [Fact]
    public void LargeFillsStackedByTheThousandStop()
    {
        // 6000 translucent layers over the whole picture: 64 are free, and the limit of 100,000 pays for some 24 more.
        string body = "<style>i{position:absolute;top:0;left:0;width:64px;height:64px;background:#00000001}</style>" + string.Concat(Enumerable.Repeat("<i></i>", 6000));
        DisplayList list = Paint(body, 64, 64);

        Assert.Equal(1, LimitDiagnostics(list, 64, 64, 100_000));
        Assert.Equal(0, LimitDiagnostics(list, 64, 64));
    }

    [Fact]
    public void ALongPageAtTwiceTheDensityKeepsItsEffects()
    {
        string cards = string.Concat(Enumerable.Repeat("<div style='width:400px;height:60px;margin:16px auto;box-shadow:0 4px 24px #0006'></div>", 100));
        string body = "<div style='opacity:.9;background:#eee'><header style='position:sticky;top:0;height:64px;background:white;box-shadow:0 2px 16px #0008'></header>" + cards + "</div>";
        DisplayList list = Paint(body, 1280, 8000);
        var bag = new DiagnosticBag();

        // 2560 x 16000 device pixels, about as tall as one picture can be.
        DisplayListRasterizer.Render(list, 2560, 16000, new RasterOptions { DevicePixelRatio = 2, Diagnostics = bag }, TestContext.Current.CancellationToken);

        Assert.DoesNotContain(bag.Items, d => d.Kind == DiagnosticKind.LimitExceeded);
    }

    [Fact]
    public void FiveHundredPagesKeepTheirShadowsAndLayers()
    {
        string page = "<div style='break-after:page'><div style='width:300px;height:200px;box-shadow:0 8px 24px #0006;filter:blur(1px)'>a</div>"
            + "<div style='opacity:.5;width:300px;height:100px;background:red'><b>b</b><b>c</b></div></div>";
        using var output = new MemoryStream();

        HtmlPdfResult result = HtmlPdf.ToPdf(Head + string.Concat(Enumerable.Repeat(page, 500)), output, null, TestContext.Current.CancellationToken);

        Assert.Equal(500, result.PageCount);
        Assert.DoesNotContain(result.Diagnostics, d => d.Kind == DiagnosticKind.LimitExceeded);
    }

    [Fact]
    public void APdfWritesContentWithoutTheFilterBeyondTheLimit()
    {
        string body = "<div style='filter:blur(3px)'>words</div><div style='width:50px;height:50px;box-shadow:0 0 9px red'></div>";
        using var output = new MemoryStream();

        HtmlPdfResult result = HtmlPdf.ToPdf(Head + body, output, new HtmlPdfOptions { Output = new PdfOutputOptions { MaxEffectWork = 0, Compress = false } }, TestContext.Current.CancellationToken);

        Assert.Single(result.Diagnostics, d => d.Kind == DiagnosticKind.LimitExceeded);
        Assert.DoesNotContain("/Subtype /Image", System.Text.Encoding.Latin1.GetString(output.ToArray()));
    }

    [Fact]
    public void CancellingIsNoticedInsideOneLargeBlur()
    {
        DisplayList list = Paint("<div style='width:1500px;height:1000px;background:red;filter:" + string.Concat(Enumerable.Repeat("blur(8px) ", 16)) + "'></div>", 1500, 1000);
        using var source = new CancellationTokenSource(TimeSpan.FromMilliseconds(300));
        var watch = Stopwatch.StartNew();

        Assert.ThrowsAny<OperationCanceledException>(() => DisplayListRasterizer.Render(list, 1500, 1000, new RasterOptions { MaxEffectWork = long.MaxValue }, source.Token));

        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(5), "cancelled after " + watch.Elapsed);
    }

    [Fact]
    public void ANegativeLimitIsRefused()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new RasterOptions { MaxEffectWork = -1 });
        Assert.Throws<ArgumentOutOfRangeException>(() => new HtmlRenderOptions { MaxEffectWork = -1 });
    }
}
