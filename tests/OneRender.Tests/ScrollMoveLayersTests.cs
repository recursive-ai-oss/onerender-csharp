using System.IO;
using OneRender.Image;
using OneRender.Interaction;
using OneRender.Painting;
using OneRender.TestSupport;
using RecursiveAI.OneHtml;
using Xunit;

namespace OneRender.Tests;

/// <summary>
/// A scroll of the document, and of a scroller whose rows are layers of their own, reports a move when copying the old picture and drawing
/// the strip equals a full paint; the pixels after the move and the rest of the damage are those of a full paint at every scale.
/// </summary>
[Collection("ContainedLayoutSwitch")]
public class ScrollMoveLayersTests
{
    private const int W = 600, H = 400;

    private static string Layered(int n, string rowStyle) =>
        ScrollCostTests.Rows2(n, "height:24px;padding:0 6px;border-bottom:1px solid #ddd;" + rowStyle);

    public static TheoryData<string, string, bool> Scenes() => new()
    {
        { "document", ScrollCostTests.Doc(ScrollCostTests.Rows2(400)), true },
        { "document-no-bars", ScrollCostTests.Doc(ScrollCostTests.Rows2(400), "html{scrollbar-width:none}"), true },
        { "document-sticky-header", ScrollCostTests.Doc("<div style='position:sticky;top:0;background:#ffd;height:28px'>Header</div>" + ScrollCostTests.Rows2(400)), true },
        { "document-fixed-side", ScrollCostTests.Doc("<div style='position:fixed;top:0;right:0;bottom:0;width:50px;background:#cfc'>Side</div>" + ScrollCostTests.Rows2(400)), true },
        { "document-fixed-corner", ScrollCostTests.Doc("<div style='position:fixed;right:30px;bottom:20px;width:60px;height:40px;background:#cfc;border-radius:8px'>Fab</div>" + ScrollCostTests.Rows2(400)), false },
        { "document-20k", ScrollCostTests.Doc(ScrollCostTests.Rows2(20000)), true },
        { "scroller-sticky-header", ScrollCostTests.Doc("<div id=s style='height:300px;overflow:auto'><div style='position:sticky;top:0;background:#ffd;height:28px'>Header</div>" + ScrollCostTests.Rows2(300) + "</div>"), true },
        { "opacity-card", ScrollCostTests.Doc("<div style='margin:10px;opacity:.9;border:1px solid #888;border-radius:8px;box-shadow:0 1px 6px #0005'><div id=s style='height:300px;overflow:auto'>" + ScrollCostTests.Rows2(300) + "</div></div>"), false },
        { "document-fixed-bar", ScrollCostTests.Doc("<div style='position:fixed;top:0;left:0;right:0;height:30px;background:#cfc'>Fixed</div><div style='padding-top:30px'>" + ScrollCostTests.Rows2(400) + "</div>"), true },
        { "document-gradient", ScrollCostTests.Doc(ScrollCostTests.Rows2(400), "html{background:linear-gradient(#fff,#abc)}"), false },
        { "document-layers", ScrollCostTests.Doc(Layered(400, "will-change:transform")), true },
        { "scroller-will-change", ScrollCostTests.Doc("<div id=s style='height:300px;overflow:auto'>" + Layered(300, "will-change:transform") + "</div>"), true },
        { "scroller-opacity", ScrollCostTests.Doc("<div id=s style='height:300px;overflow:auto'>" + Layered(300, "opacity:.99") + "</div>"), true },
        { "scroller-transform", ScrollCostTests.Doc("<div id=s style='height:300px;overflow:auto'>" + Layered(300, "transform:translate(0,0)") + "</div>"), true },
        { "scroller-layers-bordered", ScrollCostTests.Doc("<div id=s style='margin:10px;height:300px;overflow:auto;border:2px solid #888;border-radius:8px;background:#eef'>" + Layered(300, "will-change:opacity") + "</div>"), true },
        { "scroller-layers-overlay", ScrollCostTests.Doc("<div style='position:relative'><div id=s style='height:300px;overflow:auto'>" + Layered(300, "opacity:.99") + "</div><div style='position:absolute;left:20px;top:20px;width:120px;height:40px;background:#fc0;opacity:.7'>over</div></div>"), false },
    };

    private static byte[] FullRaster(DisplayList l, float dpr) =>
        DisplayListRasterizer.Render(l, (int)(W * dpr), (int)(H * dpr), new RasterOptions { DevicePixelRatio = dpr }).Pixels;

    [Theory]
    [MemberData(nameof(Scenes))]
    public void ADocumentOrLayeredScrollLeavesTheSamePixelsAsAFullPaint(string name, string html, bool mustMove)
    {
        foreach (float dpr in new[] { 1f, 1.5f, 2f })
        {
            var (page, painter, list, options) = ScrollCostTests.Open(html);
            list.Damage.KeepsMoveOverLaterDamage = true;
            var ro = new RasterOptions { DevicePixelRatio = dpr };
            var surface = DisplayListRasterizer.Render(list.Current, (int)(W * dpr), (int)(H * dpr), ro);
            list.ClearDamage();
            Node s = page.Page.Document.GetElementById("s");
            var rng = new Random(11);
            double t = 1000;
            int moves = 0, steps = 0;
            var refusals = new List<string>();
            for (int i = 0; i < 40; i++)
            {
                InputOutcome oc;
                switch (i % 4)
                {
                    case 0:
                        oc = page.HandleWheel(new WheelInput { X = 100, Y = 120, DeltaY = rng.Next(1, 3) * 24 * (i % 8 == 4 ? -1 : 1), Time = t += 16 });
                        break;
                    case 1:
                        oc = page.HandleKey(new KeyInput { Key = i % 8 == 1 ? "ArrowDown" : "PageDown", Code = i % 8 == 1 ? "ArrowDown" : "PageDown", Down = true, Time = t += 16 });
                        break;
                    case 2:
                        oc = (s.IsNull ? page.ScrollViewport(new ScrollToOptions { Top = rng.Next(0, 600) }) : page.ScrollTo(s, new ScrollToOptions { Top = rng.Next(0, 600) })) ? InputOutcome.Scrolled : InputOutcome.None;
                        break;
                    default:
                        oc = (s.IsNull ? page.ScrollViewportBy(new ScrollToOptions { Top = rng.Next(-80, 120) }) : page.ScrollBy(s, new ScrollToOptions { Top = rng.Next(-80, 120) })) ? InputOutcome.Scrolled : InputOutcome.None;
                        break;
                }

                if ((oc & InputOutcome.Scrolled) != 0)
                {
                    steps++;
                    if (painter.PatchScroll(list) < 0)
                    {
                        page.Repaint(painter, list, in options);
                    }
                }

                page.Repaint(painter, list, in options);
                if (list.Damage.MoveCount > 0)
                {
                    moves++;
                }
                else if ((oc & InputOutcome.Scrolled) != 0 && refusals.Count < 3)
                {
                    refusals.Add(list.Current.LastMoveRefusal ?? "-");
                }

                DisplayListRasterizer.RenderDamage(list.Current, surface, list.Damage, ro);
                list.ClearDamage();
                Assert.True(FullRaster(list.Current, dpr).AsSpan().SequenceEqual(surface.Pixels), $"{name} dpr {dpr} step {i} ({oc}) after {moves} moves");
            }

            File.AppendAllText(Environment.GetEnvironmentVariable("ONERENDER_TIMING_OUT") ?? "timing-shapes.txt", $"layers {name} dpr {dpr}: {moves} of {steps} scrolls moved (refused: {string.Join("; ", refusals)})\n");
            if (mustMove && dpr == 1f)
            {
                Assert.True(moves >= steps / 3, $"{name}: {moves} of {steps} scrolls kept a move; refused: {string.Join("; ", refusals)}");
            }
        }
    }
}
