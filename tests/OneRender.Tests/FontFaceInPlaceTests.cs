using System.Text;
using OneRender.Image;
using OneRender.Interaction;
using OneRender.Painting;
using OneRender.TestSupport;
using RecursiveAI.OneHtml.Mutation;
using Xunit;

namespace OneRender.Tests;

/// <summary>
/// An <c>@font-face</c> rule that comes, changes or goes, and a font file that arrives late, leave the page exactly as a page built from the
/// same document is, without building it again.
/// </summary>
[Collection("ContainedLayoutSwitch")]
public class FontFaceInPlaceTests
{
    private static readonly byte[] Face = Tests.Text.TestFonts.Data("variable/schibsted-grotesk/schibsted-grotesk-latin-arrows-wght.woff2");

    private const string Head = "<!DOCTYPE html><html><head><style>body{margin:0;font:14px Liberation Sans}#a,.s,#i,li.f::marker{font-family:x}" +
        "#w{width:20ch;font-family:x;background:#ccc}#h{font-family:x;line-height:normal}.fl::first-letter{font-size:28px}" +
        ".q::before{content:'qu ';font-family:x}</style></head><body>";

    private const string Body =
        "<div id=a>alpha beta gamma</div><div id=plain>plain <span class=s>own face</span> tail</div><div id=w>wide</div><h3 id=h>Heading</h3>" +
        "<ol><li class=f>one</li><li>two <span class=s>too</span></li></ol><input id=i value=typed><select id=se class=s><option>first choice</option></select>" +
        "<div style=\"display:flex\"><div class=s>flexed text</div><div>other</div></div><table><tr><td class=s>cell</td><td>b</td></tr></table>" +
        "<p class=q>quoted</p><svg width=20 height=20><rect width=10 height=10></rect></svg><div style=\"position:relative\"><span style=\"position:absolute\" class=s>over</span>.</div></body></html>";

    private const string Rule = "@font-face{font-family:x;src:url(face.woff2)}";

    private static HtmlPageOptions Options(Func<string, byte[]?> load, Func<string, bool>? pending = null) => new(FontProviders.CreateDefault())
    {
        ViewportWidth = 500,
        ViewportHeight = 700,
        BaseUrl = "https://example.test/",
        StylesheetBytes = load,
        FontPending = pending,
    };

    private static byte[]? Load(string url) => url.EndsWith("face.woff2", StringComparison.Ordinal) ? Face : null;

    private static (MutableDocument, InteractivePage) Make(HtmlPageOptions options, string body = Body)
    {
        MutableDocument md = MutableDocument.Parse(Head + body);
        return (md, InteractivePage.Create(md, options));
    }

    private static MutableNode Sheet(MutableDocument md, string css)
    {
        MutableNode style = md.CreateElement("style");
        style.AppendChild(md.CreateTextNode(css));
        return style;
    }

    private static void Same(InteractivePage p, MutableDocument md, string where, HtmlPageOptions? options = null) =>
        StructuralEditEqualityTests.AssertSameAsFresh(p, md, where, options ?? Options(Load));

    // A list kept up to date by repaints must end up with the items of a fresh page's list.
    internal sealed class Kept(InteractivePage page)
    {
        private readonly Painter _painter = new();
        private readonly RetainedDisplayList _list = new();
        private readonly PaintOptions _paint = new(500, 700) { Fonts = FontProviders.CreateDefault(), Scroll = page.Page.Scroll };

        public void Same(MutableDocument md, HtmlPageOptions options, string where)
        {
            page.Repaint(_painter, _list, in _paint);
            var fresh = InteractivePage.Create(MutableDocument.Create(md.Snapshot().Document), options);
            var expected = new DisplayList();
            fresh.Page.Paint(expected);
            Assert.True(_list.Current.Count == expected.Count, $"{where}: kept list length {_list.Current.Count} vs {expected.Count}");
            for (int k = 0; k < expected.Count; k++)
            {
                Assert.True(_list.Current[k].Kind == expected[k].Kind && _list.Current[k].ContentHash == expected[k].ContentHash && _list.Current[k].RootBounds == expected[k].RootBounds,
                    $"{where}: kept item {k} {_list.Current[k].Kind} {_list.Current[k].RootBounds} vs {expected[k].Kind} {expected[k].RootBounds}");
            }
        }
    }

    [Theory]
    [InlineData("x")]
    [InlineData("unused")]
    [InlineData("Arial")]
    [InlineData("Liberation Sans")]
    public void AFaceThatComesChangesAndGoesIsAppliedInPlace(string family)
    {
        (MutableDocument md, InteractivePage p) = Make(Options(Load));
        MutableNode head = md.DocumentElement.FirstChild;
        MutableNode style = Sheet(md, $"@font-face{{font-family:'{family}';src:url(face.woff2)}}");
        head.AppendChild(style);
        Same(p, md, "added " + family);
        style.FirstChild.SetData($"@font-face{{font-family:'{family}';src:url(face.woff2);size-adjust:150%}}");
        Same(p, md, "edited " + family);
        md.GetElementById("a").SetAttribute("style", "width:120px");
        Same(p, md, "an edit after");
        head.RemoveChild(style);
        Same(p, md, "removed " + family);
        Assert.True(p.MutationRebuildCount == 0, p.LastMutationRebuildReason);
    }

    [Fact]
    public void RandomFacesAndEditsMatchAFreshPage()
    {
        string[] rules =
        [
            Rule, "@font-face{font-family:x;src:url(face.woff2);font-weight:bold}", "@font-face{font-family:x;src:url(face.woff2);unicode-range:U+0061-006d}",
            "@font-face{font-family:x;src:url(missing.woff2)}", "@font-face{font-family:y;src:url(face.woff2)}", ".s{font-family:y,x}", "#plain{font-size:19px}",
        ];
        var random = new Random(41);
        (MutableDocument md, InteractivePage p) = Make(Options(Load));
        MutableNode head = md.DocumentElement.FirstChild;
        var added = new List<MutableNode>();
        var kept = new Kept(p);
        kept.Same(md, Options(Load), "start");
        for (int step = 0; step < 60; step++)
        {
            int what = random.Next(5);
            if (what <= 1 || added.Count == 0)
            {
                added.Add(Sheet(md, rules[random.Next(rules.Length)]));
                head.AppendChild(added[^1]);
            }
            else if (what == 2)
            {
                int at = random.Next(added.Count);
                head.RemoveChild(added[at]);
                added.RemoveAt(at);
            }
            else if (what == 3)
            {
                string[] ids = ["a", "plain", "w", "h"];
                md.GetElementById(ids[random.Next(ids.Length)]).SetTextContent(new string('m', random.Next(1, 40)) + " tail " + step);
            }
            else
            {
                md.GetElementById("plain").SetAttribute("class", random.Next(2) == 0 ? "s" : "");
            }

            kept.Same(md, Options(Load), "step " + step);
            Same(p, md, "step " + step);
        }

        Assert.True(p.MutationRebuildCount == 0, p.LastMutationRebuildReason);
    }

    [Fact]
    public void ALateFontFileSetsItsTextAgain()
    {
        bool here = false;
        HtmlPageOptions options = Options(url => here ? Load(url) : null, url => !here && url.EndsWith("face.woff2", StringComparison.Ordinal));
        string body = "<style>" + Rule + "</style>" + Body;
        (MutableDocument md, InteractivePage p) = Make(options, body);
        Assert.Equal(OneRender.Text.FontFaceStatus.Loading, p.GetFontFaces()[0].Status);
        p.FontArrived();
        Assert.Equal(OneRender.Text.FontFaceStatus.Loading, p.GetFontFaces()[0].Status);
        double before = p.GetBoundingClientRect(md.GetElementById("w")).Width;
        var kept = new Kept(p);
        kept.Same(md, options, "waiting");

        here = true;
        Assert.True((p.FontArrived() & InputOutcome.Relaid) != 0);
        Assert.Equal(OneRender.Text.FontFaceStatus.Loaded, p.GetFontFaces()[0].Status);
        Assert.NotEqual(before, p.GetBoundingClientRect(md.GetElementById("w")).Width);
        kept.Same(md, options, "arrived");
        Same(p, md, "arrived", options);
        Assert.Equal(0, p.MutationRebuildCount);
        Assert.Equal(InputOutcome.None, p.FontArrived());
    }
}
