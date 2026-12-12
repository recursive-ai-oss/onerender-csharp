using System.IO;
using System.Text;
using OneRender.Image;
using OneRender.Interaction;
using OneRender.Painting;
using OneRender.TestSupport;
using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Mutation;
using Xunit;

namespace OneRender.Tests;

/// <summary>
/// The page's selected text and images are drawn as a browser draws them (CSS Pseudo-Elements 4 section 3, <c>::selection</c>): the highlight fill, the
/// color of the selected glyphs, the defaults when no rule applies, inheritance from ancestors, <c>user-select: none</c>, images and the width of a
/// selected line break. Each page in <c>testdata/selection</c> names its selection in <c>data-sel</c> and was captured from Chrome at device pixel ratios 1
/// and 2 with <c>tools/browserprobe/chrome-shot.py</c>.
/// </summary>
public class PageSelectionTests
{
    private static string Dir => Path.Combine(AppContext.BaseDirectory, "testdata", "selection");

    private static (MutableDocument Doc, InteractivePage Page, ImageStore Images) Open(string html, int width, int height, double dpr)
    {
        var store = new ImageStore(Resource);
        MutableDocument md = MutableDocument.Parse(html);
        InteractivePage p = InteractivePage.Create(md, new HtmlPageOptions(FontProviders.CreateDefault())
        {
            ViewportWidth = width,
            ViewportHeight = height,
            DevicePixelRatio = dpr,
            Scrollbars = OneRender.Layout.ScrollbarMode.Hidden,
            Images = store,
        });
        return (md, p, store);
    }

    // The pages carry their pictures as data: addresses.
    private static byte[]? Resource(string address)
    {
        const string prefix = "data:image/svg+xml,";
        return address.StartsWith(prefix, StringComparison.Ordinal) ? Encoding.UTF8.GetBytes(Uri.UnescapeDataString(address[prefix.Length..])) : null;
    }

    private static MutableNode Find(MutableDocument md, string id)
    {
        var stack = new Stack<MutableNode>();
        stack.Push(md.Root);
        while (stack.Count > 0)
        {
            MutableNode n = stack.Pop();
            if (n.Kind == NodeKind.Element && n.GetAttribute("id") == id)
            {
                return n;
            }

            for (MutableNode c = n.LastChild; !c.IsNull; c = c.PreviousSibling)
            {
                stack.Push(c);
            }
        }

        throw new InvalidOperationException("no element " + id);
    }

    // "startId[:t],offset,endId[:t],offset": a point in the element, or in its first text child with :t.
    private static void Select(MutableDocument md, InteractivePage p, string spec)
    {
        string[] a = spec.Split(',');
        MutableNode Point(string s) => s.EndsWith(":t", StringComparison.Ordinal) ? Find(md, s[..^2]).FirstChild : Find(md, s);
        Assert.True(p.SetBaseAndExtent(Point(a[0]), int.Parse(a[1], System.Globalization.CultureInfo.InvariantCulture), Point(a[2]), int.Parse(a[3], System.Globalization.CultureInfo.InvariantCulture)));
    }

    private static string SelSpec(string html)
    {
        const string key = "data-sel=\"";
        int i = html.IndexOf(key, StringComparison.Ordinal) + key.Length;
        return html[i..html.IndexOf('"', i)];
    }

    private static RgbaImage Draw(InteractivePage p, ImageStore images, int width, int height, double dpr)
    {
        var painter = new Painter();
        var retained = new RetainedDisplayList();
        var options = new PaintOptions(width, height) { Fonts = FontProviders.CreateDefault(), Scroll = p.Page.Scroll, Images = images, DevicePixelRatio = dpr };
        p.Repaint(painter, retained, options);
        return DisplayListRasterizer.Render(retained.Current, (int)(width * dpr), (int)(height * dpr), new RasterOptions { Background = PaintColor.White, DevicePixelRatio = (float)dpr, Images = images });
    }

    // Chrome's and our glyph edges anti-alias a little differently, so text is compared by what it is drawn in and the highlight by where it is: on each
    // pixel row, the first and the last pixel of a fill color (to within 2 per channel) must agree to a device pixel, and the glyph color must cover
    // about as much as in Chrome.
    private static bool Near(byte r, byte g, byte b, (int R, int G, int B) c) => Math.Abs(r - c.R) <= 2 && Math.Abs(g - c.G) <= 2 && Math.Abs(b - c.B) <= 2;

    private static (int Chrome, int Ours, int Rows, int Of) Compare(RgbaImage ours, string chromeFile, (int R, int G, int B) color, bool extents)
    {
        OneImage.Image chrome = OneImage.Image.Load(Path.Combine(Dir, "chrome", chromeFile));
        OneImage.Rgba32[] want = chrome.ToArray<OneImage.Rgba32>();
        Assert.Equal(want.Length * 4, ours.Pixels.Length);
        int w = chrome.Width, h = chrome.Height, a = 0, b = 0, rows = 0, of = 0;
        for (int y = 0; y < h; y++)
        {
            int cl = int.MaxValue, cr = -1, ol = int.MaxValue, or = -1;
            for (int x = 0; x < w; x++)
            {
                int i = (y * w) + x;
                if (Near(want[i].R, want[i].G, want[i].B, color))
                {
                    a++;
                    cl = Math.Min(cl, x);
                    cr = x;
                }

                if (Near(ours.Pixels[i * 4], ours.Pixels[(i * 4) + 1], ours.Pixels[(i * 4) + 2], color))
                {
                    b++;
                    ol = Math.Min(ol, x);
                    or = x;
                }
            }

            of += cr >= 0 ? 1 : 0;
            if (extents && ((cr < 0) != (or < 0) || (cr >= 0 && (Math.Abs(cl - ol) > 1 || Math.Abs(cr - or) > 1))))
            {
                rows++;
            }
        }

        return (a, b, rows, of);
    }

    // The fill colors and the glyph color (null for the text's own) of each page, as Chrome draws them.
    public static TheoryData<string, int, string?, string?> Cases()
    {
        var d = new TheoryData<string, int, string?, string?>();
        foreach (int dpr in new[] { 1, 2 })
        {
            d.Add("default", dpr, "51,103,209", "255,255,255");
            d.Add("bg-only", dpr, "253,230,138", "34,34,34");
            d.Add("color-only", dpr, null, "185,28,28");
            d.Add("both", dpr, "30,58,138", "255,255,255");
            d.Add("translucent", dpr, "243,179,179", "127,29,29");
            d.Add("inherited", dpr, "187,247,208", "20,83,45");
            d.Add("nested-own", dpr, "253,230,138", "34,34,34");
            d.Add("nested-own", dpr, "252,165,165", "127,29,29");
            d.Add("lines", dpr, "199,210,254", "30,27,75");
            d.Add("user-select-none", dpr, "253,230,138", "34,34,34");
            d.Add("replaced", dpr, "253,230,138", "127,29,29");
        }

        return d;
    }

    private static (int, int, int) Rgb(string s)
    {
        string[] p = s.Split(',');
        return (int.Parse(p[0], System.Globalization.CultureInfo.InvariantCulture), int.Parse(p[1], System.Globalization.CultureInfo.InvariantCulture), int.Parse(p[2], System.Globalization.CultureInfo.InvariantCulture));
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void ThePageSelectionLooksLikeChromes(string name, int dpr, string? fill, string? glyph)
    {
        string html = File.ReadAllText(Path.Combine(Dir, name + ".html"));
        (MutableDocument md, InteractivePage p, ImageStore images) = Open(html, 320, 200, dpr);
        Select(md, p, SelSpec(html));
        RgbaImage ours = Draw(p, images, 320, 200, dpr);
        string outDir = Environment.GetEnvironmentVariable("ONERENDER_TEST_OUT") ?? "";
        if (outDir.Length > 0)
        {
            Directory.CreateDirectory(outDir);
            File.WriteAllBytes(Path.Combine(outDir, name + "-dpr" + dpr + ".png"), ours.ToPng());
        }

        string file = name + "-dpr" + dpr + ".png";
        if (fill is not null)
        {
            (int chrome, int mine, int rows, int of) = Compare(ours, file, Rgb(fill), true);
            // A glyph that touches the edge of the highlight can move its first or last fill pixel; the edges themselves are the same.
            Assert.True(rows <= (of / 10) + 4, $"{name} at {dpr}x: the fill {fill} covers {mine} pixels here and {chrome} in Chrome, and {rows} of {of} pixel rows start or end elsewhere");
        }
        if (glyph is not null)
        {
            (int gc, int gm, _, _) = Compare(ours, file, Rgb(glyph), false);
            Assert.True(Math.Abs(gc - gm) <= Math.Max(40, gc / 4), $"{name} at {dpr}x: glyphs in {glyph} cover {gm} pixels here and {gc} in Chrome");
        }
    }

    // ---- what a selection leaves alone

    private static string Page(string css, string body) =>
        "<!DOCTYPE html><html><head><style>html,body{margin:0}body{font:16px/24px Liberation Sans;color:#222}p{margin:0}" + css + "</style></head><body>" + body + "</body></html>";

    private static (int R, int G, int B) Pixel(RgbaImage img, int x, int y)
    {
        int o = ((y * img.Width) + x) * 4;
        return (img.Pixels[o], img.Pixels[o + 1], img.Pixels[o + 2]);
    }

    [Fact]
    public void WithoutASelectionNothingIsHighlighted()
    {
        (MutableDocument _, InteractivePage p, ImageStore images) = Open(Page("", "<p id=a>Hello there world</p>"), 200, 40, 1);
        RgbaImage img = Draw(p, images, 200, 40, 1);
        Assert.Equal((255, 255, 255), Pixel(img, 190, 10));
    }

    [Fact]
    public void ARuleThatSetsOnlyTheColorLeavesNoFill()
    {
        // As in Chrome: once a rule applies, the browser's blue does not.
        (MutableDocument md, InteractivePage p, ImageStore images) = Open(Page("::selection{color:#b91c1c}", "<p id=a>Hello there world</p>"), 200, 40, 1);
        Select(md, p, "a:t,0,a:t,5");
        RgbaImage img = Draw(p, images, 200, 40, 1);
        Assert.Equal((255, 255, 255), Pixel(img, 2, 2));
    }

    [Fact]
    public void ASelectionInAPageThatFollowsNoMutableDocumentIsDrawnToo()
    {
        var store = new ImageStore(Resource);
        InteractivePage p = InteractivePage.Create(Page("::selection{background:#fde68a}", "<p id=a>Hello there world</p>"), new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 200, ViewportHeight = 40, Scrollbars = OneRender.Layout.ScrollbarMode.Hidden, Images = store });
        RecursiveAI.OneHtml.Node text = p.Page.Document.GetElementById("a").FirstChild;
        Assert.True(p.SetBaseAndExtent(text, 0, text, 5));
        RgbaImage img = Draw(p, store, 200, 40, 1);
        Assert.Equal((253, 230, 138), Pixel(img, 2, 2));
    }

    [Fact]
    public void CollapsingTheSelectionTakesTheHighlightAway()
    {
        (MutableDocument md, InteractivePage p, ImageStore images) = Open(Page("::selection{background:#fde68a}", "<p id=a>Hello there world</p>"), 200, 40, 1);
        var painter = new Painter();
        var retained = new RetainedDisplayList();
        var options = new PaintOptions(200, 40) { Fonts = FontProviders.CreateDefault(), Scroll = p.Page.Scroll, Images = images };
        Select(md, p, "a:t,0,a:t,5");
        p.Repaint(painter, retained, options);
        Assert.Equal((253, 230, 138), Pixel(DisplayListRasterizer.Render(retained.Current, 200, 40, new RasterOptions { Images = images }), 2, 2));
        Assert.True(p.CollapseSelection(Find(md, "a").FirstChild, 3));
        p.Repaint(painter, retained, options);
        Assert.Equal((255, 255, 255), Pixel(DisplayListRasterizer.Render(retained.Current, 200, 40, new RasterOptions { Images = images }), 2, 2));
    }

    [Fact]
    public void AHostThatDrawsItsOwnSelectionTurnsThePageOnesOff()
    {
        (MutableDocument md, InteractivePage p, ImageStore images) = Open(Page("::selection{background:#fde68a}", "<p id=a>Hello there world</p>"), 200, 40, 1);
        var painter = new Painter();
        var retained = new RetainedDisplayList();
        var options = new PaintOptions(200, 40) { Fonts = FontProviders.CreateDefault(), Scroll = p.Page.Scroll, Images = images };
        Select(md, p, "a:t,0,a:t,5");
        p.HighlightSelection = false;
        p.Repaint(painter, retained, options);
        Assert.Equal((255, 255, 255), Pixel(DisplayListRasterizer.Render(retained.Current, 200, 40, new RasterOptions { Images = images }), 2, 2));
        p.HighlightSelection = true;
        p.Repaint(painter, retained, options);
        Assert.Equal((253, 230, 138), Pixel(DisplayListRasterizer.Render(retained.Current, 200, 40, new RasterOptions { Images = images }), 2, 2));
    }

    // ---- the selection changes cheaply and ends up as a fresh paint would draw it

    private const string Long = "::selection{background:#c7d2fe;color:#1e1b4b}.k::selection{background:#fde68a;color:#7f1d1d}";

    private static string LongBody()
    {
        var sb = new StringBuilder();
        for (int i = 0; i < 60; i++)
        {
            sb.Append("<p id=p").Append(i).Append(">Paragraph ").Append(i).Append(" with <b>some words</b> and <i class=k>a few more</i> in a line that wraps over a narrow column of text.</p>");
        }

        return sb.ToString();
    }

    [Fact]
    public void ChangingTheSelectionRepaintsLikeAFreshPaint()
    {
        (MutableDocument md, InteractivePage p, ImageStore images) = Open(Page(Long + "body{width:260px}", LongBody()), 300, 400, 1);
        var painter = new Painter();
        var retained = new RetainedDisplayList();
        var options = new PaintOptions(300, 400) { Fonts = FontProviders.CreateDefault(), Scroll = p.Page.Scroll, Images = images };
        p.Repaint(painter, retained, options);
        int patchedAtStart = painter.PatchedPaints;
        MutableNode P(int i) => Find(md, "p" + i).FirstChild;
        (MutableNode A, int AO, MutableNode F, int FO)[] steps =
        [
            (P(1), 2, P(1), 6),
            (P(1), 2, P(2), 6),
            (P(1), 2, P(2), 9),
            (P(1), 2, P(2), 4),
            (P(1), 5, P(2), 4),
            (P(0), 5, P(3), 4),
            (P(3), 4, P(0), 5),
            (P(3), 4, P(3), 4),
            (P(4), 0, P(6), 12),
            (P(5), 3, P(5), 9),
        ];
        int step = 0;
        string declines = "";
        foreach ((MutableNode a, int ao, MutableNode f, int fo) in steps)
        {
            step++;
            Assert.True(a.Equals(f) && ao == fo ? p.CollapseSelection(a, ao) : p.SetBaseAndExtent(a, ao, f, fo));
            int before = painter.PatchedPaints;
            p.Repaint(painter, retained, options);
            declines += $" {step}:{(painter.PatchedPaints > before ? "patched" : "full/" + painter.LastPatchDecline)}";
            var full = new DisplayList();
            PaintOptions framed = options with { Form = p.Page.Form, Editing = p.Page.Form.ActiveView, HostEditing = p.Page.Form.HostView, Frames = p.Page.NestedFrames };
            new Painter().Paint(p.Page.Fragments, full, framed);
            DisplayList mine = retained.Current;
            Assert.True(full.Count == mine.Count, "step " + step + ": " + mine.Count + " items, a fresh paint has " + full.Count);
            for (int k = 0; k < full.Count; k++)
            {
                Assert.True(full[k].Id == mine[k].Id && full[k].ContentHash == mine[k].ContentHash && full[k].RootBounds == mine[k].RootBounds, "step " + step + " item " + k);
            }
        }

        Assert.True(painter.PatchedPaints - patchedAtStart >= 7, "patched " + (painter.PatchedPaints - patchedAtStart) + " of " + steps.Length + " changes:" + declines);
    }
}
