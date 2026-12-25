using OneRender.Image;
using OneRender.Interaction;
using OneRender.Style;
using OneRender.Text;
using RecursiveAI.OneHtml.Mutation;
using Xunit;

namespace OneRender.Tests;

/// <summary><c>document.fonts.load()</c> and <c>check()</c> with a weight, style and stretch pick the faces text of them is set in.</summary>
public class FontFaceLoadTests
{
    private static (InteractivePage, List<string>) Make()
    {
        var asked = new List<string>();
        byte[] font = OneRender.Fonts.DefaultFonts.Faces[0].ReadAllBytes();
        static string Face(string url, string more) => "@font-face{font-family:x;src:url(" + url + ");" + more + "}";
        string css = Face("r", "") + Face("b", "font-weight:700;unicode-range:U+0-FF") + Face("bg", "font-weight:700;unicode-range:U+370-3FF") +
            Face("i", "font-style:italic") + Face("n", "font-stretch:75%");
        var options = new HtmlPageOptions(FontProviders.CreateDefault())
        {
            BaseUrl = "https://example.test/",
            StylesheetBytes = url => { asked.Add(url[(url.LastIndexOf('/') + 1)..]); return font; },
        };
        return (InteractivePage.Create(MutableDocument.Parse("<!DOCTYPE html><style>" + css + "</style><p>"), options), asked);
    }

    [Theory]
    [InlineData(700, FontStyleKind.Normal, 100, "abc", "b")]
    [InlineData(700, FontStyleKind.Normal, 100, "a\u03b1", "b,bg")]
    [InlineData(900, FontStyleKind.Normal, 100, "", "b,bg")]
    [InlineData(400, FontStyleKind.Normal, 100, "abc", "r")]
    [InlineData(400, FontStyleKind.Italic, 100, "abc", "i")]
    [InlineData(400, FontStyleKind.Normal, 75, "abc", "n")]
    public void LoadFetchesOnlyTheFacesTheTextWouldUse(float weight, FontStyleKind style, float stretch, string text, string files)
    {
        (InteractivePage p, List<string> asked) = Make();
        Assert.False(p.CheckFontFaces("x", text, weight, style, 14, stretch));
        Assert.Empty(asked);
        var loaded = p.LoadFontFaces("x", text, weight, style, 14, stretch);
        Assert.All(loaded, f => Assert.Equal(FontFaceStatus.Loaded, f.Status));
        Assert.Equal(files, string.Join(',', asked));
        Assert.True(p.CheckFontFaces("x", text, weight, style, 14, stretch));
    }

    [Fact]
    public void OneFaceLoadsByItsIndex()
    {
        (InteractivePage p, List<string> asked) = Make();
        PageFontFace face = p.GetFontFaces()[2];
        Assert.Equal(FontFaceStatus.Loaded, p.LoadFontFace(face.Index).Status);
        Assert.Equal(["bg"], asked);
        Assert.Throws<ArgumentOutOfRangeException>(() => p.LoadFontFace(5));
    }
}
