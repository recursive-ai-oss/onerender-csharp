using System.Text;
using OneRender.Interaction;
using OneRender.Image;
using OneRender.Painting;
using OneRender.TestSupport;
using OneRender.Text;
using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Mutation;
using Xunit;

namespace OneRender.Tests;

// Text waiting for a web font in its block period is laid out in the fallback and not painted (CSS Fonts 4 section 4.9).
public class FontBlockPeriodTests
{
    private static readonly byte[] Face = Tests.Text.TestFonts.Data("variable/schibsted-grotesk/schibsted-grotesk-latin-arrows-wght.woff2");

    private const string Head = "<!DOCTYPE html><html><head><style>body{margin:0;font:14px Liberation Sans}" +
        "@font-face{font-family:x;src:url(x.woff2)}@font-face{font-family:s;src:url(s.woff2);font-display:swap}" +
        "@font-face{font-family:r;src:url(r.woff2);unicode-range:U+0041-005A}" +
        ".x{font-family:x}.r{font-family:r}.u{text-decoration:underline;background:#ccc}" +
        ".q::before{content:'qu ';font-family:x}li.f::marker{font-family:x}</style></head><body>";

    private sealed class Host
    {
        public bool Here;
        public bool Blocking = true;
        public bool Holds = true;
        public bool Failed;
        public readonly HashSet<FontDisplay> Asked = [];

        public HtmlPageOptions Options() => new(FontProviders.CreateDefault())
        {
            ViewportWidth = 500,
            ViewportHeight = 700,
            BaseUrl = "https://example.test/",
            StylesheetBytes = _ => Here ? Face : null,
            FontPending = _ => !Here && !Failed,
            FontBlocking = !Holds ? null : (_, display) =>
            {
                Asked.Add(display);
                return Blocking;
            },
        };
    }

    private static (MutableDocument, InteractivePage) Make(Host host, string body)
    {
        MutableDocument md = MutableDocument.Parse(Head + body + "</body></html>");
        return (md, InteractivePage.Create(md, host.Options()));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TheLogOfLayoutChangesNamesTextWhenItIsPaintedAtLast(bool arrives)
    {
        var host = new Host();
        (MutableDocument md, InteractivePage page) = Make(host, "<p id=a class=x>held</p><p id=b class=q>plain</p>");
        InteractivePage.LayoutChangeLog log = page.TrackLayoutChanges();
        List<MutableNode> moved = [], painted = [];
        MutableNode held = md.GetElementById("a").FirstChild;

        host.Here = arrives;
        host.Blocking = false;
        if (arrives)
        {
            page.FontArrived();
        }
        else
        {
            page.FontBlockEnded();
        }

        Assert.True(log.Read(moved, painted));
        Assert.Contains(held, painted);
        Assert.Contains(md.GetElementById("b"), painted);
        page.Dispose();
    }

    private sealed class Shown(InteractivePage page)
    {
        private readonly Painter _painter = new();
        private readonly PaintOptions _paint = new(500, 700) { Fonts = page.Page.Options.Fonts, Scroll = page.Page.Scroll };

        public readonly RetainedDisplayList List = new();

        // The text of the glyph runs of the kept list, after bringing it up to date.
        public string Text()
        {
            page.Repaint(_painter, List, in _paint);
            return TextOf(List.Current);
        }

        // The kept list must have the items of a fresh page's list, whose host answers as this one does now.
        public void SameAsFresh(MutableDocument md, Host host, string where)
        {
            page.Repaint(_painter, List, in _paint);
            using InteractivePage fresh = InteractivePage.Create(MutableDocument.Create(md.Snapshot().Document), host.Options());
            var expected = new DisplayList();
            fresh.Page.Paint(expected);
            Assert.True(TextOf(List.Current) == TextOf(expected), $"{where}: '{TextOf(List.Current)}' vs '{TextOf(expected)}'");
            Assert.True(List.Current.Count == expected.Count, $"{where}: kept list length {List.Current.Count} vs {expected.Count}");
            for (int k = 0; k < expected.Count; k++)
            {
                Assert.True(List.Current[k].Kind == expected[k].Kind && List.Current[k].ContentHash == expected[k].ContentHash && List.Current[k].RootBounds == expected[k].RootBounds,
                    $"{where}: kept item {k} {List.Current[k].Kind} {List.Current[k].RootBounds} vs {expected[k].Kind} {expected[k].RootBounds}");
            }
        }
    }

    private static string TextOf(DisplayList list)
    {
        var text = new StringBuilder();
        for (int k = 0; k < list.Count; k++)
        {
            if (list[k].Kind == ItemKind.GlyphRun)
            {
                text.Append(list[k].GlyphRun.Text).Append('|');
            }
        }

        return text.ToString();
    }

    private static int Count(DisplayList list, ItemKind kind)
    {
        int n = 0;
        for (int k = 0; k < list.Count; k++)
        {
            n += list[k].Kind == kind ? 1 : 0;
        }

        return n;
    }

    [Fact]
    public void WaitingTextIsNotPaintedUntilThePeriodEnds()
    {
        var host = new Host();
        (MutableDocument md, InteractivePage p) = Make(host, "<div id=a class='x u' style='display:inline-block;text-shadow:2px 2px red'>waiting words</div><div>ready</div>");
        var shown = new Shown(p);
        Assert.Equal("ready|", shown.Text());
        int decorations = shown.List.Current.Count - Count(shown.List.Current, ItemKind.GlyphRun);
        Assert.True(decorations >= 2, "background and underline are painted");
        double width = p.GetBoundingClientRect(md.GetElementById("a")).Width;
        HtmlPage page = p.Page;
        Assert.Equal(InputOutcome.None, p.FontBlockEnded());

        host.Blocking = false;
        shown.List.Damage.Clear();
        Assert.True((p.FontBlockEnded() & InputOutcome.Relaid) != 0);
        Assert.Same(page, p.Page);
        Assert.Contains("waiting words|", shown.Text(), StringComparison.Ordinal);
        Assert.False(shown.List.Damage.IsEmpty);
        Assert.True(shown.List.Damage.Bounds.Bottom < 30, "only the text that waited is damaged");
        Assert.Equal(width, p.GetBoundingClientRect(md.GetElementById("a")).Width);
        shown.SameAsFresh(md, host, "ended");
        Assert.Equal(InputOutcome.None, p.FontBlockEnded());

        host.Here = true;
        Assert.True((p.FontArrived() & InputOutcome.Relaid) != 0);
        shown.SameAsFresh(md, host, "arrived");
        Assert.NotEqual(width, p.GetBoundingClientRect(md.GetElementById("a")).Width);
    }

    [Fact]
    public void EveryKindOfTextThatWaitsIsLeftOut()
    {
        var host = new Host();
        (MutableDocument md, InteractivePage p) = Make(host,
            "<p class='q x'>quoted</p><ol class=x><li class=f>one</li></ol><input class=x value=typed><input class=x placeholder=holder>" +
            "<button class=x>press</button><select class=x><option>choice</option></select><div class=x style='text-emphasis:dot'>marks</div>" +
            "<div style='width:60px;overflow:hidden;white-space:nowrap;text-overflow:ellipsis' class=x>a long line that is cut off</div>" +
            "<div id=h></div><script></script>");
        MutableNode shadow = md.GetElementById("h");
        shadow.AttachShadow(new ShadowRootInit(ShadowRootMode.Open)).SetInnerHtml("<span style='font-family:x'>shadowed</span>");
        var shown = new Shown(p);
        Assert.Equal("", shown.Text());
        host.Blocking = false;
        p.FontBlockEnded();
        string all = shown.Text();
        foreach (string word in new[] { "quoted", "one", "typed", "holder", "press", "choice", "marks", "shadowed" })
        {
            Assert.Contains(word, all, StringComparison.Ordinal);
        }

        shown.SameAsFresh(md, host, "ended");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AFontThatFailsWhileItsTextIsHiddenShowsItAtOnce(bool visualVersionRead)
    {
        var host = new Host();
        (MutableDocument md, InteractivePage p) = Make(host, "<div class=x>words</div><div class=r>ABC def</div><svg width=100 height=30><text y=20 font-family=x>svg</text></svg>");
        var shown = new Shown(p);
        Assert.Equal(" def|", shown.Text());
        long version = visualVersionRead ? p.VisualVersion : 0;

        // The period is still running: the host never says it ended.
        host.Failed = true;
        Assert.True((p.FontArrived() & InputOutcome.Relaid) != 0);
        if (visualVersionRead)
        {
            Assert.NotEqual(version, p.VisualVersion);
        }

        Assert.Contains("words|", shown.Text(), StringComparison.Ordinal);
        Assert.Contains("ABC def|", shown.Text(), StringComparison.Ordinal);
        shown.SameAsFresh(md, host, "failed");
        Assert.Equal(InputOutcome.None, p.FontBlockEnded());
    }

    [Fact]
    public void APeriodThatHasEndedShowsItsTextWhenAnotherFontArrivalIsTold()
    {
        var host = new Host();
        (MutableDocument md, InteractivePage p) = Make(host, "<div class=x>words</div>");
        var shown = new Shown(p);
        Assert.Equal("", shown.Text());
        long version = p.VisualVersion;
        host.Blocking = false;
        p.FontArrived();
        Assert.NotEqual(version, p.VisualVersion);
        Assert.Equal("words|", shown.Text());
        shown.SameAsFresh(md, host, "still waiting");
    }

    [Fact]
    public void AnEndedPeriodInAFrameChangesTheVisualVersion()
    {
        var host = new Host();
        (_, InteractivePage p) = Make(host, "<iframe srcdoc=\"<style>@font-face{font-family:x;src:url(x.woff2)}</style><p style='font-family:x'>framed</p>\"></iframe>");
        var shown = new Shown(p);
        Assert.DoesNotContain("framed", shown.Text(), StringComparison.Ordinal);
        long version = p.VisualVersion;
        host.Blocking = false;
        Assert.True((p.FontBlockEnded() & InputOutcome.Relaid) != 0);
        Assert.NotEqual(version, p.VisualVersion);
        Assert.Contains("framed", shown.Text(), StringComparison.Ordinal);
    }

    // A face that waits for its file must cost what a failed one does: text is matched once, not again and again.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TextBesideAWaitingFaceIsMatchedNoMoreOftenThanBesideAFailedOne(bool holds)
    {
        const string Paragraphs = "<p class=x>one two</p><p class=x>three four</p><p class=r>Five six</p><p class=x style='font-size:20px'>seven</p>";
        long Matched(Host host)
        {
            HtmlPageOptions options = host.Options();
            using InteractivePage page = InteractivePage.Create(Head + Paragraphs, options);
            return ((TextFontProvider)options.Fonts).Shaper.Segmentations;
        }

        long failed = Matched(new Host { Failed = true });
        long waiting = Matched(new Host { Holds = holds });
        Assert.InRange(waiting, 1, failed);
    }

    [Theory]
    [InlineData("x", "")]
    [InlineData("s", "Word word|")]
    [InlineData("Liberation Sans, x", "Word word|")]
    [InlineData("s, x", "")]
    public void OnlyABlockPeriodHides(string families, string painted)
    {
        var host = new Host();
        (_, InteractivePage p) = Make(host, $"<div style=\"font-family:{families}\">Word word</div>");
        Assert.Equal(painted, new Shown(p).Text());
        Assert.DoesNotContain(FontDisplay.Swap, host.Asked);
    }

    [Fact]
    public void OnlyCharactersTheWaitingFaceWouldDrawAreHidden()
    {
        var host = new Host();
        (MutableDocument md, InteractivePage p) = Make(host, "<div class=r>ABC def GH</div>");
        var shown = new Shown(p);
        Assert.Equal(" def |", shown.Text());
        host.Blocking = false;
        p.FontBlockEnded();
        Assert.Equal("ABC| def |GH|", shown.Text());
        shown.SameAsFresh(md, host, "ended");
    }

    [Fact]
    public void APageThatIsNotToldWhenAPeriodEndsPaintsEverything()
    {
        var host = new Host();
        HtmlPage document = HtmlPage.Create(Head + "<div class=x>words</div>", host.Options());
        var list = new DisplayList();
        document.Paint(list);
        Assert.Equal("words|", TextOf(list));
        Assert.Empty(host.Asked);
    }

    [Fact]
    public void SvgTextInAWaitingFamilyIsHidden()
    {
        var host = new Host();
        (_, InteractivePage p) = Make(host, "<div class=x>words</div><svg width=100 height=30><text x=0 y=20 font-family=x>svg</text></svg>");
        var shown = new Shown(p);
        string Markup()
        {
            shown.Text();
            for (int k = 0; k < shown.List.Current.Count; k++)
            {
                if (shown.List.Current[k].Kind == ItemKind.SvgImage)
                {
                    return shown.List.Current[k].SvgMarkup!;
                }
            }

            return "";
        }

        Assert.Contains("<g visibility=\"hidden\"><text", Markup(), StringComparison.Ordinal);
        host.Blocking = false;
        p.FontBlockEnded();
        Assert.DoesNotContain("visibility=\"hidden\"", Markup(), StringComparison.Ordinal);
    }

    [Fact]
    public void RandomEditsArrivalsAndEndingsMatchAFreshPage()
    {
        var random = new Random(97);
        for (int round = 0; round < 8; round++)
        {
            // The last rounds hide nothing: whatever differs there is not the block period's doing.
            var host = new Host { Holds = round < 6 };
            (MutableDocument md, InteractivePage p) = Make(host,
                "<div id=a class=x>alpha</div><div id=b class=r>Beta GAMMA delta</div><div id=c class=u>plain</div><ul><li id=d class=f>item</li></ul>");
            var shown = new Shown(p);
            shown.SameAsFresh(md, host, "start");
            string[] ids = ["a", "b", "c", "d"];
            string[] classes = ["x", "r", "u", "x u", "r u", ""];
            for (int step = 0; step < 30; step++)
            {
                MutableNode node = md.GetElementById(ids[random.Next(ids.Length)]);
                switch (random.Next(6))
                {
                    case 0:
                        node.SetAttribute("class", classes[random.Next(classes.Length)]);
                        break;
                    case 1:
                        node.SetTextContent(random.Next(2) == 0 ? "Some Words " + step : "lower only " + step);
                        break;
                    case 2:
                        node.SetAttribute("style", random.Next(2) == 0 ? "color:red" : "font-size:20px");
                        break;
                    case 3 when step > 10:
                        host.Blocking = false;
                        p.FontBlockEnded();
                        break;
                    case 4 when step > 15:
                        host.Here = true;
                        p.FontArrived();
                        break;
                    default:
                        node.SetTextContent("A b C " + step);
                        break;
                }

                shown.SameAsFresh(md, host, $"round {round} step {step}");
            }
        }
    }
}
