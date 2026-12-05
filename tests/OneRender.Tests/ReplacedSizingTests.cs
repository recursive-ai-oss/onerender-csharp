using OneRender.Image;
using OneRender.Interaction;
using OneRender.TestSupport;
using Xunit;

namespace OneRender.Tests;

/// <summary>Sizes of replaced boxes and frames: flexed frames, stretch, size containment and an object with no resource.</summary>
public class ReplacedSizingTests
{
    private static InteractivePage Page(string css, string body) =>
        InteractivePage.Create("<!DOCTYPE html><style>" + css + "</style><body style='margin:0'>" + body, new HtmlPageOptions(FontProviders.CreateDefault()) { Scrollbars = Layout.ScrollbarMode.Hidden });

    private static Layout.Rect Box(InteractivePage p, string id) => p.Layout.GetBoundingClientRect(Ix.Id(p, id));

    [Fact]
    public void AFlexedFrameKeepsItsHeightFromTheStyle()
    {
        // The width the flex algorithm gives a frame does not scale a height the style already set (it has no ratio).
        InteractivePage p = Page("div{display:flex;width:200px}iframe{width:10px;height:20px;border:1px solid}",
            "<div><iframe id=a style='flex:5'></iframe><iframe id=b style='flex:3'></iframe></div>");
        Assert.Equal(22, Box(p, "a").Height);
        Assert.Equal(22, Box(p, "b").Height);
        Assert.Equal(200, Box(p, "a").Width + Box(p, "b").Width);
    }

    [Theory]
    [InlineData("<div style='height:0'></div><iframe id=i></iframe>")]
    [InlineData("<iframe id=i></iframe>")]
    [InlineData("<div style='height:0'></div><iframe id=i style='display:block'></iframe>")]
    public void AStretchHeightFillsTheBlockThatWrapsInlineContent(string body)
    {
        InteractivePage p = Page(".c{height:200px}iframe{box-sizing:border-box;height:stretch;width:40px;border:5px solid blue}", "<div class=c>" + body + "</div>");
        Assert.Equal(200, Box(p, "i").Height);
    }

    [Fact]
    public void SizeContainmentClampsEachAxisOnItsOwn()
    {
        InteractivePage p = Page("iframe{contain:size;float:left;border:3px solid;min-width:25px;min-height:35px;width:min-content;height:min-content}", "<iframe id=i></iframe>");
        Assert.Equal(31, Box(p, "i").Width);
        Assert.Equal(41, Box(p, "i").Height);
    }

    [Fact]
    public void AnObjectWithNoDataShowsItsFallbackContent()
    {
        InteractivePage p = Page("", "<object id=o>fallback</object>");
        Assert.True(Box(p, "o").Width < 100);
        Assert.True(Box(p, "o").Height < 30);
    }
}
