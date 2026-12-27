using System.Linq;
using OneRender.Image;
using OneRender.Text;
using OneRender.Tests.Text;
using Xunit;

namespace OneRender.Tests;

public class TextOverflowFixTests
{
    private static byte[] Render(string body)
        => HtmlRender.ToImage("<!DOCTYPE html><html><body style='margin:8px;font:16px Liberation Sans'>" + body, new HtmlRenderOptions { Width = 320, Height = 160 }).Pixels;

    [Fact]
    public void AForeignObjectIsNotASizeQueryContainer()
    {
        const string Page = "<style>foreignObject{display:block;width:100px;height:100px;container-type:size}@container (width = 100px){div{color:red}}</style>"
            + "<svg><foreignObject><div>PASS</div></foreignObject></svg>";
        Assert.Equal(Render(Page.Replace("color:red", "color:black")), Render(Page));
    }

    [Fact]
    public void AWavyUnderlineKeepsOneWaveAcrossElements()
    {
        const string Head = "<div style='font-size:40px;color:transparent;text-decoration:underline wavy green;text-decoration-skip-ink:none'>";
        byte[] whole = Render(Head + "XXXXXX</div>"), pieces = Render(Head + "XXX<span>X</span>XX</div>");
        // Where two pieces meet inside a pixel its antialiasing differs slightly; a wave that started again would differ fully.
        Assert.True(whole.Zip(pieces, (x, y) => Math.Abs(x - y)).Max() < 128);
    }

    [Fact]
    public void GeneratedContentHasNoResizeHandle()
    {
        const string Page = "<style>div::before{content:'';display:block;width:100px;height:100px;overflow:hidden;background:green;resize:RESIZE}</style><div></div>";
        Assert.Equal(Render(Page.Replace("RESIZE", "none")), Render(Page.Replace("RESIZE", "both")));
    }

    [Fact]
    public void AListItemAlignsByItsOwnDirection()
    {
        // Observed in Chrome: a list item keeps the inherited `start`, so a left-to-right paragraph in a right-to-left list starts on the left.
        const string Page = "<ul dir=rtl style='width:200px'><li style='unicode-bidi:plaintext;list-style:none'>TEXT</li></ul>";
        Assert.Equal(Render(Page.Replace("TEXT", "<span style='float:left'>text</span>")), Render(Page.Replace("TEXT", "text")));
    }

    [Fact]
    public void TheBlockEllipsisIsNotPlacedAtAWbrThatPreformattedTextWouldNotWrapAt()
    {
        const string Head = "<div style='font:16px Liberation Mono;white-space:pre;width:12ch;CLAMP'>";
        string clamped = Head.Replace("CLAMP", "line-clamp:2") + "first\nsecond<wbr>secondsecond\nthird</div>";
        Assert.Equal(Render(Head.Replace("CLAMP", string.Empty) + "first\n…</div>"), Render(clamped));
    }

    [Fact]
    public void AJoinerThatOpensARunStaysWithTheLetterItJoins()
    {
        var catalog = TestFonts.Defaults();
        Assert.True(catalog.AddFont(TestFonts.Data("NotoSansArabic-Subset-Regular.ttf"), "Arabic", 400, Style.FontStyleKind.Normal, 100));
        var shaper = new TextShaper(catalog);
        FontRequest request = TestFonts.Request("Liberation Sans, Arabic", 32);
        int[] alone = shaper.Shape("\u0645\u0645", request, rightToLeft: true).GlyphIds.ToArray();
        int[] joined = shaper.Shape("\u200D\u0645\u0645", request, rightToLeft: true).GlyphIds.ToArray();
        Assert.NotEqual(alone, joined[^alone.Length..]);
    }
}
