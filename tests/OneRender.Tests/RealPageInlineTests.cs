using System.Collections.Generic;
using OneRender.Image;
using OneRender.Interaction;
using Xunit;

namespace OneRender.Tests;

/// <summary>Widths of text and inline boxes that the geometry differential on real pages found apart from the reference browser.</summary>
public class RealPageInlineTests
{
    private static Dictionary<string, ElementBox> Lay(string body)
    {
        string html = "<!DOCTYPE html><html><head><meta charset=utf-8><style>body{margin:0;font:14px sans-serif}</style></head><body>" + body + "</body></html>";
        var map = new Dictionary<string, ElementBox>();
        foreach (ElementBox b in GeometryProbe.LayOut(html, null, null, 800, 600, FontProviders.ForCurrentThread()))
        {
            map[b.Path] = b;
        }

        return map;
    }

    // A percentage of a width that shrink-wrapped text is never narrower than the text, so it does not wrap.
    [Theory]
    [InlineData("width:100%")]
    [InlineData("max-width:100%")]
    public void APercentageOfAShrinkWrappedWidthDoesNotWrapTheText(string style) =>
        Assert.Equal(16, Lay("<div style='display:inline-block'><div style='" + style + "'>Go now</div></div>")["0/1/0/0"].Height, 3);

    // HTML: an img with no source and no alternative text has no natural size; each dimension is what the page says.
    [Theory]
    [InlineData("<img>", 0, 0)]
    [InlineData("<img data-src=a.png class=lazy>", 0, 0)]
    [InlineData("<img width=100>", 100, 0)]
    [InlineData("<img alt='' width=100>", 100, 0)]
    [InlineData("<img style='display:block;height:30px'>", 0, 30)]
    [InlineData("<img width=100 height=50>", 100, 50)]
    [InlineData("<img style='min-width:30px;min-height:20px'>", 30, 20)]
    public void AnImageWithoutASourceHasNoNaturalSize(string body, double width, double height)
    {
        ElementBox box = Lay(body)["0/1/0"];
        Assert.Equal(width, box.Width, 3);
        Assert.Equal(height, box.Height, 3);
    }

    // Line breaks between ASCII characters and before small kana: the number of lines of the narrowest box that holds the text.
    [Theory]
    [InlineData("c++", 1)]
    [InlineData("a}b", 1)]
    [InlineData("a/b|c!d", 1)]
    [InlineData("a?b", 2)]
    [InlineData("-ab", 2)]
    [InlineData("a.(b", 2)]
    [InlineData("a-1", 2)]
    [InlineData("$-5", 1)]
    [InlineData("\u3072\u30FC", 2)]
    [InlineData("\u3072\u3083", 2)]
    public void TextBreaksWhereTheReferenceBrowserBreaksIt(string text, int lines) =>
        Assert.Equal(lines * 20, Lay("<div style='width:min-content;line-height:20px'>" + text + "</div>")["0/1/0"].Height, 3);

    [Fact]
    public void ARestyledImageWithoutASourceStaysSizeless()
    {
        InteractivePage page = InteractivePage.Create("<!DOCTYPE html><body style='margin:0'><img id=a>", new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 400, ViewportHeight = 300 });
        page.SetAttribute(Ix.Id(page, "a"), "style", "display:block;height:30px");
        Assert.Equal((0, 30), (page.Layout.GetBoundingClientRect(Ix.Id(page, "a")).Width, page.Layout.GetBoundingClientRect(Ix.Id(page, "a")).Height));
    }

    // HTML rendering 15.4.1, as the reference browser lays it out: an image that failed to load is replaced content only when both of its
    // dimensions are given. Otherwise it is an ordinary box, holding a 16 px icon when it has no alt attribute.
    [Theory]
    [InlineData("<img src=x width=40>", 16, 16)]
    [InlineData("<img src=x width=auto height=auto>", 16, 16)]
    [InlineData("<img src=x style='width:100%'>", 16, 16)]
    [InlineData("<img src=x width=40 height=30>", 40, 30)]
    [InlineData("<img src=x width=40 style='display:block'>", 40, 16)]
    [InlineData("<img src=x height=40 style='display:block'>", 800, 40)]
    [InlineData("<img src=x alt='' style='display:block'>", 800, 0)]
    [InlineData("<img src=x alt='' height=40 style='display:inline-block'>", 0, 40)]
    [InlineData("<img src=x alt='' width=40>", 0, 0)]
    public void ABrokenImageMissingADimensionIsAnOrdinaryBox(string body, double width, double height)
    {
        ElementBox box = Lay(body)["0/1/0"];
        Assert.Equal(width, box.Width, 3);
        Assert.Equal(height, box.Height, 3);
    }

    // CSS Text 3 section 4.1: a float does not come between white space, so the space before one at the end of a line is removed, and
    // the two around one collapse, in the shrink-to-fit width as on the line.
    [Theory]
    [InlineData("floated text <span style='float:right'>r</span>", "floated text<span style='float:right'>r</span>")]
    [InlineData("text <span style='float:right'>r</span> more", "text more<span style='float:right'>r</span>")]
    public void SpaceAroundAFloatDoesNotWidenItsContainer(string spaced, string plain) =>
        Assert.Equal(Lay("<div style='float:left'>" + plain + "</div>")["0/1/0"].Width, Lay("<div style='float:left'>" + spaced + "</div>")["0/1/0"].Width, 3);

    // Letter-spacing follows every character, the last one of a line and of an inline box included, as the reference browser spaces text.
    [Theory]
    [InlineData("<span>abc</span>")]
    [InlineData("<span>ab<b style='letter-spacing:0;font-weight:400'></b>c</span>")]
    [InlineData("<span>abc</span><i style='letter-spacing:0'></i>")]
    public void LetterSpacingFollowsTheLastCharacterToo(string body)
    {
        double plain = Lay("<div style='float:left'>" + body + "</div>")["0/1/0"].Width;
        double spaced = Lay("<div style='float:left;letter-spacing:10px'>" + body + "</div>")["0/1/0"].Width;
        Assert.Equal(30, spaced - plain, 1);
    }
}
