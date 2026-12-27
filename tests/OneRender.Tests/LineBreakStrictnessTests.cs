using OneRender.Image;
using OneRender.Interaction;
using Xunit;

namespace OneRender.Tests;

/// <summary><c>line-break</c> and the writing system (CSS Text 3 section 5.3): some breaks are for Chinese and Japanese text only.</summary>
public class LineBreakStrictnessTests
{
    // In a box one pixel wide every break opportunity ends a line, so the height counts them.
    private static int Lines(string lineBreak, string lang, string text, string wordBreak = "normal")
    {
        InteractivePage page = InteractivePage.Create(
            "<!DOCTYPE html><html><head><style>body{margin:0;font:16px/20px Liberation Sans}div{width:1px;line-break:" + lineBreak + ";word-break:" + wordBreak
            + "}</style></head><body><div id=d lang='" + lang + "'>" + text + "</div></body></html>",
            new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 300, ViewportHeight = 400 });
        return (int)(page.Layout.GetBoundingClientRect(Ix.Id(page, "d")).Height / 20);
    }

    [Theory]
    [InlineData("loose", "ja", "\u6587\u30FB", 2)]
    [InlineData("loose", "und-Hant", "\u6587\u30FB", 2)]
    [InlineData("loose", "de", "\u6587\u30FB", 1)]
    [InlineData("loose", "", "\u6587\u30FB", 1)]
    [InlineData("loose", "ja-Latn", "\u6587\u30FB", 1)]
    [InlineData("loose", "zh", "\u6587\uFE6A", 2)]
    [InlineData("loose", "de", "\u6587\uFE6A", 1)]
    [InlineData("normal", "ja", "\u6587\u301C", 2)]
    [InlineData("normal", "de", "\u6587\u301C", 1)]
    [InlineData("loose", "de", "\u6587\u3005", 2)]
    public void TheWritingSystemDecidesTheBreak(string lineBreak, string lang, string text, int lines) =>
        Assert.Equal(lines, Lines(lineBreak, lang, text));

    [Fact]
    public void ALooseHyphenMayStartALineAfterALetterThatBreakAllTreatsAsIdeographic() =>
        Assert.Equal(Lines("normal", "en", "ab\u2010", "break-all") + 1, Lines("loose", "en", "ab\u2010", "break-all"));
}
