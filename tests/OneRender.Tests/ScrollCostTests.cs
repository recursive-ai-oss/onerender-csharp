using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using OneRender.Image;
using OneRender.Interaction;
using OneRender.Layout;
using OneRender.Painting;
using OneRender.TestSupport;
using RecursiveAI.OneHtml;
using Xunit;

namespace OneRender.Tests;

/// <summary>
/// A scroll step and a small region redraw cost what they touch. Timings run only when ONERENDER_TIMING is set and are appended to timing-shapes.txt.
/// </summary>
[Collection("ContainedLayoutSwitch")]
public class ScrollCostTests
{
    private const int W = 600, H = 400;

    internal static string ScrollerHtml(int rows, string rowStyle = "height:20px", string scrollerStyle = "height:300px;overflow:auto", string head = "")
    {
        var sb = new StringBuilder("<!DOCTYPE html><style>").Append(head).Append("</style><body style='margin:0;background:#fff'><div id=s style='").Append(scrollerStyle).Append("'>");
        for (int i = 0; i < rows; i++)
        {
            sb.Append("<div style='").Append(rowStyle).Append("'>Row ").Append(i).Append("</div>");
        }

        return sb.Append("</div></body>").ToString();
    }

    internal static (InteractivePage Page, Painter Painter, RetainedDisplayList List, PaintOptions Options) Open(string html, bool crossCheck = false)
    {
        HitTester.CrossCheck = crossCheck;
        var fonts = FontProviders.CreateDefault();
        var page = InteractivePage.Create(html, new HtmlPageOptions(fonts) { ViewportWidth = W, ViewportHeight = H, Scrollbars = ScrollbarMode.Classic });
        var painter = new Painter();
        var list = new RetainedDisplayList();
        var options = new PaintOptions(W, H) { Fonts = fonts, Scroll = page.Page.Scroll, Images = new ImageStore(_ => null) };
        page.Repaint(painter, list, in options);
        return (page, painter, list, options);
    }

    [Fact]
    public void WheelBreakdown()
    {
        if (Environment.GetEnvironmentVariable("ONERENDER_TIMING") is null)
        {
            return;
        }

        var (page, painter, list, options) = Open(ScrollerHtml(100000));
        var sb = new StringBuilder("breakdown:");
        Node s = Ix.Id(page, "s");
        for (int i = 0; i < 4; i++)
        {
            long t0 = Stopwatch.GetTimestamp();
            page.Hits.HitTest(100, 100, out _);
            double hit = Stopwatch.GetElapsedTime(t0).TotalMilliseconds;
            t0 = Stopwatch.GetTimestamp();
            bool moved = page.ScrollBy(s, new ScrollToOptions { Top = 40 });
            double sc = Stopwatch.GetElapsedTime(t0).TotalMilliseconds;
            t0 = Stopwatch.GetTimestamp();
            page.Advance(2000 + i);
            double adv = Stopwatch.GetElapsedTime(t0).TotalMilliseconds;
            t0 = Stopwatch.GetTimestamp();
            page.Repaint(painter, list, in options);
            double rep = Stopwatch.GetElapsedTime(t0).TotalMilliseconds;
            sb.Append($" [hit {hit:F2} scrollBy {sc:F2} moved {moved} advance {adv:F2} repaint {rep:F2} dmg {list.Damage.Count} top {page.Layout.ScrollTop(s)}]");
        }

        File.AppendAllText(Environment.GetEnvironmentVariable("ONERENDER_TIMING_OUT") ?? "timing-shapes.txt", sb + "\n");
    }

    [Theory]
    [InlineData(1000)]
    [InlineData(20000)]
    [InlineData(100000)]
    public void ScrollStepCost(int rows)
    {
        if (Environment.GetEnvironmentVariable("ONERENDER_TIMING") is null)
        {
            return;
        }

        var (page, painter, list, options) = Open(ScrollerHtml(rows));
        var surface = new RgbaImage(W, H, new byte[W * H * 4]);
        var ro = new RasterOptions();
        double t = 1000, bestStep = double.MaxValue, bestRaster = double.MaxValue, bestRegion = double.MaxValue;
        int items = list.Current.Count;
        var detail = new StringBuilder();
        for (int i = 0; i < 25; i++)
        {
            list.Damage.Clear();
            long s = Stopwatch.GetTimestamp();
            InputOutcome oc = page.HandleWheel(new WheelInput { X = 100, Y = 100, DeltaY = 40, Time = t += 16 });
            double wheelMs = Stopwatch.GetElapsedTime(s).TotalMilliseconds;
            page.Advance(t += 16);
            double advMs = Stopwatch.GetElapsedTime(s).TotalMilliseconds - wheelMs;
            page.Repaint(painter, list, in options);
            double step = Stopwatch.GetElapsedTime(s).TotalMilliseconds;
            RectI region = list.Damage.ToDevicePixels(1f);
            detail.Append($" [{oc} top {page.Layout.ScrollTop(Ix.Id(page, "s"))} {wheelMs:F2}/{advMs:F2}/{step - wheelMs - advMs:F2} dmg {list.Damage.Count} {region.X},{region.Y} {region.Width}x{region.Height}]");
            s = Stopwatch.GetTimestamp();
            DisplayListRasterizer.RenderRegion(list.Current, surface, region, ro);
            double raster = Stopwatch.GetElapsedTime(s).TotalMilliseconds;
            s = Stopwatch.GetTimestamp();
            DisplayListRasterizer.RenderRegion(list.Current, surface, new RectI(0, 0, 2, 2), ro);
            double floor = Stopwatch.GetElapsedTime(s).TotalMilliseconds;
            if (i >= 5)
            {
                bestStep = Math.Min(bestStep, step);
                bestRaster = Math.Min(bestRaster, raster);
                bestRegion = Math.Min(bestRegion, floor);
            }
        }

        File.AppendAllText(Environment.GetEnvironmentVariable("ONERENDER_TIMING_OUT") ?? "timing-shapes.txt",
            $"scroll-step rows={rows} items={items} wheel+repaint {bestStep:F3} ms, region {bestRaster:F3} ms, 2x2 region floor {bestRegion:F3} ms{detail}\n");
    }

    private static string RegionPage(int rows)
    {
        var sb = new StringBuilder("<!DOCTYPE html><body style='margin:0;background:#fff;font:14px sans-serif'><input style='display:block;margin:8px;width:200px'>");
        for (int i = 0; i < rows; i++)
        {
            string extra = i % 7 == 3 ? ";transform:rotate(1deg)" : i % 5 == 2 ? ";opacity:.8" : i % 11 == 4 ? ";box-shadow:0 2px 6px #0006" : "";
            sb.Append("<div style='display:flex;height:36px;overflow:hidden;border:1px solid #ccc;border-radius:6px").Append(extra).Append("'><div style='width:300px;overflow:hidden'>Person ").Append(i)
                .Append("</div><div style='width:200px;overflow:hidden'>person").Append(i).Append("@example.com</div><div style='width:60px;overflow:hidden;border-radius:12px;background:#eef'>Design</div></div>");
        }

        return sb.Append("<div style='height:200px;overflow:auto;border-radius:8px'><div style='height:900px;background:linear-gradient(#fff,#cde)'>scroll</div></div></body>").ToString();
    }

    [Fact]
    public void ARegionRedrawEqualsTheSameAreaOfAFullRedraw()
    {
        var (page, painter, list, options) = Open(RegionPage(30));
        var ro = new RasterOptions();
        RgbaImage full = DisplayListRasterizer.Render(list.Current, W, H, ro);
        var rng = new Random(11);
        for (int i = 0; i < 60; i++)
        {
            int x = rng.Next(0, W - 1), y = rng.Next(0, H - 1);
            var r = new RectI(x, y, rng.Next(1, 200), rng.Next(1, 120));
            var surface = new RgbaImage(W, H, (byte[])full.Pixels.Clone());
            for (int yy = Math.Max(0, r.Y); yy < Math.Min(H, r.Bottom); yy++)
            {
                for (int xx = Math.Max(0, r.X); xx < Math.Min(W, r.Right); xx++)
                {
                    surface.Pixels[((yy * W) + xx) * 4] ^= 0x55;
                }
            }

            DisplayListRasterizer.RenderRegion(list.Current, surface, r, ro);
            Assert.True(full.Pixels.AsSpan().SequenceEqual(surface.Pixels), $"region {r}");
        }
    }

    [Fact]
    public void RegionFloorCost()
    {
        if (Environment.GetEnvironmentVariable("ONERENDER_TIMING") is null)
        {
            return;
        }

        var (page, painter, list, options) = Open(RegionPage(30));
        var surface = new RgbaImage(W, H, new byte[W * H * 4]);
        var ro = new RasterOptions();
        var region = new RectI(0, 0, 2, 2);
        var sb = new StringBuilder($"region-floor items={list.Current.Count} 2x2 at 0,0:");
        foreach (bool skip in new[] { false, true })
        {
            Rasterizer.SkipClippedContent = skip;
            for (int i = 0; i < 30; i++)
            {
                DisplayListRasterizer.RenderRegion(list.Current, surface, region, ro);
            }

            long s = Stopwatch.GetTimestamp();
            for (int i = 0; i < 200; i++)
            {
                DisplayListRasterizer.RenderRegion(list.Current, surface, region, ro);
            }

            sb.Append($" {(skip ? "skipping" : "walking")} {Stopwatch.GetElapsedTime(s).TotalMilliseconds / 200:F3} ms;");
        }

        Rasterizer.SkipClippedContent = true;
        File.AppendAllText(Environment.GetEnvironmentVariable("ONERENDER_TIMING_OUT") ?? "timing-shapes.txt", sb + "\n");
    }
}
