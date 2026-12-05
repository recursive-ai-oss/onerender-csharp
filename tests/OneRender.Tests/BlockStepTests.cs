using OneRender.Image;
using OneRender.Interaction;
using OneRender.TestSupport;
using Xunit;

namespace OneRender.Tests;

/// <summary>CSS Rhythm 1 section 2: block-step-size rounds the outer height of a block-level box to a multiple of the step.</summary>
public class BlockStepTests
{
    private static InteractivePage Page(string body) =>
        InteractivePage.Create("<!DOCTYPE html><body style='margin:0'>" + body, new HtmlPageOptions(FontProviders.CreateDefault()) { Scrollbars = Layout.ScrollbarMode.Hidden });

    private static Layout.Rect Box(InteractivePage p, string id) => p.Layout.GetBoundingClientRect(Ix.Id(p, id));

    [Theory]
    [InlineData("height:51px", 100)]
    [InlineData("height:0", 50)]
    [InlineData("height:50px", 50)]
    [InlineData("height:51px;block-step-round:down", 50)]
    [InlineData("height:80px;block-step-round:nearest", 100)]
    [InlineData("height:70px;block-step-round:nearest", 50)]
    public void TheOuterHeightIsRoundedToTheStep(string style, double expected)
    {
        InteractivePage p = Page($"<div id=c style='width:100px;overflow:hidden'><div id=b style='block-step-size:50px;{style}'></div></div>");
        Assert.Equal(expected, Box(p, "c").Height);
    }

    [Fact]
    public void ExtraSpaceGoesInTheMarginSplitByAlignmentAndInsideTheBoxForPaddingBox()
    {
        InteractivePage p = Page("<div style='width:100px;overflow:hidden'><div id=b style='block-step-size:100px;height:60px'></div></div>");
        Assert.Equal(20, Box(p, "b").Y);
        p = Page("<div style='width:100px;overflow:hidden'><div id=b style='block-step-size:100px;height:60px;block-step-align:start'></div></div>");
        Assert.Equal(0, Box(p, "b").Y);
        p = Page("<div style='width:100px;overflow:hidden'><div id=b style='block-step-size:100px;height:60px;block-step-insert:padding-box'></div></div>");
        Assert.Equal(100, Box(p, "b").Height);
    }

    [Fact]
    public void ABoxWithAStepIsAnIndependentFormattingContext()
    {
        InteractivePage p = Page("<div style='float:left;width:50px;height:100px'></div><div id=b style='block-step-size:1px;height:100px'></div>");
        Assert.Equal(0, Box(p, "b").Y);
        Assert.Equal(50, Box(p, "b").X);
    }

    [Fact]
    public void ABlockLevelReplacedBoxIsRoundedToo()
    {
        InteractivePage p = Page("<div id=c style='width:100px;overflow:hidden'><iframe id=b src='' frameborder=0 width=20 height=20 style='display:block;block-step-size:100px'></iframe></div>");
        Assert.Equal(100, Box(p, "c").Height);
        Assert.Equal(40, Box(p, "b").Y);
    }

    [Fact]
    public void AnEmbedThatNamesATypeKeepsItsBox()
    {
        InteractivePage p = Page("<div id=c style='width:100px;overflow:hidden'><embed id=b type='text/xml' width=20 height=20 style='display:block;block-step-size:100px'></div>");
        Assert.Equal(20, Box(p, "b").Width);
        Assert.Equal(100, Box(p, "c").Height);
    }
}
