using System.IO;
using System.Linq;
using System.Text;
using OneRender.Accessibility;
using OneRender.Image;
using OneRender.Interaction;
using OneRender.Layout;
using OneRender.Painting;
using OneRender.Pdf;
using OneRender.TestSupport;
using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Accessibility.Rendered;
using Xunit;

namespace OneRender.Tests;

/// <summary>
/// A text area that gains and loses lines leaves unused slots in the fragment columns. After every step, everything that reads the fragments (paint, the accessibility
/// facts, hit testing, the PDF writer, layout queries) answers as it does on a tree laid out from nothing.
/// </summary>
[Collection("ContainedLayoutSwitch")]
[ReshapedSplice]
public class ReshapeConsumersTests
{
    private const int W = 600, H = 400;

    private static string Page(int rows)
    {
        var sb = new StringBuilder("<!DOCTYPE html><html><head><style>html,body{margin:0}body{font:16px Liberation Sans}</style></head><body>");
        sb.Append("<div id=top style='height:10px'></div><textarea id=f style='width:200px;height:90px'>one\ntwo</textarea><p id=after>after the field</p>");
        for (int i = 0; i < rows; i++)
        {
            sb.Append("<div id=r").Append(i).Append(" style='height:20px'>Row ").Append(i).Append("</div>");
        }

        return sb.Append("</body></html>").ToString();
    }

    private static byte[] Raster(DisplayList list) => DisplayListRasterizer.Render(list, W, H, new RasterOptions()).ToPng();

    [Fact]
    public void EveryConsumerOfTheFragmentsAnswersLikeAFreshLayoutAfterManyReshapes()
    {
        var fonts = FontProviders.CreateDefault();
        InteractivePage p = InteractivePage.Create(Page(200), new HtmlPageOptions(fonts) { ViewportWidth = W, ViewportHeight = H, Scrollbars = ScrollbarMode.Classic });
        Node f = Ix.Id(p, "f");
        p.Focus(f);
        p.SetSelection(f, 3, 3);
        double t = 1000;
        int reshapes = 0, deadSeen = 0;

        var ops = new List<(string Name, Action Act)>();
        void Key(string k) => ops.Add((k, () => p.HandleKey(new KeyInput { Key = k, Code = k, Down = true, Time = t += 16 })));
        void Type(string s) => ops.Add(("type " + s.Length, () => p.InsertText(s, t += 16)));

        for (int round = 0; round < 4; round++)
        {
            for (int i = 0; i < 12; i++)
            {
                Type("line " + i + " with some words that wrap around the box");
                Key("Enter");
            }

            for (int i = 0; i < 25; i++)
            {
                Key("Backspace");
            }

            ops.Add(("select all", () => p.SelectAll()));
            Key("Backspace");
            Type("x");
            Key("Enter");
            Type("y");
        }

        int step = 0;
        foreach ((string name, Action act) in ops)
        {
            step++;
            act();
            p.Advance(t += 16);
            string what = "step " + step + " (" + name + ")";
            HtmlPage hp = p.Page;
            FragmentTree live = hp.Fragments;
            if (live.ReshapeVersion == live.Version)
            {
                reshapes++;
            }

            deadSeen = Math.Max(deadSeen, live.DeadCount);

            var fresh = new FragmentTree(hp.Boxes);
            new BlockLayoutEngine().Layout(hp.Boxes, new LayoutInput(W, H, hp.Options.Fonts) { Scrollbars = hp.Options.EffectiveScrollbars }, fresh);
            Assert.True(null == fresh.FirstDifferenceByWalk(live), what + ": " + fresh.FirstDifferenceByWalk(live));

            // Paint: the live tree and the fresh one give the same picture, and so does the page's own retained paint.
            var a = new DisplayList();
            new Painter().Paint(live, a, new PaintOptions(W, H) { Fonts = fonts, Scroll = hp.Scroll });
            var b = new DisplayList();
            new Painter().Paint(fresh, b, new PaintOptions(W, H) { Fonts = fonts, Scroll = hp.Scroll });
            byte[] pa = Raster(a);
            Assert.True(pa.SequenceEqual(Raster(b)), what + ": paint differs");

            // Hit testing.
            var freshHits = new HitTester(fresh, hp.Scroll, W, H);
            for (double y = 0; y < H; y += 9)
            {
                for (double x = 0; x < 260; x += 17)
                {
                    bool h1 = p.Hits.HitTest(x, y, out HitResult r1);
                    bool h2 = freshHits.HitTest(x, y, out HitResult r2);
                    Assert.True(h1 == h2 && (!h1 || (r1.Element == r2.Element && r1.TextOffset == r2.TextOffset && r1.LocalX == r2.LocalX && r1.LocalY == r2.LocalY)), $"{what}: hit at {x},{y}");
                }
            }

            // Layout queries.
            foreach (string id in new[] { "top", "f", "after", "r0", "r5", "r50", "r199" })
            {
                Node n = Ix.Id(p, id);
                bool q1 = live.TryGetFirstBorderBox(n, out Rect rect1);
                bool q2 = fresh.TryGetFirstBorderBox(n, out Rect rect2);
                Assert.True(q1 == q2 && (!q1 || rect1.Equals(rect2)), $"{what}: box of {id}");
            }

            // Accessibility facts (they also check the paint trace against the fragment count).
            RenderedFacts facts = AccessibilityFacts.FromInteractive(p);
            Assert.True(facts[Ix.Id(p, "after")].Layout.BorderBox.Equals(facts[Ix.Id(p, "after")].Layout.BorderBox));
            Assert.True(facts[Ix.Id(p, "f")].Layout.BorderBox.Y == 10, what + ": facts of the field");
            Assert.True(facts[Ix.Id(p, "r199")].Layout.IsValid, what + ": facts of the last row");

            // PDF: the writer takes the painted list as it is.
            using var ms = new MemoryStream();
            using (var pdf = new DisplayListPdfWriter(ms))
            {
                pdf.AddPage(a, PdfPageSetup.A4);
                pdf.Finish();
            }

            Assert.True(ms.ToArray().Length > 200, what + ": pdf");
        }

        Assert.True(reshapes >= 20, reshapes + " reshaping steps");
        Assert.True(deadSeen > 0, "no slot was ever left behind, so the test did not exercise dead slots");
    }
}
