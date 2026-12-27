using System.Globalization;
using OneRender.Image;
using OneRender.Interaction;
using Xunit;

namespace OneRender.Tests;

/// <summary>The width and height attributes of an inline svg are presentational hints for its CSS size.</summary>
public class SvgSizeHintTests
{
    private static InteractivePage Page(string html) => InteractivePage.Create(
        html,
        new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 400, ViewportHeight = 300, Scrollbars = OneRender.Layout.ScrollbarMode.Hidden });

    [Theory]
    [InlineData("<svg id=s width=134 height=18 viewBox='0 0 134 18' style=height:24px></svg>", 134, 24)]
    [InlineData("<button style=font-size:15px><svg id=s width=1em height=1em viewBox='0 0 20 20' style=display:block></svg></button>", 15, 15)]
    [InlineData("<svg id=s width=2rem height=10 style=display:block></svg>", 32, 10)]
    [InlineData("<svg id=s width=100 height=50 viewBox='0 0 2 1' style=height:auto;width:60px></svg>", 60, 30)]
    [InlineData("<div style=zoom:2><svg id=s width=50 height=40px style=display:block></svg></div>", 50, 40)]
    [InlineData("<div style=zoom:2;font-size:10px><svg id=s width=3em height=2rem style=display:block></svg></div>", 30, 32)]
    public void AttributesSizeTheBox(string html, double width, double height)
    {
        InteractivePage p = Page("<!doctype html>" + html);
        OneRender.Tree.StyledNode n = p.Page.Styled.FindBySource(p.Page.Document.GetElementById("s").Index);
        Assert.Equal(width.ToString(CultureInfo.InvariantCulture) + "px", p.Layout.GetResolvedValue(n, "width"));
        Assert.Equal(height.ToString(CultureInfo.InvariantCulture) + "px", p.Layout.GetResolvedValue(n, "height"));
    }
}
