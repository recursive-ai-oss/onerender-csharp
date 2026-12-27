using OneRender.Image;
using OneRender.Interaction;
using Xunit;
using System.Collections.Generic;

namespace OneRender.Tests;

/// <summary>The alt text of a broken image with a narrow box wraps below the icon and is cut at the box's edges.</summary>
public class BrokenImageAltTests
{
    private static InteractivePage Page(string style) => InteractivePage.Create(
        "<!doctype html><style>body{margin:0;font:16px/18px 'Liberation Sans'}</style><div style='display:flex;width:400px'>"
        + "<img id=i src=no.png alt='Company logo mark' style='" + style + "'><h2 style=margin:0>Heading</h2></div>",
        new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 400, ViewportHeight = 300 });

    private static string? Value(InteractivePage p, string property) => p.GetResolvedValue(p.Page.Document.GetElementById("i"), property);

    // The icon's 16px, then one 18px line for each word.
    [Theory]
    [InlineData("width:48px;align-self:flex-start", "48px", "70px")]
    [InlineData("width:48px;height:48px;flex:none", "48px", "48px")]
    public void AWordWithNoRoomBesideTheIconMovesBelowIt(string style, string width, string height)
    {
        InteractivePage p = Page(style);
        Assert.Equal(width, Value(p, "width"));
        Assert.Equal(height, Value(p, "height"));
        Assert.Equal("clip", Value(p, "overflow-x"));
        Assert.Equal("clip", Value(p, "overflow-y"));
    }

    [Fact]
    public void AWideBoxKeepsTheTextBesideTheIcon()
    {
        InteractivePage p = Page("align-self:flex-start;flex:none");
        Assert.Equal("18px", Value(p, "height"));
    }

    // The text's box has a style of its own, which a restyle of every node must give it again.
    [Fact]
    public void RestylingEveryNodeKeepsTheStylesOfTheImageAndItsText()
    {
        InteractivePage p = Page("align-self:flex-start;flex:none");
        var styled = p.Page.Styled;
        var image = styled.Root;
        Assert.False(image.IsNull);
        var before = new List<OneRender.Style.StyleId>();
        for (int i = 0; i < styled.Count; i++)
        {
            before.Add(styled.Make(i).Style);
        }

        styled.RestyleAll();
        for (int i = 0; i < styled.Count; i++)
        {
            Assert.Equal(before[i], styled.Make(i).Style);
        }
    }
}
