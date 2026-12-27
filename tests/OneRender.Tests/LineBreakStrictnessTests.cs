using OneRender.Image;
using OneRender.Interaction;
using OneRender.Layout;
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

/// <summary>Which box decides a break between two elements, and what a line that cannot wrap does beside a float.</summary>
public class BoundaryWrapTests
{
    private static double Height(string body)
    {
        InteractivePage page = InteractivePage.Create(
            "<!DOCTYPE html><html><head><style>body{margin:0;font:16px/20px Liberation Mono}#d{width:60px}.n{white-space:nowrap}.w{white-space:normal}"
            + ".f{float:left;width:30px;height:20px}</style></head><body>" + body + "</body></html>",
            new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 300, ViewportHeight = 400 });
        return page.Layout.GetBoundingClientRect(Ix.Id(page, "d")).Height;
    }

    [Theory]
    [InlineData("<div id=d><span class=n>\u6587\u6587\u6587\u6587\u6587</span><span class=n>\u6587\u6587\u6587\u6587\u6587</span></div>", 40)]
    [InlineData("<div id=d class=n><span class=w>abcdef </span>ghij</div>", 40)]
    [InlineData("<div id=d class=n><span class=n>abcdef</span> ghij</div>", 20)]
    public void TheBoxAroundTheBoundaryDecides(string body, double height) => Assert.Equal(height, Height(body));

    [Theory]
    [InlineData("<div class=f></div><div id=d class=n>abcdef</div>", 20)]
    [InlineData("<div class=f></div><div id=d>abcdef</div>", 40)]
    public void OnlyAWrappingContainerMovesItsLineBelowAFloat(string body, double height) => Assert.Equal(height, Height(body));
}

/// <summary>Tab stops are measured with the block container's space (CSS Text 3 section 7.3).</summary>
public class TabUnitTests
{
    private static double AfterTab(string span)
    {
        InteractivePage page = InteractivePage.Create(
            "<!DOCTYPE html><html><head><style>body{margin:0;font:16px/20px Liberation Mono}div{white-space:pre}</style></head><body><div><span style='"
            + span + "'>&#9;<b id=b>A</b></span></div></body></html>",
            new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 800, ViewportHeight = 400 });
        return page.Layout.GetBoundingClientRect(Ix.Id(page, "b")).X;
    }

    [Theory]
    [InlineData("font-size:40px")]
    [InlineData("letter-spacing:5px")]
    [InlineData("word-spacing:5px")]
    public void TheInlineBoxAroundTheTabDoesNotChangeTheStop(string span) => Assert.Equal(AfterTab(""), AfterTab(span), 0.5);
}

/// <summary>Case mappings that depend on the characters before (SpecialCasing.txt).</summary>
public class ContextualUppercaseTests
{
    private static double Width(string lang, string text, string style)
    {
        InteractivePage page = InteractivePage.Create(
            "<!DOCTYPE html><html><head><style>body{margin:0;font:16px/20px Liberation Mono}</style></head><body><span id=s lang=" + lang + " style='" + style + "'>" + text + "</span></body></html>",
            new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 300, ViewportHeight = 400 });
        return page.Layout.GetBoundingClientRect(Ix.Id(page, "s")).Width;
    }

    [Theory]
    [InlineData("lt", "i&#x307;", "I")]
    [InlineData("lt", "j&#x328;&#x307;", "J&#x328;")]
    [InlineData("el", "&#x3B9;&#x308;&#x301;", "&#x399;&#x308;")]
    public void TheMarkGoesInUppercase(string lang, string text, string upper) =>
        Assert.Equal(Width(lang, upper, ""), Width(lang, text, "text-transform:uppercase"), 0.5);
}

/// <summary>A soft hyphen that is alone in an inline box still hyphenates the word around it.</summary>
public class SoftHyphenInItsOwnBoxTests
{
    [Fact]
    public void TheHyphenIsDrawnAtTheBreak()
    {
        InteractivePage page = InteractivePage.Create(
            "<!DOCTYPE html><html><head><style>body{margin:0;font:16px/20px Liberation Mono}div{width:30px;text-align:right}</style></head><body><div id=d><b id=s>ex</b><span>&shy;</span>ample</div></body></html>",
            new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 300, ViewportHeight = 400 });
        Assert.Equal(40, page.Layout.GetBoundingClientRect(Ix.Id(page, "d")).Height);
        // Right-aligned, the letters end one hyphen short of the edge.
        Rect ex = page.Layout.GetBoundingClientRect(Ix.Id(page, "s"));
        Assert.InRange(ex.X + ex.Width, 15, 25);
    }
}
