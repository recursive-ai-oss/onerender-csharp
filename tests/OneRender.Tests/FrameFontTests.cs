using System;
using System.Collections.Generic;
using System.Linq;
using OneRender.Image;
using OneRender.Interaction;
using OneRender.Painting;
using OneRender.Style;
using OneRender.Text;
using OneRender.Tree;
using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Mutation;
using Xunit;

namespace OneRender.Tests;

// @font-face faces belong to the document that declares them (CSS Fonts 4 section 4), also where documents are nested.
public class FrameFontTests
{
    private static readonly byte[] Sans = Tests.Text.TestFonts.Data("variable/schibsted-grotesk/schibsted-grotesk-latin-arrows-wght.woff2");
    private static readonly byte[] Serif = Tests.Text.TestFonts.Data("variable/newsreader/newsreader-latin-opsz-normal.woff2");

    private const string Text = "<body style='margin:0;font:40px web'><span id=s>Waffle 1234</span>";

    private static string Face(string file) => "<style>@font-face{font-family:web;src:url(" + file + ")}</style>";

    private sealed class Documents : IResourceResolver
    {
        public readonly Dictionary<string, string> Sources = [];

        public bool TryGetNaturalSize(ReplacedKind kind, ReadOnlySpan<char> source, out double width, out double height)
        {
            width = height = 0;
            return false;
        }

        public bool TryGetDocument(string address, out string? html) => Sources.TryGetValue(address[(address.LastIndexOf('/') + 1)..], out html);
    }

    private bool _arrived = true;
    private readonly Documents _documents = new();
    private readonly TextFontProvider _fonts = FontProviders.CreateDefault();

    private InteractivePage Page(string body)
    {
        var options = new HtmlPageOptions(_fonts)
        {
            ViewportWidth = 600,
            ViewportHeight = 600,
            BaseUrl = "http://host/",
            Replaced = _documents,
            StylesheetBytes = a => !_arrived && a.EndsWith("late.woff2", StringComparison.Ordinal) ? null
                : a.EndsWith("serif.woff2", StringComparison.Ordinal) ? Serif : a.EndsWith(".woff2", StringComparison.Ordinal) ? Sans : null,
            FontPending = a => !_arrived && a.EndsWith("late.woff2", StringComparison.Ordinal),
        };
        InteractivePage page = InteractivePage.Create(MutableDocument.Parse("<!DOCTYPE html>" + body), options);
        Paint(page);
        return page;
    }

    private static void Paint(InteractivePage page) => page.Repaint(new Painter(), new RetainedDisplayList(), new PaintOptions(600, 600));

    private static Node Id(InteractivePage page, string id) => page.Page.Document.GetElementById(id);

    private static InteractivePage Frame(InteractivePage page, string id)
    {
        Assert.True(page.TryGetFramePage(Id(page, id), out InteractivePage? frame));
        return frame!;
    }

    private static double Width(InteractivePage page) => page.Layout.GetBoundingClientRect(Id(page, "s")).Width;

    private string Nested(string element, string id, string document)
    {
        if (element == "iframe")
        {
            return $"<iframe id={id} srcdoc=\"{document}\"></iframe>";
        }

        _documents.Sources[id + ".html"] = document;
        return element == "object" ? $"<object id={id} data={id}.html></object>" : $"<embed id={id} src={id}.html type=text/html>";
    }

    // The widths of the text in each face, from pages of their own.
    private (double Sans, double Serif, double None) Widths()
    {
        double sans = Width(Page(Face("sans.woff2") + Text));
        double serif = Width(Page(Face("serif.woff2") + Text));
        double none = Width(Page(Text));
        Assert.True(Math.Abs(sans - serif) > 1 && Math.Abs(sans - none) > 1 && Math.Abs(serif - none) > 1);
        return (sans, serif, none);
    }

    [Theory]
    [InlineData("iframe")]
    [InlineData("object")]
    [InlineData("embed")]
    public void ANestedDocumentNeitherTakesNorSeesTheOutersFaces(string element)
    {
        var w = Widths();
        InteractivePage page = Page(Face("sans.woff2") + Text + "<br>" + Nested(element, "a", Text));
        Assert.Single(page.GetFontFaces());
        Assert.Equal(w.Sans, Width(page), 3);
        Assert.Empty(Frame(page, "a").GetFontFaces());
        Assert.Equal(w.None, Width(Frame(page, "a")), 3);
    }

    [Theory]
    [InlineData("iframe")]
    [InlineData("object")]
    [InlineData("embed")]
    public void EachNestedDocumentHasItsOwnFaces(string element)
    {
        var w = Widths();
        InteractivePage page = Page(Text + "<br>" + Nested(element, "a", Face("sans.woff2") + Text) + Nested(element, "b", Face("serif.woff2") + Text));
        Assert.Empty(page.GetFontFaces());
        Assert.Equal(w.None, Width(page), 3);
        Assert.Equal(w.Sans, Width(Frame(page, "a")), 3);
        Assert.Equal(w.Serif, Width(Frame(page, "b")), 3);
        Assert.Single(Frame(page, "a").GetFontFaces());
    }

    [Fact]
    public void ReloadingAndRemovingAFrameLeavesTheFacesAlone()
    {
        var w = Widths();
        InteractivePage page = Page(Face("sans.woff2") + Text + "<br>" + Nested("object", "a", Face("serif.woff2") + Text));
        _documents.Sources["a.html"] = Text;
        page.ReloadFrames();
        Paint(page);
        Assert.Empty(Frame(page, "a").GetFontFaces());
        Assert.Equal(w.Sans, Width(page), 3);
        page.MutableNodeOf(Id(page, "a")).Remove();
        page.Flush();
        Paint(page);
        Assert.Single(page.GetFontFaces());
        Assert.Equal(w.Sans, Width(page), 3);
    }

    [Fact]
    public void FontsTheHostRegisteredReachNestedDocuments()
    {
        Assert.True(_fonts.Catalog.AddFont(Serif, "web"));
        InteractivePage page = Page(Text + "<br>" + Nested("iframe", "a", Text));
        Assert.Equal(Width(page), Width(Frame(page, "a")), 3);
        Assert.NotEqual(Width(Page(Face("sans.woff2") + Text)), Width(page), 3);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public void AFontThatArrivesLaterIsUsedInsideAFrame(int depth)
    {
        var w = Widths();
        _arrived = false;
        string inner = Face("late.woff2") + Text;
        InteractivePage page = Page(Text + "<br>" + Nested("object", "a", depth == 1 ? inner : Nested("object", "b", inner)));
        InteractivePage Inner() => depth == 1 ? Frame(page, "a") : Frame(Frame(page, "a"), "b");
        Assert.Equal(w.None, Width(Inner()), 3);
        _arrived = true;
        Assert.True((page.FontArrived() & InputOutcome.Relaid) != 0);
        Paint(page);
        Assert.Equal(w.Sans, Width(Inner()), 3);
    }
}
