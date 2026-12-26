using System.Linq;
using OneRender.Image;
using OneRender.Interaction;
using RecursiveAI.OneHtml.Mutation;
using Xunit;

namespace OneRender.Tests;

/// <summary>
/// When faces come or go only the styles that read a font are computed again. Each way of reading one is on this page, and it ends equal to a
/// page built from the same document.
/// </summary>
[Collection("ContainedLayoutSwitch")]
public class FontUnitRestyleTests
{
    private static readonly byte[] Face = Tests.Text.TestFonts.Data("variable/schibsted-grotesk/schibsted-grotesk-latin-arrows-wght.woff2");

    private const string Rule = "@font-face{font-family:x;src:url(face.woff2)}";

    private const string Css = "body{margin:0}div{background:#ccc;height:8px}.f,input,select,button,textarea{font-family:x}" +
        "#ex{width:20ex}#ch{width:20CH}#cap{width:20cap}#ic{width:9ic}#lh{width:4lh}#rex{width:20rex}#rch{width:20Rch}#rlh{width:4rlh}" +
        "#calc{width:calc(10ch + 1px)}#var{--w:11ch;width:var(--w)}#size{font-size:3ex;height:1em;width:1em}#inner{width:2em}" +
        "#after::after{content:'';display:block;width:9ch;height:4px;background:red}li{width:12ch}li::marker{font-family:x}" +
        "#ch2{width:100px;text-indent:2ch}a{width:6ch;display:block}";

    private const string Body =
        "<div class=f id=ex></div><div class=f id=ch></div><div class=f id=cap></div><div class=f id=ic></div><div class=f id=lh></div>" +
        "<div id=rex></div><div id=rch></div><div id=rlh></div><div class=f id=calc></div><div class=f id=var></div>" +
        "<div class=f id=size><div id=inner></div></div><div class=f id=after></div><ol><li class=f>one</li></ol><div class=f id=ch2>in</div>" +
        "<a class=f href=#>link</a><p class=f>plain text <b>bold</b></p><input value=typed> <select><option>first choice</option></select>" +
        "<button>press <i>it</i></button><textarea>area</textarea><svg class=f width=200 height=20><rect width=9ch height=10></rect></svg></body></html>";

    private static HtmlPageOptions Options(Func<string, bool>? pending = null, Func<bool>? here = null) => new(FontProviders.CreateDefault())
    {
        ViewportWidth = 500,
        ViewportHeight = 700,
        BaseUrl = "https://example.test/",
        StylesheetBytes = url => here?.Invoke() != false && url.EndsWith("face.woff2", StringComparison.Ordinal) ? Face : null,
        FontPending = pending,
    };

    private static string Head(string root) => "<!DOCTYPE html><html><head><style>" + root + Css + "</style></head><body>";

    private static readonly string[] Measured = ["ex", "ch", "cap", "lh", "rex", "rch", "rlh", "calc", "var", "size", "inner"];

    private static double[] Widths(InteractivePage p, MutableDocument md) =>
        [.. Measured.Select(id => p.GetBoundingClientRect(md.GetElementById(id)).Width)];

    // The root in the face moves the root-relative units; the root in another family leaves them.
    [Theory]
    [InlineData("html{font:16px x}")]
    [InlineData("html{font:16px Liberation Sans}")]
    public void UnitsReadFromAFaceThatComesAndGoesFollow(string root)
    {
        MutableDocument md = MutableDocument.Parse(Head(root) + Body);
        InteractivePage p = InteractivePage.Create(md, Options());
        double[] without = Widths(p, md);
        MutableNode style = md.CreateElement("style");
        style.AppendChild(md.CreateTextNode(Rule));
        md.DocumentElement.FirstChild.AppendChild(style);
        StructuralEditEqualityTests.AssertSameAsFresh(p, md, "added", Options());
        Assert.NotEqual(without, Widths(p, md));
        md.DocumentElement.FirstChild.RemoveChild(style);
        StructuralEditEqualityTests.AssertSameAsFresh(p, md, "removed", Options());
        Assert.Equal(without, Widths(p, md));
        Assert.True(p.MutationRebuildCount == 0, p.LastMutationRebuildReason);
    }

    [Theory]
    [InlineData("html{font:16px x}")]
    [InlineData("html{font:16px Liberation Sans}")]
    public void UnitsReadFromAFaceThatArrivesFollow(string root)
    {
        bool here = false;
        HtmlPageOptions options = Options(url => !here && url.EndsWith("face.woff2", StringComparison.Ordinal), () => here);
        MutableDocument md = MutableDocument.Parse(Head(root + Rule) + Body);
        InteractivePage p = InteractivePage.Create(md, options);
        double[] without = Widths(p, md);
        here = true;
        p.FontArrived();
        Assert.NotEqual(without, Widths(p, md));
        StructuralEditEqualityTests.AssertSameAsFresh(p, md, "arrived", options);
        Assert.Equal(0, p.MutationRebuildCount);
    }

    // An element whose own declarations read no font still has its keyframes looked at again.
    [Fact]
    public void KeyframesInFontUnitsFollowAFace()
    {
        MutableDocument md = MutableDocument.Parse(Head("html{font:16px x}@keyframes k{from{width:10ex}to{width:30ex}}#k{animation:k 100s linear -50s paused}")
            + "<div id=k></div></body></html>");
        InteractivePage p = InteractivePage.Create(md, Options());
        double without = p.GetBoundingClientRect(md.GetElementById("k")).Width;
        MutableNode style = md.CreateElement("style");
        style.AppendChild(md.CreateTextNode(Rule));
        md.DocumentElement.FirstChild.AppendChild(style);
        StructuralEditEqualityTests.AssertSameAsFresh(p, md, "animated", Options());
        Assert.NotEqual(without, p.GetBoundingClientRect(md.GetElementById("k")).Width);
    }

    // What the same change names and what the face moves are both taken.
    [Fact]
    public void ASheetWithAFaceAndRulesAppliesBoth()
    {
        MutableDocument md = MutableDocument.Parse(Head("html{font:16px Liberation Sans}") + Body);
        InteractivePage p = InteractivePage.Create(md, Options());
        p.Flush();
        MutableNode style = md.CreateElement("style");
        style.AppendChild(md.CreateTextNode(Rule + "html{font-family:x}#ex{width:21ex}#ch2{width:7ch}p{width:30ch;color:red}"));
        md.DocumentElement.FirstChild.AppendChild(style);
        md.GetElementById("cap").SetAttribute("style", "width:5rch");
        StructuralEditEqualityTests.AssertSameAsFresh(p, md, "both", Options());
        Assert.True(p.MutationRebuildCount == 0, p.LastMutationRebuildReason);
    }
}
