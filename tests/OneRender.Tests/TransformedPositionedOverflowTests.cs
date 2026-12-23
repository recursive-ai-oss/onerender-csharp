using OneRender.Image;
using OneRender.Interaction;
using OneRender.Layout;
using OneRender.Tests.Support;
using Xunit;

namespace OneRender.Tests;

/// <summary>A positioned box counts in a scroller's overflow where its transform draws it (CSS Overflow 3, scrollable overflow).</summary>
public class TransformedPositionedOverflowTests
{
    [Theory]
    [InlineData("top:50%;height:50px;transform:translateY(-50%)", 70)]
    [InlineData("top:0;height:50px;transform:translateY(40px)", 90)]
    [InlineData("top:30px;height:50px", 80)]
    public void TheScrollHeightFollowsTheTransform(string style, int expected)
    {
        InteractivePage p = InteractivePage.Create(
            "<!DOCTYPE html><body style='margin:0'><div id=s style='position:relative;overflow:auto;width:200px;max-height:300px'><div style='height:70px'></div>"
            + "<div><div style='position:absolute;width:40px;" + style + "'></div></div></div>",
            new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 800, ViewportHeight = 600 });
        Assert.Equal(expected, p.Layout.ScrollHeight(Ix.Id(p, "s")));
    }
}
