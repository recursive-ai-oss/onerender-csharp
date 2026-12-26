using System.Linq;
using OneRender.Image;
using OneRender.Interaction;
using OneRender.Text;
using RecursiveAI.OneHtml;
using Xunit;

namespace OneRender.Tests;

/// <summary>
/// The page's <c>@font-face</c> faces as <c>document.fonts</c> lists them: descriptors, status, load on demand and change notification
/// (CSS Font Loading 3 §2 to §4). Fonts load through the host's resolver on the calling thread, the first time layout needs a face.
/// </summary>
public class FontFaceStatusTests
{
    private static readonly byte[] Sans = Tests.Text.TestFonts.Data("variable/schibsted-grotesk/schibsted-grotesk-latin-arrows-wght.woff2");

    private const string Faces =
        "@font-face{font-family:V;src:url(sans.woff2) format('woff2');font-weight:400 900}" +
        "@font-face{font-family:Gone;src:url(missing.woff2);font-style:italic}" +
        "@font-face{font-family:V;src:url(sans.woff2);unicode-range:U+0061-0066;font-weight:200}";

    private static byte[]? Load(string address) => address.EndsWith("sans.woff2", StringComparison.Ordinal) ? Sans : null;

    private static InteractivePage Page(string body)
    {
        string html = "<!DOCTYPE html><html><head><style>" + Faces + "body{margin:0}</style></head><body>" + body + "</body></html>";
        return InteractivePage.Create(html, new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 400, ViewportHeight = 300, BaseUrl = "http://host/", StylesheetBytes = Load });
    }

    [Fact]
    public void FacesAreListedInRuleOrderWithTheirDescriptors()
    {
        InteractivePage p = Page("<p>plain</p>");
        IReadOnlyList<PageFontFace> faces = p.GetFontFaces();
        Assert.Equal(3, faces.Count);
        Assert.Equal(["V", "Gone", "V"], faces.Select(f => f.Family).ToArray());
        Assert.Equal([0, 1, 2], faces.Select(f => f.Index).ToArray());
        Assert.Equal("400 900", faces[0].Weight);
        Assert.Equal("italic", faces[1].Style);
        Assert.Equal("200", faces[2].Weight);
        Assert.Equal("U+61-66", faces[2].UnicodeRange);
        Assert.Equal("U+0-10FFFF", faces[0].UnicodeRange);
        Assert.Equal("100%", faces[0].Stretch);
        Assert.Equal("sans.woff2", faces[0].Sources[0].Value);
        // Nothing used the faces: still unloaded.
        Assert.All(faces, f => Assert.Equal(FontFaceStatus.Unloaded, f.Status));
    }

    // A host that wants the files a page's fonts name resolves each url() against the sheet that wrote it.
    [Fact]
    public void AFaceSaysWhichSheetItsUrlsResolveAgainst()
    {
        const string Html = "<!DOCTYPE html><html><head><link rel=stylesheet href='css/a.css'><style>@font-face{font-family:Inline;src:url(sans.woff2)}</style></head><body></body></html>";
        InteractivePage p = InteractivePage.Create(Html, new HtmlPageOptions(FontProviders.CreateDefault())
        {
            ViewportWidth = 400,
            ViewportHeight = 300,
            BaseUrl = "http://host/",
            StylesheetBytes = url => url.EndsWith("a.css", StringComparison.Ordinal) ? "@font-face{font-family:Linked;src:url(../f/sans.woff2)}"u8.ToArray() : Load(url),
        });

        IReadOnlyList<PageFontFace> faces = p.GetFontFaces();

        Assert.Equal(["Linked", "Inline"], faces.Select(f => f.Family).ToArray());
        Assert.Equal("http://host/css/a.css", faces[0].BaseUrl);
        Assert.Equal("../f/sans.woff2", faces[0].Sources[0].Value);
        // A style element's rules resolve against the document.
        Assert.Null(faces[1].BaseUrl);
    }

    [Fact]
    public void DescriptorTextIsWhatTheRuleWroteAndTheInitialValueForTheRest()
    {
        string html = "<!DOCTYPE html><html><head><style>@font-face{font-family:'Q Face';src:url(sans.woff2);font-weight:bold;font-style:Oblique 10deg;font-display:SWAP;" +
            "ascent-override:90%;font-variation-settings:'wght' 500;font-width:75%}@font-face{font-family:R;src:url(sans.woff2)}</style></head><body></body></html>";
        InteractivePage p = InteractivePage.Create(html, new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 400, ViewportHeight = 300, BaseUrl = "http://host/", StylesheetBytes = Load });
        IReadOnlyList<PageFontFace> faces = p.GetFontFaces();
        PageFontFace q = faces[0];
        // CSS Font Loading 3 §2.1: a face connected to a rule reports the descriptor's serialization, not a number.
        Assert.Equal("bold", q.GetDescriptorText("font-weight"));
        Assert.Equal("700", q.Weight);
        Assert.Equal("Oblique 10deg", q.GetDescriptorText("FONT-STYLE"));
        Assert.Equal("SWAP", q.GetDescriptorText("font-display"));
        Assert.Equal("90%", q.GetDescriptorText("ascent-override"));
        Assert.Equal("'wght' 500", q.GetDescriptorText("font-variation-settings"));
        Assert.Equal("75%", q.GetDescriptorText("font-stretch"));
        Assert.Equal("normal", q.GetDescriptorText("descent-override"));
        PageFontFace r = faces[1];
        // A rule that leaves the descriptor out reads "normal" (the FontFace attribute's initial value), not the engine's 400 or 100%.
        Assert.Equal("normal", r.GetDescriptorText("font-weight"));
        Assert.Equal("normal", r.GetDescriptorText("font-stretch"));
        Assert.Equal("normal", r.GetDescriptorText("font-style"));
        Assert.Equal("auto", r.GetDescriptorText("font-display"));
        Assert.Equal("normal", r.GetDescriptorText("line-gap-override"));
        Assert.Null(r.GetDescriptorText("color"));
    }

    [Fact]
    public void LayoutThatUsesAFaceLoadsItAndANotificationFollows()
    {
        InteractivePage p = Page("<p id=t style='font-family:V'>Hello</p>");
        // The first layout already loaded V's wide face; the page was created with that status as its baseline.
        Assert.Equal(FontFaceStatus.Loaded, p.GetFontFaces()[0].Status);
        Assert.Equal(FontFaceStatus.Unloaded, p.GetFontFaces()[1].Status);
        // Each face of the document is an addition, with the status it had when the page was made; nothing else follows.
        var added = new List<FontFaceChange>();
        while (p.TryDequeueFontFaceChange(out FontFaceChange a))
        {
            added.Add(a);
        }

        Assert.Equal(3, added.Count);
        Assert.All(added, a => Assert.Equal(FontFaceChangeKind.Added, a.Kind));
        Assert.Equal([FontFaceStatus.Loaded, FontFaceStatus.Unloaded, FontFaceStatus.Unloaded], added.Select(a => a.Face.Status).ToArray());
    }

    [Fact]
    public void ALaterEditThatNeedsAFaceQueuesAStatusChangeAndRaisesTheEvent()
    {
        var md = RecursiveAI.OneHtml.Mutation.MutableDocument.Parse("<!DOCTYPE html><html><head><style>" + Faces + "</style></head><body><p id=t>Hello</p></body></html>");
        InteractivePage p = InteractivePage.Create(md, new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 400, ViewportHeight = 300, BaseUrl = "http://host/", StylesheetBytes = Load });
        int raised = 0;
        p.FontFacesChanged += (_, _) => raised++;
        Assert.All(p.GetFontFaces(), f => Assert.Equal(FontFaceStatus.Unloaded, f.Status));
        while (p.TryDequeueFontFaceChange(out _))
        {
        }

        RecursiveAI.OneHtml.Mutation.MutableNode t = md.Root;
        foreach (RecursiveAI.OneHtml.Mutation.MutableNode n in Descendants(md.Root))
        {
            if (n.Kind == RecursiveAI.OneHtml.NodeKind.Element && n.GetAttribute("id") == "t")
            {
                t = n;
            }
        }

        t.SetAttribute("style", "font-family:V");
        p.Flush();
        Assert.True(raised >= 1);
        Assert.True(p.TryDequeueFontFaceChange(out FontFaceChange c));
        Assert.Equal(FontFaceChangeKind.StatusChanged, c.Kind);
        Assert.Equal("V", c.Face.Family);
        Assert.Equal(FontFaceStatus.Loaded, c.Face.Status);
        Assert.False(p.TryDequeueFontFaceChange(out _));
    }

    private static IEnumerable<RecursiveAI.OneHtml.Mutation.MutableNode> Descendants(RecursiveAI.OneHtml.Mutation.MutableNode root)
    {
        var stack = new Stack<RecursiveAI.OneHtml.Mutation.MutableNode>();
        stack.Push(root);
        while (stack.Count > 0)
        {
            RecursiveAI.OneHtml.Mutation.MutableNode n = stack.Pop();
            yield return n;
            for (RecursiveAI.OneHtml.Mutation.MutableNode c = n.LastChild; !c.IsNull; c = c.PreviousSibling)
            {
                stack.Push(c);
            }
        }
    }

    [Fact]
    public void LoadFontFacesLoadsOnlyTheFacesThatCoverTheText()
    {
        InteractivePage p = Page("<p>plain</p>");
        while (p.TryDequeueFontFaceChange(out _))
        {
        }

        IReadOnlyList<PageFontFace> r = p.LoadFontFaces("v", "xyz");
        // "xyz" is outside the second V face's range U+61-66, inside the first (no range).
        Assert.Single(r);
        Assert.Equal(0, r[0].Index);
        Assert.Equal(FontFaceStatus.Loaded, r[0].Status);
        Assert.Equal(FontFaceStatus.Unloaded, p.GetFontFaces()[2].Status);
        // The initial font is weight 400: the weight 200 face is not among the faces font matching picks, so it is neither checked nor loaded.
        Assert.True(p.CheckFontFaces("V", "abc"));
        Assert.True(p.CheckFontFaces("V", "xyz"));
        Assert.Single(p.LoadFontFaces("V", string.Empty));
        Assert.Equal(FontFaceStatus.Unloaded, p.GetFontFaces()[2].Status);
        Assert.True(p.CheckFontFaces("NoSuchFamily", "abc"));
        Assert.True(p.TryDequeueFontFaceChange(out FontFaceChange c));
        Assert.Equal(FontFaceChangeKind.StatusChanged, c.Kind);
    }

    [Fact]
    public void AFaceWhoseFileIsMissingEndsInError()
    {
        InteractivePage p = Page("<p>plain</p>");
        while (p.TryDequeueFontFaceChange(out _))
        {
        }

        IReadOnlyList<PageFontFace> r = p.LoadFontFaces("Gone", string.Empty);
        Assert.Single(r);
        Assert.Equal(FontFaceStatus.Error, r[0].Status);
        Assert.Equal(FontFaceStatus.Error, p.GetFontFaces()[1].Status);
        Assert.True(p.TryDequeueFontFaceChange(out FontFaceChange c));
        Assert.Equal(FontFaceStatus.Error, c.Face.Status);
    }

    // CSSOM adoptedStyleSheets: @font-face rules of adopted sheets join the catalog like those of style elements (CSS Font Loading 3 §2.1).
    [Fact]
    public void FacesOfAnAdoptedSheetAreListedAndFollowTheAdoptedList()
    {
        var md = RecursiveAI.OneHtml.Mutation.MutableDocument.Parse("<!DOCTYPE html><html><head></head><body><p>Hello</p></body></html>");
        RecursiveAI.OneHtml.Mutation.MutableNode root = md.Root;
        root.AdoptedStyleSheets = [RecursiveAI.OneHtml.Css.ConstructedStyleSheet.Create("@font-face{font-family:A;src:url(sans.woff2)}")];
        InteractivePage p = InteractivePage.Create(md, new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 400, ViewportHeight = 300, BaseUrl = "http://host/", StylesheetBytes = Load });
        Assert.Equal(["A"], p.GetFontFaces().Select(f => f.Family).ToArray());

        root.AdoptedStyleSheets = [RecursiveAI.OneHtml.Css.ConstructedStyleSheet.Create("@font-face{font-family:A;src:url(sans.woff2)}"), RecursiveAI.OneHtml.Css.ConstructedStyleSheet.Create("@font-face{font-family:B;src:url(sans.woff2)}")];
        p.Flush();
        Assert.Equal(["A", "B"], p.GetFontFaces().Select(f => f.Family).ToArray());

        root.AdoptedStyleSheets = [];
        p.Flush();
        Assert.Empty(p.GetFontFaces());
    }

    // CSS Font Loading 3 §3.3: check() looks only at the faces font matching selects, so a bold face of the family does not make the
    // regular text count as not loaded.
    [Fact]
    public void CheckAndLoadActOnTheFacesThatMatchTheInitialFont()
    {
        string css = "@font-face{font-family:S;src:url(sans.woff2);font-weight:400;unicode-range:U+41-5A}@font-face{font-family:S;src:url(sans.woff2);font-weight:700}";
        string html = "<!DOCTYPE html><html><head><style>" + css + "</style></head><body></body></html>";
        InteractivePage p = InteractivePage.Create(html, new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 400, ViewportHeight = 300, BaseUrl = "http://host/", StylesheetBytes = Load });
        Assert.False(p.CheckFontFaces("S", "A"));
        Assert.True(p.CheckFontFaces("S", "a")); // outside the regular face's range, and the bold face is not matched
        Assert.Empty(p.LoadFontFaces("S", "b"));
        Assert.Equal(FontFaceStatus.Unloaded, p.GetFontFaces()[1].Status);
        Assert.Single(p.LoadFontFaces("S", "A"));
        Assert.True(p.CheckFontFaces("S", "A"));
    }
}
