using System.Text;
using OneRender.Image;
using OneRender.Interaction;
using RecursiveAI.OneHtml.Mutation;
using Xunit;

namespace OneRender.Tests;

/// <summary>
/// An <c>@font-face</c> rule answers only to a family name the CSS asks for (CSS Fonts 4 §4.1): text that a packaged face stands in for
/// keeps that face when a rule takes the face's name.
/// </summary>
public class FontStandInTests
{
    private static readonly byte[] Mono = OneRender.Fonts.DefaultFonts.Faces[8].ReadAllBytes();

    private static string Rule(string family) => "@font-face{font-family:'" + family + "';src:url(mono.ttf)}";

    private static HtmlPageOptions Options() => new(FontProviders.CreateDefault())
    {
        ViewportWidth = 500,
        ViewportHeight = 200,
        BaseUrl = "https://example.test/",
        StylesheetBytes = static url => url.EndsWith("mono.ttf", StringComparison.Ordinal) ? Mono : null,
    };

    private static double Width(string css, string family)
    {
        MutableDocument md = MutableDocument.Parse("<!DOCTYPE html><style>" + css + "span{font-size:14px;font-family:" + family + "}</style><span id=s>iiiiiiiiiiWWWW</span>");
        InteractivePage p = InteractivePage.Create(md, Options());
        return p.Layout.GetBoundingClientRect(Ix.Id(p, "s")).Width;
    }

    [Theory]
    [InlineData("Arial", "Liberation Sans")]
    [InlineData("Helvetica", "Liberation Sans")]
    [InlineData("sans-serif", "Liberation Sans")]
    [InlineData("system-ui", "Liberation Sans")]
    [InlineData("'Times New Roman'", "Liberation Serif")]
    [InlineData("serif", "Liberation Serif")]
    [InlineData("cursive", "Liberation Serif")]
    [InlineData("'Segoe UI Nowhere', sans-serif", "Liberation Sans")]
    [InlineData("'Segoe UI Nowhere'", "Liberation Sans")]
    public void ARuleDoesNotTakeOverAStandIn(string family, string taken)
    {
        Assert.Equal(Width("", family), Width(Rule(taken), family));
    }

    [Fact]
    public void ARuleStillAnswersToItsOwnNameAlsoAfterAStandInOfThatName()
    {
        double mono = Width("", "monospace");
        Assert.Equal(mono, Width(Rule("Liberation Sans"), "'Liberation Sans'"), 3);

        // The stand-in lacks no letter here, so it keeps the text; a list that names the rule first takes the rule's face.
        Assert.Equal(Width("", "Arial"), Width(Rule("Liberation Sans"), "Arial, 'Liberation Sans'"));
        Assert.Equal(mono, Width(Rule("Liberation Sans"), "'Liberation Sans', Arial"), 3);
    }

    [Fact]
    public void ARuleThatArrivesLaterDoesNotTakeOverEither()
    {
        MutableDocument md = MutableDocument.Parse("<!DOCTYPE html><style>span{font:14px Arial}</style><span id=s>iiiiiiiiiiWWWW</span>");
        InteractivePage p = InteractivePage.Create(md, Options());
        double before = p.Layout.GetBoundingClientRect(Ix.Id(p, "s")).Width;
        MutableNode style = md.CreateElement("style");
        style.AppendChild(md.CreateTextNode(Rule("Liberation Sans")));
        md.DocumentElement.FirstChild.AppendChild(style);
        Assert.Equal(before, p.Layout.GetBoundingClientRect(Ix.Id(p, "s")).Width);
    }

    [Theory]
    [InlineData("Arial")]
    [InlineData("sans-serif")]
    public void SvgTextKeepsTheStandInBesideARuleOfItsName(string family)
    {
        byte[] Picture(string css) => HtmlRender.ToImage(
            "<style>" + css + "body{margin:0}</style><svg width=200 height=80><text y=30 font-size=20 font-family=\"" + family + "\">iiiiWWWW</text>" +
            "<text y=60 font-size=20 font-family=\"Liberation Sans\">iiiiWWWW</text></svg><p style=\"font-family:'Liberation Sans'\">p</p>",
            new HtmlRenderOptions { Width = 200, Height = 80, Fonts = FontProviders.CreateDefault(), Resources = static url => url.EndsWith("mono.ttf", StringComparison.Ordinal) ? Mono : null }).Pixels;

        // The first line must not change; the second names the family and takes the rule's face.
        byte[] plain = Picture(""), ruled = Picture(Rule("Liberation Sans"));
        int half = plain.Length / 2;
        Assert.Equal(plain.AsSpan(0, half).ToArray(), ruled.AsSpan(0, half).ToArray());
        Assert.NotEqual(plain.AsSpan(half).ToArray(), ruled.AsSpan(half).ToArray());
    }
}
