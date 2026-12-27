using System.Diagnostics;
using System.IO;
using System.Text;
using OneRender.Image;
using OneRender.Interaction;
using OneRender.Painting;
using OneRender.TestSupport;
using RecursiveAI.OneHtml;
using Xunit;

namespace OneRender.Tests;

/// <summary>
/// A scroll that leaves a move keeps it when a hover or a caret changes in the same frame, and when the scroller holds positioned boxes; the
/// pixels after the move and the rest of the damage are those of a full paint.
/// </summary>
[Collection("ContainedLayoutSwitch")]
public class ScrollMoveDamageTests
{
    private const int W = 600, H = 400;
    private const string Head = ".r:hover{background:#dde8ff}.p{position:absolute;left:0;right:0;height:24px;padding:0 6px;border-bottom:1px solid #ddd}.q{position:relative;height:24px;padding:0 6px;border-bottom:1px solid #ddd}";

    private static string PositionedRows(int n, int height = 24)
    {
        var sb = new StringBuilder();
        for (int i = 0; i < n; i++)
        {
            sb.Append("<div class='p r' style='top:").Append(i * height).Append("px'>Row ").Append(i).Append(" absolute</div>");
        }

        return sb.ToString();
    }

    private static string RelativeRows(int n)
    {
        var sb = new StringBuilder();
        for (int i = 0; i < n; i++)
        {
            sb.Append("<div class='q r'>Row ").Append(i).Append(" relative</div>");
        }

        return sb.ToString();
    }

    public static TheoryData<string, string, bool> Scenes() => new()
    {
        { "flow", ScrollCostTests.Doc("<input id=in style='display:block;margin:4px;width:160px'><div id=s style='height:300px;overflow:auto'>" + ScrollCostTests.Rows2(300, "height:24px;padding:0 6px;border-bottom:1px solid #ddd").Replace("<div style='", "<div class=r style='") + "</div>", Head), true },
        { "absolute-rows", ScrollCostTests.Doc("<input id=in style='display:block;margin:4px;width:160px'><div id=s style='height:300px;overflow:auto;position:relative'><div style='height:" + (300 * 24) + "px'>" + PositionedRows(300) + "</div></div>", Head), true },
        { "relative-rows", ScrollCostTests.Doc("<input id=in style='display:block;margin:4px;width:160px'><div id=s style='height:300px;overflow:auto'>" + RelativeRows(300) + "</div>", Head), true },
        { "mixed-sticky", ScrollCostTests.Doc("<div id=s style='height:300px;overflow:auto;position:relative'><div style='position:sticky;top:0;background:#ffd;height:28px;z-index:1'>Header</div><div style='height:" + (300 * 24) + "px'>" + PositionedRows(300) + "</div></div>", Head), false },
        { "fixed-overlay", ScrollCostTests.Doc("<div style='position:fixed;left:0;top:0;width:60px;height:40px;background:#fc0;opacity:.8;z-index:5'>over</div><div id=s style='margin-top:50px;height:300px;overflow:auto;position:relative'><div style='height:" + (300 * 24) + "px'>" + PositionedRows(300) + "</div></div>", Head), false },
        { "abs-outside-scroller", ScrollCostTests.Doc("<div style='position:relative'><div id=s style='height:300px;overflow:auto'>" + ScrollCostTests.Rows2(300).Replace("<div style='", "<div class=r style='") + "</div><div style='position:absolute;right:30px;top:20px;width:100px;height:40px;background:#cfc'>box</div></div>", Head), false },
        { "fixed-overlay-over-scroller", ScrollCostTests.Doc("<div style='position:fixed;left:0;top:20px;width:200px;height:40px;background:#fc0;opacity:.8;z-index:5'>over</div><div id=s style='margin-top:10px;height:300px;overflow:auto;position:relative'><div style='height:" + (300 * 24) + "px'>" + PositionedRows(300) + "</div></div>", Head), false },
        { "input-in-scroller", ScrollCostTests.Doc("<div id=s style='height:300px;overflow:auto;position:relative'><div style='height:" + (300 * 24) + "px'><input id=in class=p style='top:48px;width:160px;height:20px'>" + PositionedRows(300) + "</div></div>", Head), true },
        { "nested-positioned", ScrollCostTests.Doc("<div id=s style='height:300px;overflow:auto;position:relative'><div style='height:" + (300 * 24) + "px'>" + PositionedRows(100) + "<div style='position:absolute;top:2400px;left:0;right:0;height:150px;overflow:auto;position:absolute'>" + ScrollCostTests.Rows2(30) + "</div></div></div>", Head), true },
    };

    private static byte[] FullRaster(DisplayList l, float dpr) =>
        DisplayListRasterizer.Render(l, (int)(W * dpr), (int)(H * dpr), new RasterOptions { DevicePixelRatio = dpr }).Pixels;

    [Theory]
    [MemberData(nameof(Scenes))]
    public void AScrollWithHoverAndCaretChangesLeavesTheSamePixelsAsAFullPaint(string name, string html, bool mustMove)
    {
        foreach (float dpr in new[] { 1f, 1.5f, 2f })
        {
            var (page, painter, list, options) = ScrollCostTests.Open(html);
            list.Damage.KeepsMoveOverLaterDamage = true;
            var ro = new RasterOptions { DevicePixelRatio = dpr };
            var surface = DisplayListRasterizer.Render(list.Current, (int)(W * dpr), (int)(H * dpr), ro);
            list.ClearDamage();
            Node input = ScrollCostsId(page, "in");
            if (!input.IsNull)
            {
                page.Focus(input, FocusReason.Script, false);
                page.Repaint(painter, list, in options);
                DisplayListRasterizer.RenderDamage(list.Current, surface, list.Damage, ro);
                list.ClearDamage();
            }

            Node s = ScrollCostsId(page, "s");
            var rng = new Random(7);
            double t = 1000;
            int moves = 0, withLater = 0, steps = 0;
            var refusals = new List<string>();
            for (int i = 0; i < 48; i++)
            {
                // The pointer stays over the list, so every step changes the hovered row; the caret blinks between steps.
                InputOutcome oc;
                switch (i % 3)
                {
                    case 0:
                        oc = page.HandleWheel(new WheelInput { X = 100, Y = 120, DeltaY = rng.Next(1, 3) * 24 * (i % 6 == 3 ? -1 : 1), Time = t += 16 });
                        break;
                    case 1:
                        oc = page.HandleKey(new KeyInput { Key = "ArrowDown", Code = "ArrowDown", Down = true, Time = t += 16 });
                        break;
                    default:
                        oc = page.ScrollBy(s, new ScrollToOptions { Top = rng.Next(-60, 100) }) ? InputOutcome.Scrolled : InputOutcome.None;
                        break;
                }

                page.HandlePointer(new PointerInput { Action = PointerAction.Move, X = 100, Y = 120, Time = t += 16 });
                if ((oc & InputOutcome.Scrolled) != 0)
                {
                    steps++;
                    if (painter.PatchScroll(list) < 0)
                    {
                        page.Repaint(painter, list, in options);
                    }
                }

                page.Advance(t += 300);
                page.Repaint(painter, list, in options);
                if (list.Damage.MoveCount > 0)
                {
                    moves++;
                    if (list.Damage.AfterMoveCount > 0)
                    {
                        withLater++;
                    }
                }
                else if ((oc & InputOutcome.Scrolled) != 0 && refusals.Count < 3)
                {
                    refusals.Add(list.Current.LastMoveRefusal ?? "-");
                }

                DisplayListRasterizer.RenderDamage(list.Current, surface, list.Damage, ro);
                list.ClearDamage();
                Assert.True(FullRaster(list.Current, dpr).AsSpan().SequenceEqual(surface.Pixels), $"{name} dpr {dpr} step {i} ({oc}) after {moves} moves");
            }

            File.AppendAllText(Environment.GetEnvironmentVariable("ONERENDER_TIMING_OUT") ?? "timing-shapes.txt", $"move+damage {name} dpr {dpr}: {moves} of {steps} scrolls moved, {withLater} with later damage (refused: {string.Join("; ", refusals)})\n");
            if (mustMove && dpr == 1f)
            {
                Assert.True(moves >= steps / 3, $"{name}: {moves} of {steps} scrolls kept a move; refused: {string.Join("; ", refusals)}");
            }
        }
    }

    [Theory]
    [InlineData(1000)]
    [InlineData(20000)]
    [InlineData(100000)]
    public void PositionedVirtualListStepCost(int total)
    {
        if (Environment.GetEnvironmentVariable("ONERENDER_TIMING") is null)
        {
            return;
        }

        string html = ScrollCostTests.Doc("<div id=s style='height:300px;overflow:auto;position:relative'><div style='height:" + (total * 24) + "px'>" + PositionedRows(70) + "</div></div>", Head);
        var (page, painter, list, options) = ScrollCostTests.Open(html);
        list.Damage.KeepsMoveOverLaterDamage = true;
        var ro = new RasterOptions();
        var surface = DisplayListRasterizer.Render(list.Current, W, H, ro);
        list.ClearDamage();
        Node s = ScrollCostsId(page, "s");
        double t = 1000, bestStep = double.MaxValue, bestMove = double.MaxValue, bestWhole = double.MaxValue;
        int moved = 0;
        for (int i = 0; i < 40; i++)
        {
            long t0 = Stopwatch.GetTimestamp();
            page.ScrollBy(s, new ScrollToOptions { Top = i < 20 ? 24 : -24 });
            if (painter.PatchScroll(list) < 0)
            {
                page.Repaint(painter, list, in options);
            }

            page.HandlePointer(new PointerInput { Action = PointerAction.Move, X = 100, Y = 120, Time = t += 16 });
            page.Repaint(painter, list, in options);
            double step = Stopwatch.GetElapsedTime(t0).TotalMilliseconds;
            moved += list.Damage.MoveCount;
            var copy = new RgbaImage(W, H, (byte[])surface.Pixels.Clone());
            t0 = Stopwatch.GetTimestamp();
            DisplayListRasterizer.RenderRegion(list.Current, copy, list.Damage.ToDevicePixels(1f), ro);
            double whole = Stopwatch.GetElapsedTime(t0).TotalMilliseconds;
            t0 = Stopwatch.GetTimestamp();
            DisplayListRasterizer.RenderDamage(list.Current, surface, list.Damage, ro);
            double mv = Stopwatch.GetElapsedTime(t0).TotalMilliseconds;
            Assert.True(copy.Pixels.AsSpan().SequenceEqual(surface.Pixels));
            list.ClearDamage();
            if (i >= 8)
            {
                bestStep = Math.Min(bestStep, step);
                bestMove = Math.Min(bestMove, mv);
                bestWhole = Math.Min(bestWhole, whole);
            }
        }

        File.AppendAllText(Environment.GetEnvironmentVariable("ONERENDER_TIMING_OUT") ?? "timing-shapes.txt", $"positioned-virtual total={total} items={list.Current.Count} moves {moved}/40: patch+repaint {bestStep:F3} ms, raster whole damage {bestWhole:F3} ms, raster with move {bestMove:F3} ms (indicative)\n");
    }

    private static Node ScrollCostsId(InteractivePage p, string id) => p.Page.Document.GetElementById(id);

    [Fact]
    public void LaterDamageDropsTheMoveUnlessTheRegionKeepsIt()
    {
        var plain = new DamageRegion();
        plain.Add(new RectF(0, 0, 10, 10));
        plain.SetMove(new DamageMove(new RectF(1, 1, 8, 8), 0, 2));
        plain.Add(new RectF(50, 50, 5, 5));
        Assert.Equal(0, plain.MoveCount);

        var keeps = new DamageRegion { KeepsMoveOverLaterDamage = true };
        keeps.Add(new RectF(0, 0, 10, 10));
        keeps.SetMove(new DamageMove(new RectF(1, 1, 8, 8), 0, 2));
        keeps.Add(new RectF(50, 50, 5, 5));
        Assert.Equal(1, keeps.MoveCount);
        Assert.Equal(1, keeps.AfterMoveCount);
        Assert.Equal(new RectF(50, 50, 5, 5), keeps.GetAfterMove(0));
        keeps.Clear();
        Assert.Equal(0, keeps.AfterMoveCount);
    }
}
