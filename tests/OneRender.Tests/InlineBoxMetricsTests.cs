using OneRender.Image;
using OneRender.Interaction;
using Xunit;

namespace OneRender.Tests;

/// <summary>The offset, client and scroll sizes of inline boxes (CSSOM View section 6), with Chrome 156's values.</summary>
public class InlineBoxMetricsTests
{
    private static InteractivePage Page(string body) =>
        InteractivePage.Create("<!doctype html><style>body{margin:0;font:14px/20px Liberation Sans}.w{width:60px}.ib{display:inline-block;width:20px;height:30px}</style>" + body,
            new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 400, ViewportHeight = 300 });

    [Theory]
    [InlineData("<div class=w><span id=a>aaaa bbbb cccc</span></div>", 31, 56)]
    [InlineData("<div class=w><span id=a style='padding:3px;border:1px solid'>aaaa bbbb cccc</span></div>", 35, 64)]
    [InlineData("<div><span id=a>aa<br>bb</span></div>", 16, 36)]
    public void TheOffsetSizeOfAnInlineCoversItsLines(string body, int width, int height)
    {
        InteractivePage p = Page(body);
        Assert.Equal(width, p.Layout.OffsetWidth(Ix.Id(p, "a")));
        Assert.Equal(height, p.Layout.OffsetHeight(Ix.Id(p, "a")));
    }

    [Theory]
    [InlineData("<span id=a>aa<span class=ib></span></span>")]
    [InlineData("<a id=a><img width=30 height=30></a>")]
    [InlineData("<span id=a>aa<br>bb</span>")]
    public void AnInlineHasNoClientOrScrollSize(string body)
    {
        InteractivePage p = Page(body);
        var a = Ix.Id(p, "a");
        Assert.Equal((0, 0, 0, 0), (p.Layout.ClientWidth(a), p.Layout.ClientHeight(a), p.Layout.ScrollWidth(a), p.Layout.ScrollHeight(a)));
    }
}
