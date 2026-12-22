using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using OneRender.Image;
using OneRender.Interaction;
using OneRender.Layout;
using OneRender.Painting;
using OneRender.Tree;
using OneRender.TestSupport;
using RecursiveAI.OneHtml;
using Xunit;

namespace OneRender.Tests;

/// <summary>
/// A pointer move that changes which rows match <c>:hover</c>, typing into a field with spelling marks, and typing in a page without a doctype cost what
/// they touch, and leave the page exactly as a pass over the whole page makes it: styles, layout, painted pixels and what hit testing answers.
/// Timings run only when ONERENDER_TIMING is set and are appended to timing-shapes.txt.
/// </summary>
[Collection("ContainedLayoutSwitch")]
public class InteractionCostTests
{
    private const int W = 600, H = 400;

    private static string Rows(int n, string cls = "r", string tag = "p")
    {
        var sb = new StringBuilder();
        for (int i = 0; i < n; i++)
        {
            sb.Append('<').Append(tag).Append(" class=").Append(cls).Append(" id=r").Append(i).Append('>').Append("Row ").Append(i).Append("</").Append(tag).Append('>');
        }

        return sb.ToString();
    }

    private static string Groups(int groups, int per)
    {
        var sb = new StringBuilder();
        for (int g = 0; g < groups; g++)
        {
            sb.Append("<div class=g id=g").Append(g).Append('>');
            for (int i = 0; i < per; i++)
            {
                sb.Append("<p class=r id=g").Append(g).Append('r').Append(i).Append(">Item ").Append(g).Append('.').Append(i).Append("</p>");
            }

            sb.Append("</div>");
        }

        return sb.ToString();
    }

    private static InteractivePage Create(string html, bool inPlace = true)
    {
        var p = InteractivePage.Create(html, new HtmlPageOptions(SharedFonts) { ViewportWidth = W, ViewportHeight = H, Scrollbars = ScrollbarMode.Classic });
        p.DisableInPlaceRestyle = !inPlace;
        return p;
    }

    private static byte[] Raster(RetainedDisplayList l) => DisplayListRasterizer.Render(l.Current, W, H, new RasterOptions()).ToPng();

    // The same fonts and image store at every step, as a host passes them, so the retained paint can patch.
    private static readonly IFontProvider SharedFonts = FontProviders.CreateDefault();
    private static readonly ImageStore SharedImages = new(_ => null);

    private static PaintOptions Options(InteractivePage p) => new(W, H) { Fonts = SharedFonts, Scroll = p.Page.Scroll, Images = SharedImages };

    private static string Diff(RetainedDisplayList a, RetainedDisplayList b)
    {
        DisplayList x = a.Current, y = b.Current;
        var sb = new StringBuilder($"items {x.Count} vs {y.Count}");
        int shown = 0;
        for (int i = 0, j = 0; i < x.Count && j < y.Count && shown < 6; i++, j++)
        {
            if (x[i].Kind != y[j].Kind || x[i].ContentHash != y[j].ContentHash || x[i].RootBounds != y[j].RootBounds)
            {
                sb.Append($"; [{i}] {x[i].Kind} {x[i].RootBounds} vs {y[j].Kind} {y[j].RootBounds}");
                shown++;
            }
        }

        return sb.ToString();
    }

    private static void SameLayout(InteractivePage p, string what)
    {
        HtmlPage hp = p.Page;
        var fresh = new FragmentTree(hp.Boxes);
        new BlockLayoutEngine().Layout(hp.Boxes, new LayoutInput(W, H, hp.Options.Fonts) { Scrollbars = hp.Options.EffectiveScrollbars }, fresh);
        Assert.True(null == fresh.FirstDifferenceByWalk(hp.Fragments), what + ": " + fresh.FirstDifferenceByWalk(hp.Fragments));
    }

    // An update in place gives a new box a fresh number, where a rebuild numbers in document order: nodes are compared by their place in the tree.
    private static bool SamePlace(StyledNode a, StyledNode b)
    {
        while (!a.IsNull && !b.IsNull)
        {
            if (a.Kind != b.Kind || a.SourceIndex != b.SourceIndex || Position(a) != Position(b))
            {
                return false;
            }

            a = a.Parent;
            b = b.Parent;
        }

        return a.IsNull && b.IsNull;
    }

    private static int Position(StyledNode n)
    {
        int k = 0;
        for (StyledNode c = n.Parent.IsNull ? n : n.Parent.FirstChild; !c.IsNull && c != n; c = c.NextSibling)
        {
            k++;
        }

        return k;
    }

    private static void SameHits(InteractivePage a, InteractivePage b, string what)
    {
        for (double y = 0; y < H; y += 11)
        {
            for (double x = 0; x < W; x += 37)
            {
                bool h1 = a.Hits.HitTest(x, y, out HitResult r1);
                bool h2 = b.Hits.HitTest(x, y, out HitResult r2);
                Assert.True(h1 == h2 && (!h1 || (SamePlace(r1.Element, r2.Element) && r1.TextOffset == r2.TextOffset && r1.LocalX == r2.LocalX && r1.LocalY == r2.LocalY)), $"{what}: hit at {x},{y}");
            }
        }
    }

    private static string Describe(InteractivePage p) => p.Page.Styled.Dump() + "\n--\n" + p.Page.Boxes.Dump();

    public static TheoryData<string, string, bool> HoverCases()
    {
        const string head = "<!DOCTYPE html><style>html,body{margin:0}body{font:14px/20px Liberation Sans}.r{margin:0}";
        var d = new TheoryData<string, string, bool>();
        d.Add("paint only", head + ".r:hover{background:#eee}</style><body>" + Rows(300), false);
        d.Add("color on text", head + ".r:hover{color:#c33}</style><body>" + Rows(300), false);
        d.Add("layout: padding", head + ".r:hover{padding-left:12px}</style><body>" + Rows(300), false);
        d.Add("layout: height", head + ".r:hover{height:30px}</style><body>" + Rows(300), false);
        d.Add("ancestor :hover", head + ".g:hover{background:#eef}.g:hover .r{color:#36c}</style><body>" + Groups(20, 15), false);
        d.Add("ancestor layout", head + ".g:hover{padding-left:20px}</style><body>" + Groups(20, 15), false);
        d.Add("next sibling", head + ".r:hover + .r{background:#fe8}</style><body>" + Rows(300), false);
        d.Add("later siblings", head + ".r:hover ~ .r{color:#a0a}</style><body>" + Rows(100), false);
        d.Add(":has() paint", head + ".g:has(.r:hover){background:#efe}</style><body>" + Groups(20, 15), false);
        d.Add(":has() layout", head + ".g:has(.r:hover){padding-left:16px}</style><body>" + Groups(20, 15), false);
        d.Add("display toggles", head + ".r:hover::after{content:' *'}</style><body>" + Rows(100), false);
        d.Add("transition", head + ".r{transition:background 100ms}.r:hover{background:#eee}</style><body>" + Rows(100), false);
        d.Add("paint only, quirks", "<style>html,body{margin:0}body{font:14px/20px Liberation Sans}.r{margin:0}.r:hover{background:#eee}</style><body>" + Rows(300), false);
        return d;
    }

    [Theory]
    [MemberData(nameof(HoverCases))]
    public void AHoverMoveLeavesThePageAsAFullPassMakesIt(string name, string html, bool _)
    {
        InteractivePage p = Create(html);
        // The reference sees the same moves, but builds the page again at every one and paints from nothing.
        InteractivePage fresh = Create(html, inPlace: false);
        var painter = new Painter();
        var list = new RetainedDisplayList();
        PaintOptions options = Options(p);
        p.Repaint(painter, list, in options);
        var rng = new Random(7);
        double t = 1000;
        var path = new List<(double, double)>();
        for (int i = 0; i < 40; i++)
        {
            path.Add((rng.Next(0, 560), rng.Next(0, H + 40)));
        }

        int step = 0;
        foreach ((double x, double y) in path)
        {
            step++;
            t += 300;
            foreach (InteractivePage page in new[] { p, fresh })
            {
                // The second move settles the hover under a layout the first one changed.
                page.HandlePointer(Ix.Move(x, y, t));
                page.HandlePointer(Ix.Move(x, y, t + 16));
                page.Advance(t + 200);
            }

            options = Options(p);
            p.Repaint(painter, list, in options);
            var fpainter = new Painter();
            var flist = new RetainedDisplayList();
            PaintOptions fo = Options(fresh);
            fresh.Repaint(fpainter, flist, in fo);

            string what = $"{name}, step {step} at {x},{y}";
            SameLayout(p, what);
            Assert.True(Ix.IdOf(p.HoveredElement) == Ix.IdOf(fresh.HoveredElement), what + ": hovered element");
            Assert.True(Describe(p) == Describe(fresh), what + ": styles or boxes");
            Assert.True(Raster(list).SequenceEqual(Raster(flist)), what + ": pixels; " + Diff(list, flist));
            SameHits(p, fresh, what);
        }

        // The restyles that change no layout are painted over the retained list, not from nothing.
        if (name is "paint only" or "color on text" or "next sibling" or "later siblings" or "ancestor :hover" or ":has() paint")
        {
            Assert.True(painter.PatchedPaints >= 8, $"{name}: only {painter.PatchedPaints} of {path.Count} moves were painted over the retained list");
        }
    }

    private static string TimingFile => Environment.GetEnvironmentVariable("ONERENDER_TIMING_OUT") ?? "timing-shapes.txt";

    private static bool Timing => Environment.GetEnvironmentVariable("ONERENDER_TIMING") is not null;

    [Theory]
    [InlineData(1000)]
    [InlineData(20000)]
    [InlineData(100000)]
    public void HoverCost(int rows)
    {
        if (!Timing)
        {
            return;
        }

        HitTester.CrossCheck = false;
        string html = "<!DOCTYPE html><style>.r{margin:0}.r:hover{background:#eee}</style><body style=\"margin:0;font:14px/20px sans-serif\"><input value=hello style=\"width:300px;height:24px;box-sizing:border-box\"><div>" + Rows(rows) + "</div></body>";
        var p = InteractivePage.Create(html, new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 960, ViewportHeight = 700, Scrollbars = ScrollbarMode.Classic });
        var painter = new Painter();
        var list = new RetainedDisplayList();
        PaintOptions options = new(960, 700) { Fonts = FontProviders.CreateDefault(), Scroll = p.Page.Scroll, Images = new ImageStore(_ => null) };
        p.Repaint(painter, list, in options);
        double t = 1000, pointer = 0, all = 0;
        int n = 0;
        for (int i = 0; i < 40; i++)
        {
            double y = 30 + (i % 20) * 20 + 5;
            long s = Stopwatch.GetTimestamp();
            p.HandlePointer(Ix.Move(100 + i, y, t += 16));
            double e = Stopwatch.GetElapsedTime(s).TotalMilliseconds;
            p.Advance(t += 16);
            p.Repaint(painter, list, in options);
            double a = Stopwatch.GetElapsedTime(s).TotalMilliseconds;
            if (i >= 10)
            {
                pointer += e;
                all += a;
                n++;
            }
        }

        File.AppendAllText(TimingFile, $"hover rows={rows}: HandlePointer {pointer / n:F3} ms, with Advance+Repaint {all / n:F3} ms\n");
    }

    private sealed class Words : ISpellingHost
    {
        public InteractivePage? Page;

        public bool RequestCheck(SpellCheckRequest request)
        {
            var bad = new List<SpellRange>();
            foreach (SpellWord w in request.Words)
            {
                if (w.Length > 3)
                {
                    bad.Add(new SpellRange(w.Start, w.Length));
                }
            }

            Page!.CompleteSpellCheck(request, bad);
            return true;
        }
    }

    private static string FieldPage(string doctype, string field, int rows) =>
        doctype + "<style>html,body{margin:0}body{font:16px Liberation Sans}</style><body>" + field + string.Concat(Enumerable.Range(0, rows).Select(i => "<div style='height:20px'>Row " + i + "</div>")) + "</body>";

    private static InteractivePage CreateField(string html, bool spelling)
    {
        InteractivePage p = Create(html);
        if (spelling)
        {
            p.SpellingHost = new Words { Page = p };
        }

        return p;
    }

    private static void Type(InteractivePage p, ref double t, string text) => p.InsertText(text, t += 16);

    private static void Key(InteractivePage p, ref double t, string key) => p.HandleKey(new KeyInput { Key = key, Code = key, Down = true, Time = t += 16 });

    [Theory]
    [InlineData("<!DOCTYPE html>", "<textarea id=f spellcheck=true style='width:200px;height:60px;display:block'>wrongg wordz here and teh rest</textarea>", true)]
    [InlineData("<!DOCTYPE html>", "<input id=f spellcheck=true value='wrongg wordz' style='width:120px;display:block'>", true)]
    [InlineData("", "<textarea id=f style='width:200px;height:60px;display:block'>some words here</textarea>", false)]
    [InlineData("<!DOCTYPE html>", "<textarea id=f style='width:200px;height:60px;display:block'>some words here</textarea>", false)]
    [InlineData("", "<input id=f value='hello' style='width:120px;height:24px;display:block'>", false)]
    [InlineData("", "<input id=f value='hello' style='width:120px;display:block'>", false)]
    [InlineData("", "<div id=f contenteditable style='width:200px;height:50px;overflow:auto'>abc</div>", false)]
    [InlineData("", "<div style='height:70%;border:1px solid red'><textarea id=f style='width:200px;height:60px;display:block'>abc</textarea><div style='height:50%'>half</div></div>", false)]
    [InlineData("", "<div style='height:300px'><div style='height:50%;overflow:hidden;width:250px'><textarea id=f style='width:200px;height:60px;display:block'>abc</textarea><div style='height:50%'>half</div></div></div>", false)]
    [InlineData("", "<table><tr><td><textarea id=f style='width:200px;height:60px'>abc</textarea></td></tr></table>", false)]
    [InlineData("<!DOCTYPE html PUBLIC \"-//W3C//DTD HTML 4.01 Transitional//EN\">", "<input id=f value='hello' style='width:120px;display:block'>", false)]
    public void TypingLeavesThePageAsAFullPassMakesIt(string doctype, string field, bool spelling)
    {
        string html = FieldPage(doctype, field, 120);
        InteractivePage p = CreateField(html, spelling);
        var painter = new Painter();
        var list = new RetainedDisplayList();
        PaintOptions options = Options(p);
        p.Repaint(painter, list, in options);
        Node f = Ix.Id(p, "f");
        p.Focus(f);
        p.SetSelection(f, 0, 0);
        double t = 1000;
        int step = 0;
        var script = new List<Action>();
        for (int round = 0; round < 3; round++)
        {
            script.Add(() => Type(p, ref t, "hello wrongg"));
            script.Add(() => Type(p, ref t, " world and some more words"));
            script.Add(() => Key(p, ref t, "Enter"));
            script.Add(() => Type(p, ref t, "teh quick brown"));
            for (int i = 0; i < 20; i++)
            {
                script.Add(() => Key(p, ref t, "Backspace"));
            }
        }

        int layoutsBefore = p.Page.Updater!.ContainedLayouts + p.Page.Updater.ShiftedLayouts;
        foreach (Action act in script)
        {
            step++;
            act();
            p.Advance(t += 16);
            options = Options(p);
            string what = $"step {step} ({(doctype.Length == 0 ? "quirks" : "standards")}, {field[..Math.Min(40, field.Length)]})";
            try
            {
                p.Repaint(painter, list, in options);
            }
            catch (Exception e)
            {
                throw new InvalidOperationException(what + ": " + e.Message + "; unit repaints " + painter.UnitRepaints + ", patched " + painter.PatchedPaints + ", last unit decline " + painter.LastUnitDecline + ", contained refusal " + p.Page.Updater!.ContainedRefusal, e);
            }

            SameLayout(p, what);

            // The same state painted from nothing.
            var fpainter = new Painter();
            var flist = new RetainedDisplayList();
            options = Options(p);
            fpainter.Paint(p.Page.Fragments, flist.Current, new PaintOptions(W, H) { Fonts = options.Fonts, Scroll = options.Scroll, Images = options.Images, Form = p.Page.Form, Editing = p.Page.Form.ActiveView, HostEditing = p.Page.Form.HostView, Spelling = p.Page.Form.Spelling, SmallResizeHandle = false });
            Assert.True(Raster(list).SequenceEqual(Raster(flist)), what + ": pixels");
        }

        if (doctype.Length == 0 && field.Contains("<input", StringComparison.Ordinal) && field.Contains("height:24px", StringComparison.Ordinal))
        {
            Assert.True(p.Page.Updater.ContainedLayouts + p.Page.Updater.ShiftedLayouts - layoutsBefore >= script.Count / 2, "typing in quirks mode was laid out with the whole page: " + p.Page.Updater.ContainedRefusal);
        }
    }

    [Theory]
    [InlineData("quirks", 1000)]
    [InlineData("quirks", 20000)]
    [InlineData("quirks", 100000)]
    [InlineData("standards", 20000)]
    [InlineData("spell", 1000)]
    [InlineData("spell", 20000)]
    [InlineData("spell", 100000)]
    [InlineData("spell-input", 100000)]
    [InlineData("spell-words", 100000)]
    [InlineData("nospell", 100000)]
    public void TypingCost(string kind, int rows)
    {
        if (!Timing)
        {
            return;
        }

        HitTester.CrossCheck = false;
        string field = kind.StartsWith("spell-input", StringComparison.Ordinal)
            ? "<input id=f spellcheck=true value='wrongg wordz here' style='width:300px;height:24px;display:block;box-sizing:border-box'>"
            : "<textarea id=f spellcheck=true style='width:200px;height:60px;display:block'>wrongg wordz here and teh rest</textarea>";
        string html = FieldPage(kind == "quirks" ? "" : "<!DOCTYPE html>", field, rows);
        InteractivePage p = CreateField(html, kind.StartsWith("spell", StringComparison.Ordinal));
        var painter = new Painter();
        var list = new RetainedDisplayList();
        PaintOptions options = Options(p);
        p.Repaint(painter, list, in options);
        Node f = Ix.Id(p, "f");
        p.Focus(f);
        p.SetSelection(f, 0, 0);
        double t = 1000;
        var edits = new List<double>();
        var alls = new List<double>();
        string[] chars = kind == "spell-words" ? ["a", "b", "c", " ", "word", " "] : ["q"];
        for (int i = 0; i < 40; i++)
        {
            long s = Stopwatch.GetTimestamp();
            Type(p, ref t, chars[i % chars.Length]);
            double e = Stopwatch.GetElapsedTime(s).TotalMilliseconds;
            p.Advance(t += 16);
            p.Repaint(painter, list, in options);
            double a = Stopwatch.GetElapsedTime(s).TotalMilliseconds;
            if (i >= 10)
            {
                edits.Add(e);
                alls.Add(a);
            }
        }

        edits.Sort();
        alls.Sort();
        File.AppendAllText(TimingFile, $"typing {kind} rows={rows}: edit median {edits[edits.Count / 2]:F3} ms, with Advance+Repaint median {alls[alls.Count / 2]:F3} ms (mean {alls.Average():F3}, max {alls[^1]:F3}); patched {painter.PatchedPaints} unit {painter.UnitRepaints}\n");
    }
}
