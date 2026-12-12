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
        Rasterizer.SkipClippedContent = Environment.GetEnvironmentVariable("ONERENDER_NOSKIP") is null;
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

    private static string TableRows(int n)
    {
        var sb = new StringBuilder();
        for (int i = 0; i < n; i++)
        {
            sb.Append("<div style='display:flex;height:36px;border-bottom:1px solid #e5e5e5;align-items:center'><div style='width:260px;padding:0 8px;overflow:hidden'>Person ").Append(i)
                .Append("</div><div style='width:240px;overflow:hidden'>person").Append(i).Append("@example.com</div><div style='width:80px;border-radius:10px;background:#eef;padding:2px 6px'>Design</div></div>");
        }

        return sb.ToString();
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

        var (page, painter, list, options) = Open(Doc("<input style='display:block;margin:8px;width:200px'><div id=s style='height:340px;overflow:auto;border:1px solid #ccc;border-radius:6px'>" + TableRows(rows) + "</div>"));
        var surface = DisplayListRasterizer.Render(list.Current, W, H, new RasterOptions());
        list.ClearDamage();
        var ro = new RasterOptions();
        double worstStep = 0, t = 1000, bestStep = double.MaxValue, bestFull = double.MaxValue, bestMoved = double.MaxValue, bestFloor = double.MaxValue;
        int items = list.Current.Count, moved = 0;
        string split = "";
        for (int i = 0; i < 60; i++)
        {
            long s = Stopwatch.GetTimestamp();
            InputOutcome oc = page.HandleWheel(new WheelInput { X = 100, Y = 100, DeltaY = 36, Time = t += 16 });
            if (painter.PatchScroll(list) < 0)
            {
                page.Repaint(painter, list, in options);
            }

            double step = Stopwatch.GetElapsedTime(s).TotalMilliseconds;
            if (step > 5 && i >= 10)
            {
                split = $" (heal{(painter.LastPaintReused ? " reusing the classification" : "")}: run {painter.LastRunMs:F1} = prepass {painter.LastPrepassMs:F1} + execute {painter.LastExecuteMs:F1})";
            }

            bool hasMove = list.Damage.MoveCount > 0;
            // The whole damage drawn, as a host that ignores moves does; then the same step with the move.
            var copy = new RgbaImage(W, H, (byte[])surface.Pixels.Clone());
            RectI region = list.Damage.ToDevicePixels(1f);
            s = Stopwatch.GetTimestamp();
            DisplayListRasterizer.RenderRegion(list.Current, copy, region, ro);
            double full = Stopwatch.GetElapsedTime(s).TotalMilliseconds;
            s = Stopwatch.GetTimestamp();
            DisplayListRasterizer.RenderDamage(list.Current, surface, list.Damage, ro);
            double mv = Stopwatch.GetElapsedTime(s).TotalMilliseconds;
            Assert.True(copy.Pixels.AsSpan().SequenceEqual(surface.Pixels), "moved and whole redraw agree");
            list.ClearDamage();
            s = Stopwatch.GetTimestamp();
            DisplayListRasterizer.RenderRegion(list.Current, copy, new RectI(0, 0, 2, 2), ro);
            double floor = Stopwatch.GetElapsedTime(s).TotalMilliseconds;
            if (i >= 10)
            {
                moved += hasMove ? 1 : 0;
                worstStep = Math.Max(worstStep, step);
                bestStep = Math.Min(bestStep, step);
                bestFull = Math.Min(bestFull, full);
                bestMoved = Math.Min(bestMoved, mv);
                bestFloor = Math.Min(bestFloor, floor);
            }
        }

        File.AppendAllText(Environment.GetEnvironmentVariable("ONERENDER_TIMING_OUT") ?? "timing-shapes.txt",
            $"scroll-step rows={rows} items={items} wheel+patch {bestStep:F3} ms (the step that paints the band again {worstStep:F3} ms); raster whole damage {bestFull:F3} ms, with move {bestMoved:F3} ms ({moved} of 50 steps moved){split}; 2x2 region {bestFloor:F3} ms\n");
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
        Rasterizer.SkipClippedContent = false;
        RgbaImage full;
        try
        {
            full = DisplayListRasterizer.Render(list.Current, W, H, ro);
        }
        finally
        {
            Rasterizer.SkipClippedContent = true;
        }

        Assert.True(Inked(full) > 2000, "the page shows something");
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

    private static string VirtualHtml(int visible, int total)
    {
        var sb = new StringBuilder("<!DOCTYPE html><body style='margin:0;background:#fff;font:14px sans-serif'><div id=s style='height:400px;overflow:auto;border:1px solid #ccc'><div id=l style='padding-top:0px;height:").Append(total * 36).Append("px;box-sizing:border-box'>");
        for (int i = 0; i < visible; i++)
        {
            sb.Append(VirtualRow(i));
        }

        return sb.Append("</div></div></body>").ToString();
    }

    private static string VirtualRow(int i) =>
        "<div style='display:flex;height:36px;box-sizing:border-box;border-bottom:1px solid #e5e5e5;align-items:center'><div style='width:300px;padding:0 8px'>Person " + i + "</div><div style='width:240px'>person" + i + "@example.com</div></div>";

    [Theory]
    [InlineData(1000)]
    [InlineData(100000)]
    public void VirtualListStepCost(int total)
    {
        if (Environment.GetEnvironmentVariable("ONERENDER_TIMING") is null)
        {
            return;
        }

        HitTester.CrossCheck = false;
        var fonts = FontProviders.CreateDefault();
        RecursiveAI.OneHtml.Mutation.MutableDocument doc = RecursiveAI.OneHtml.Mutation.MutableDocument.Parse(VirtualHtml(14, total));
        var page = InteractivePage.Create(doc, new HtmlPageOptions(fonts) { ViewportWidth = W, ViewportHeight = H, Scrollbars = ScrollbarMode.Classic });
        var painter = new Painter();
        var list = new RetainedDisplayList();
        var options = new PaintOptions(W, H) { Fonts = fonts, Scroll = page.Page.Scroll, Images = new ImageStore(_ => null) };
        page.Repaint(painter, list, in options);
        RecursiveAI.OneHtml.Mutation.MutableNode sNode = doc.GetElementById("s");
        RecursiveAI.OneHtml.Mutation.MutableNode listEl = doc.GetElementById("l");
        var surface = new RgbaImage(W, H, new byte[W * H * 4]);
        var ro = new RasterOptions();
        double t = 1000, bestEdit = double.MaxValue, bestRepaint = double.MaxValue, bestRaster = double.MaxValue;
        int first = 0, next = 14;
        string detail = "", detail0 = "";
        for (int i = 0; i < 40; i++)
        {
            list.Damage.Clear();
            long s0 = Stopwatch.GetTimestamp();
            page.ScrollBy(sNode, new ScrollToOptions { Top = 36 });
            painter.PatchScroll(list);
            listEl.RemoveChild(listEl.FirstChild);
            listEl.SetAttribute("style", "padding-top:" + (++first * 36) + "px;height:" + (total * 36) + "px;box-sizing:border-box");
            RecursiveAI.OneHtml.Mutation.MutableNode row = doc.CreateElement("div");
            row.SetAttribute("style", "display:flex;height:36px;box-sizing:border-box;border-bottom:1px solid #e5e5e5;align-items:center");
            row.SetInnerHtml("<div style='width:300px;padding:0 8px'>Person " + next + "</div><div style='width:240px'>person" + next + "@example.com</div>");
            next++;
            listEl.AppendChild(row);
            page.Advance(t += 16);
            double edit = Stopwatch.GetElapsedTime(s0).TotalMilliseconds;
            long s1 = Stopwatch.GetTimestamp();
            page.Repaint(painter, list, in options);
            double rep = Stopwatch.GetElapsedTime(s1).TotalMilliseconds;
            RectI region = list.Damage.ToDevicePixels(1f);
            if (i < 3 || (i % 5 == 0))
            {
                var fresh = new RetainedDisplayList();
                new Painter().Paint(page.Page.Fragments, fresh, options);
                bool same = DisplayListRasterizer.Render(fresh.Current, W, H, ro).Pixels.AsSpan().SequenceEqual(DisplayListRasterizer.Render(list.Current, W, H, ro).Pixels);
                detail0 += $" [step {i} top {page.Layout.ScrollTop(sNode)}: damage {list.Damage.Count} {list.Damage.Bounds} equal {same} items {list.Current.Count} vs {fresh.Current.Count}]";
            }

            long s2 = Stopwatch.GetTimestamp();
            DisplayListRasterizer.RenderRegion(list.Current, surface, region, ro);
            double ras = Stopwatch.GetElapsedTime(s2).TotalMilliseconds;
            if (i >= 8)
            {
                bestEdit = Math.Min(bestEdit, edit);
                bestRepaint = Math.Min(bestRepaint, rep);
                bestRaster = Math.Min(bestRaster, ras);
            }

            detail = $" last: damage {list.Damage.Count} rects, {region.Width}x{region.Height} at {region.X},{region.Y}, patched {painter.PatchedPaints} unit {painter.UnitRepaints} shifted {painter.ShiftedPaints} (declines: patch '{painter.LastPatchDecline}' unit '{painter.LastUnitDecline}')";
        }

        File.AppendAllText(Environment.GetEnvironmentVariable("ONERENDER_TIMING_OUT") ?? "timing-shapes.txt",
            $"virtual-step total={total} items={list.Current.Count} scroll+edit {bestEdit:F3} repaint {bestRepaint:F3} raster {bestRaster:F3} ms;{detail0}{detail}\n");
    }

    [Fact]
    public void DumpScrollerList()
    {
        if (Environment.GetEnvironmentVariable("ONERENDER_DUMP") is null)
        {
            return;
        }

        var (page, painter, list, options) = Open(ScrollerHtml(30, scrollerStyle: "height:200px;overflow:auto;border:3px solid #888;border-radius:6px;box-shadow:0 1px 4px #0004;background:#eef"));
        var sb = new StringBuilder();
        for (int i = 0; i < list.Current.Count; i++)
        {
            DisplayItem it = list.Current[i];
            sb.Append($"{i} {it.Kind} parent {it.ParentIndex} match {it.MatchIndex} dev {it.RootBounds.X},{it.RootBounds.Y} {it.RootBounds.Width}x{it.RootBounds.Height}\n");
        }

        File.AppendAllText(Environment.GetEnvironmentVariable("ONERENDER_TIMING_OUT") ?? "timing-shapes.txt", sb.ToString());
    }

    // ---------------------------------------------------------------- scrolls move pixels

    internal static string Rows2(int n, string style = "height:24px;padding:0 6px;border-bottom:1px solid #ddd")
    {
        var sb = new StringBuilder();
        for (int i = 0; i < n; i++)
        {
            sb.Append("<div style='").Append(style).Append("'>Row ").Append(i).Append(" with some text</div>");
        }

        return sb.ToString();
    }

    internal static string Doc(string body, string head = "") =>
        "<!DOCTYPE html><style>" + head + "</style><body style='margin:0;background:#fff;font:14px sans-serif'>" + body + "</body>";

    public static TheoryData<string, string> MoveScenes() => new()
    {
        { "plain", Doc("<div id=s style='height:300px;overflow:auto'>" + Rows2(200) + "</div>") },
        { "bordered-rounded", Doc("<div id=s style='margin:10px;height:300px;overflow:auto;border:3px solid #888;border-radius:8px;box-shadow:0 1px 6px #0005;background:#eef'>" + Rows2(200) + "</div>") },
        { "page-with-bars", Doc(Rows2(400)) },
        { "gradient-under", Doc("<div id=s style='height:300px;overflow:auto;background:linear-gradient(#fff,#abc)'>" + Rows2(200) + "</div>") },
        { "nested", Doc("<div id=s style='height:320px;overflow:auto;border:1px solid #999'>" + Rows2(5) + "<div id=in style='height:150px;overflow:auto;margin:8px;border:1px solid #c00'>" + Rows2(60) + "</div>" + Rows2(80) + "</div>") },
        { "sticky-header", Doc("<div id=s style='height:300px;overflow:auto'><div style='position:sticky;top:0;background:#ffd;height:28px'>Header</div>" + Rows2(200) + "</div>") },
        { "fixed-bar", Doc("<div style='position:fixed;top:0;left:0;right:0;height:30px;background:#cfc'>Fixed</div><div style='padding-top:30px'>" + Rows2(300) + "</div>") },
        { "horizontal", Doc("<div id=s style='width:300px;height:120px;overflow:auto;white-space:nowrap'><div style='width:3000px;height:60px;background:repeating-linear-gradient(90deg,#fdd 0 40px,#dfd 40px 80px)'>wide wide wide</div></div>") },
        { "overlay-over-content", Doc("<div style='position:relative'><div id=s style='height:300px;overflow:auto'>" + Rows2(200) + "</div><div style='position:absolute;left:20px;top:20px;width:120px;height:40px;background:#fc0;opacity:.7'>over</div></div>") },
        { "images-and-shadows", Doc("<div id=s style='height:300px;overflow:auto'>" + Rows2(100, "height:30px;margin:4px;box-shadow:0 2px 4px #0006;border-radius:6px;background:#fafafa") + "</div>") },
        { "pill-clip", Doc("<div id=s style='height:300px;overflow:auto;border-radius:40px;background:#f4f4ff'>" + Rows2(200) + "</div>") },
        { "translated-parent", Doc("<div style='transform:translate(10px,5px)'><div id=s style='height:300px;overflow:auto;border:1px solid #666'>" + Rows2(200) + "</div></div>") },
        { "opacity-parent", Doc("<div style='opacity:.8'><div id=s style='height:300px;overflow:auto'>" + Rows2(200) + "</div></div>") },
        { "no-bars", Doc("<div id=s style='height:300px;overflow:auto;scrollbar-width:none'>" + Rows2(200) + "</div>") },
    };

    private static int Inked(RgbaImage img)
    {
        int n = 0;
        for (int i = 0; i < img.Pixels.Length; i += 4)
        {
            if (img.Pixels[i] != 255 || img.Pixels[i + 1] != 255 || img.Pixels[i + 2] != 255)
            {
                n++;
            }
        }

        return n;
    }

    [Theory]
    [MemberData(nameof(MoveScenes))]
    public void LeavingOutClippedContentDoesNotChangeAPicture(string name, string html)
    {
        var (_, _, list, _) = Open(html);
        var ro = new RasterOptions();
        Rasterizer.SkipClippedContent = false;
        RgbaImage walked;
        try
        {
            walked = DisplayListRasterizer.Render(list.Current, W, H, ro);
        }
        finally
        {
            Rasterizer.SkipClippedContent = true;
        }

        Assert.True(Inked(walked) > 500, name + " shows something");
        Assert.True(walked.Pixels.AsSpan().SequenceEqual(DisplayListRasterizer.Render(list.Current, W, H, ro).Pixels), name);
        var rng = new Random(3);
        for (int i = 0; i < 25; i++)
        {
            var r = new RectI(rng.Next(0, W - 1), rng.Next(0, H - 1), rng.Next(1, 160), rng.Next(1, 90));
            var surface = new RgbaImage(W, H, (byte[])walked.Pixels.Clone());
            DisplayListRasterizer.RenderRegion(list.Current, surface, r, ro);
            Assert.True(walked.Pixels.AsSpan().SequenceEqual(surface.Pixels), $"{name} region {r}");
        }
    }

    private static byte[] FullRaster(DisplayList l, float dpr, int w, int h) =>
        DisplayListRasterizer.Render(l, (int)(w * dpr), (int)(h * dpr), new RasterOptions { DevicePixelRatio = dpr }).Pixels;

    [Theory]
    [MemberData(nameof(MoveScenes))]
    public void AScrollLeavesTheSamePixelsAsAFullPaint(string name, string html)
    {
        foreach (float dpr in new[] { 1f, 1.5f, 2f })
        {
            var (page, painter, list, options) = Open(html);
            var ro = new RasterOptions { DevicePixelRatio = dpr };
            var surface = DisplayListRasterizer.Render(list.Current, (int)(W * dpr), (int)(H * dpr), ro);
            Assert.True(Inked(surface) > 500, "the page shows something");
            list.ClearDamage();
            var rng = new Random(5);
            int moves = 0, steps = 0, reused = 0;
            var refusals = new List<string>();
            double t = 1000;
            Node s = Ix.Id(page, "s");
            for (int i = 0; i < 40; i++)
            {
                InputOutcome oc;
                switch (i % 4)
                {
                    case 0:
                        oc = page.HandleWheel(new WheelInput { X = 100, Y = 60, DeltaY = rng.Next(1, 3) * 24 * (i % 8 == 4 ? -1 : 1), Time = t += 16 });
                        break;
                    case 1:
                        oc = page.HandleWheel(new WheelInput { X = 100, Y = 60, DeltaX = rng.Next(-2, 3) * 20, DeltaY = rng.Next(-60, 90), Time = t += 16 });
                        break;
                    case 2:
                        oc = page.HandleKey(new KeyInput { Key = i % 8 == 2 ? "ArrowDown" : "PageUp", Code = i % 8 == 2 ? "ArrowDown" : "PageUp", Down = true, Time = t += 16 });
                        break;
                    default:
                        oc = (s.IsNull ? page.ScrollViewportBy(new ScrollToOptions { Top = rng.Next(-80, 120) }) : page.ScrollBy(s, new ScrollToOptions { Top = rng.Next(-80, 120) + (i % 12 == 3 ? 0.5 : 0) })) ? InputOutcome.Scrolled : InputOutcome.None;
                        break;
                }

                string trace = "";
                if ((oc & InputOutcome.Scrolled) != 0)
                {
                    steps++;
                    DisplayList before = list.Current;
                    int patched = painter.PatchScroll(list);
                    trace = $"patch {patched} healed {!ReferenceEquals(before, list.Current)} damage {list.Damage.Count}; ";
                    if (patched < 0)
                    {
                        page.Repaint(painter, list, in options);
                    }
                }

                if ((oc & (InputOutcome.Relaid | InputOutcome.EditChanged)) != 0)
                {
                    page.Repaint(painter, list, in options);
                }

                if (i % 7 == 3)
                {
                    // Two scrolls before the host draws: the first one's move no longer describes what changed.
                    bool pending = list.Damage.Count > 0;
                    InputOutcome second = page.HandleWheel(new WheelInput { X = 100, Y = 60, DeltaY = 48, Time = t += 16 });
                    oc |= second;
                    DisplayList before2 = list.Current;
                    int patched2 = (second & InputOutcome.Scrolled) != 0 ? painter.PatchScroll(list) : -9;
                    trace += $"second {second} patch {patched2} healed {!ReferenceEquals(before2, list.Current)} damage {list.Damage.Count} {list.Damage.Bounds.Width}x{list.Damage.Bounds.Height}; ";
                    if (patched2 == -1)
                    {
                        page.Repaint(painter, list, in options);
                    }

                    if (pending && (second & InputOutcome.Scrolled) != 0)
                    {
                        Assert.Equal(0, list.Damage.MoveCount);
                    }
                }

                if (list.Current.Count > 0 && painter.LastPaintReused)
                {
                    reused++;
                }

                moves += list.Damage.MoveCount;
                if (list.Damage.MoveCount == 0 && (oc & InputOutcome.Scrolled) != 0 && refusals.Count < 3)
                {
                    refusals.Add(list.Current.LastMoveRefusal ?? "-");
                }

                DisplayListRasterizer.RenderDamage(list.Current, surface, list.Damage, ro);
                list.ClearDamage();
                byte[] fullNow = FullRaster(list.Current, dpr, W, H);
                if (!fullNow.AsSpan().SequenceEqual(surface.Pixels))
                {
                    int minX = int.MaxValue, minY = int.MaxValue, maxX = -1, maxY = -1;
                    int w = (int)(W * dpr);
                    for (int q = 0; q < fullNow.Length; q += 4)
                    {
                        if (fullNow[q] != surface.Pixels[q] || fullNow[q + 1] != surface.Pixels[q + 1] || fullNow[q + 2] != surface.Pixels[q + 2])
                        {
                            minX = Math.Min(minX, (q / 4) % w);
                            maxX = Math.Max(maxX, (q / 4) % w);
                            minY = Math.Min(minY, (q / 4) / w);
                            maxY = Math.Max(maxY, (q / 4) / w);
                        }
                    }

                    Assert.Fail($"{name} dpr {dpr} step {i} ({oc}) after {moves} moves: differs in x {minX}..{maxX}, y {minY}..{maxY}; damage {list.Damage.Count} rects, bounds {list.Damage.Bounds}, moves {list.Damage.MoveCount}; {trace}");
                }

                var fresh = new RetainedDisplayList();
                new Painter().Paint(page.Page.Fragments, fresh, options);
                Assert.True(FullRaster(fresh.Current, dpr, W, H).AsSpan().SequenceEqual(surface.Pixels), $"{name} dpr {dpr} step {i} against a fresh paint");
            }

            if (name == "plain")
            {
                Assert.True(reused > 0 && moves > 0, "a long scroll paints the band again from the last classification and copies the rest");
            }

            File.AppendAllText(Environment.GetEnvironmentVariable("ONERENDER_TIMING_OUT") ?? "timing-shapes.txt", $"moves {name} dpr {dpr}: {moves} of {steps} scroll steps moved pixels (refused: {string.Join("; ", refusals)})\n");
        }
    }

    private static string EditorInScroller(int rows, string editor) =>
        Doc("<div id=s style='height:300px;overflow:auto'>" + editor + Rows2(rows, "height:20px") + "</div>");

    public static TheoryData<string, int> EditCases()
    {
        var d = new TheoryData<string, int>();
        foreach (string c in new[] { "grow-editor", "textarea", "input" })
        {
            foreach (int rows in new[] { 1000, 20000, 100000 })
            {
                d.Add(c, rows);
            }
        }

        return d;
    }

    [Theory]
    [MemberData(nameof(EditCases))]
    public void EditInAScrollerCost(string name, int rows)
    {
        bool timing = Environment.GetEnvironmentVariable("ONERENDER_TIMING") is not null;
        if (!timing && rows > 1000)
        {
            return;
        }

        string editor = name switch
        {
            "grow-editor" => "<div id=f contenteditable style='width:200px'>abc</div>",
            "textarea" => "<textarea id=f style='display:block;width:200px;height:60px'>one two three</textarea>",
            _ => "<input id=f style='display:block;width:200px' value='hello world'>",
        };
        Painter.ScrollerBarsPatchEnabled = Environment.GetEnvironmentVariable("ONERENDER_NOBARS") != "1";
        var (page, painter, list, options) = Open(EditorInScroller(rows, editor));
        var ro = new RasterOptions();
        var surface = DisplayListRasterizer.Render(list.Current, W, H, ro);
        list.ClearDamage();
        Node f = Ix.Id(page, "f");
        double t = 1000;
        page.Focus(f);
        page.SetSelection(f, 0, 0);
        var steps = new List<(string Label, Action Act)> { ("type", () => page.InsertText("x", t += 16)) };

        if (name == "grow-editor")
        {
            steps.Add(("enter", () => page.HandleKey(new KeyInput { Key = "Enter", Code = "Enter", Down = true, Time = t += 16 })));
        }

        steps.Add(("backspace", () => page.HandleKey(new KeyInput { Key = "Backspace", Code = "Backspace", Down = true, Time = t += 16 })));
        var sb = new StringBuilder($"edit-in-scroller {name} rows={rows}:");
        double[] best = new double[steps.Count];
        Array.Fill(best, double.MaxValue);
        for (int round = 0; round < (timing ? 8 : 3); round++)
        {
            for (int k = 0; k < steps.Count; k++)
            {
                long s0 = Stopwatch.GetTimestamp();
                steps[k].Act();
                page.Advance(t += 16);
                page.Repaint(painter, list, in options);
                double ms = Stopwatch.GetElapsedTime(s0).TotalMilliseconds;
                if (round >= 2)
                {
                    best[k] = Math.Min(best[k], ms);
                }

                DisplayListRasterizer.RenderDamage(list.Current, surface, list.Damage, ro);
                list.ClearDamage();
                var fresh = new RetainedDisplayList();
                PaintOptions framed = options with { Form = page.Page.Form, Editing = page.Page.Form.ActiveView, HostEditing = page.Page.Form.HostView, Spelling = page.Page.Form.Spelling, SmallResizeHandle = false };
                new Painter().Paint(page.Page.Fragments, fresh, framed);
                Assert.True(DisplayListRasterizer.Render(fresh.Current, W, H, ro).Pixels.AsSpan().SequenceEqual(surface.Pixels), $"{name} {steps[k].Label} round {round}");
            }
        }

        if (timing)
        {
            for (int k = 0; k < steps.Count; k++)
            {
                sb.Append($" {steps[k].Label} {best[k]:F3} ms;");
            }

            sb.Append($" patched {painter.PatchedPaints} unit {painter.UnitRepaints} shifted {painter.ShiftedPaints} reshaped {painter.ReshapedPaints}; last declines: patch '{painter.LastPatchDecline}' unit '{painter.LastUnitDecline}'; layout '{page.Page.Updater!.ContainedRefusal}' {page.Page.Updater.ContainedRefusalDetail}");
            File.AppendAllText(Environment.GetEnvironmentVariable("ONERENDER_TIMING_OUT") ?? "timing-shapes.txt", sb + "\n");
        }
    }

    [Theory]
    [InlineData(1f)]
    [InlineData(2f)]
    public void AnEditThatGrowsAScrollerContentRepaintsTheEditorAndTheBars(float dpr)
    {
        // A short scroller: each new line changes the thumb's length and the range the scroll position is clamped to.
        var (page, painter, list, options) = Open(Doc("<div id=s style='height:150px;overflow:auto'><div id=f contenteditable style='width:200px'>abc</div>" + Rows2(8, "height:20px") + "</div>"));
        var ro = new RasterOptions { DevicePixelRatio = dpr };
        RgbaImage surface = DisplayListRasterizer.Render(list.Current, (int)(W * dpr), (int)(H * dpr), ro);
        list.ClearDamage();
        Node f = Ix.Id(page, "f");
        page.Focus(f);
        page.SetSelection(f, 0, 0);
        double t = 1000;
        for (int i = 0; i < 6; i++)
        {
            page.HandleKey(new KeyInput { Key = i < 4 ? "Enter" : "Backspace", Code = i < 4 ? "Enter" : "Backspace", Down = true, Time = t += 16 });
            page.Advance(t += 16);
            page.Repaint(painter, list, in options);
            DisplayListRasterizer.RenderDamage(list.Current, surface, list.Damage, ro);
            list.ClearDamage();
            var fresh = new RetainedDisplayList();
            new Painter().Paint(page.Page.Fragments, fresh, options with { Form = page.Page.Form, Editing = page.Page.Form.ActiveView, HostEditing = page.Page.Form.HostView, Spelling = page.Page.Form.Spelling, SmallResizeHandle = false });
            Assert.True(DisplayListRasterizer.Render(fresh.Current, (int)(W * dpr), (int)(H * dpr), ro).Pixels.AsSpan().SequenceEqual(surface.Pixels), "step " + i);
        }

        Assert.True(painter.ReshapedPaints >= 4, "the scroller's bars were rewritten in place, reshaped " + painter.ReshapedPaints + ", unit decline " + painter.LastUnitDecline);
    }

    [Theory]
    [InlineData(0.5)]
    [InlineData(40.0)]
    [InlineData(40.5)]
    public void ARotatedScrollerShowsAFreshPaintAfterAScroll(double top)
    {
        var (page, painter, list, options) = Open(Doc("<div style='transform:rotate(2deg);margin:40px'><div id=s style='height:200px;overflow:auto'>" + Rows2(200) + "</div></div>"));
        list.ClearDamage();
        Assert.True(page.ScrollBy(Ix.Id(page, "s"), new ScrollToOptions { Top = top }));
        int changed = painter.PatchScroll(list);
        Assert.Equal(0, list.Damage.MoveCount);
        var fresh = new RetainedDisplayList();
        new Painter().Paint(page.Page.Fragments, fresh, options);
        var ro = new RasterOptions();
        bool same = DisplayListRasterizer.Render(fresh.Current, W, H, ro).Pixels.AsSpan().SequenceEqual(DisplayListRasterizer.Render(list.Current, W, H, ro).Pixels);
        Assert.True(same, "the retained list equals a fresh paint");
    }
}
