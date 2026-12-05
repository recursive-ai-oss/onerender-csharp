using OneRender.Image;
using OneRender.Interaction;
using OneRender.TestSupport;
using Xunit;

namespace OneRender.Tests;

/// <summary>CSS Overflow 4 section 5: line-clamp, max-lines, continue and block-ellipsis.</summary>
public class LineClampTests
{
    private static InteractivePage Page(string body) =>
        InteractivePage.Create("<!DOCTYPE html><body style='margin:0;font:16px/20px serif'>" + body, new HtmlPageOptions(FontProviders.CreateDefault()) { Scrollbars = Layout.ScrollbarMode.Hidden });

    private static double Height(InteractivePage p, string id) => p.Layout.GetBoundingClientRect(Ix.Id(p, id)).Height;

    private const string Five = "Line 1<br>Line 2<br>Line 3<br>Line 4<br>Line 5";

    [Fact]
    public void AnIntegerShowsThatManyLines()
    {
        Assert.Equal(60, Height(Page($"<div id=c style='line-clamp:3'>{Five}</div>"), "c"));
    }

    [Fact]
    public void WithoutAClampTheBoxShowsAllLines()
    {
        Assert.Equal(100, Height(Page($"<div id=c>{Five}</div>"), "c"));
    }

    [Fact]
    public void AutoShowsTheLinesThatFitTheMaximumHeight()
    {
        Assert.Equal(80, Height(Page($"<div id=c style='line-clamp:auto;max-height:85px'>{Five}</div>"), "c"));
    }

    [Fact]
    public void AutoWithoutALimitShowsEverything()
    {
        Assert.Equal(100, Height(Page($"<div id=c style='line-clamp:auto'>{Five}</div>"), "c"));
    }

    [Fact]
    public void AnExactFitHasNoClampPoint()
    {
        Assert.Equal(60, Height(Page("<div id=c style='line-clamp:3'>Line 1<br>Line 2<br>Line 3</div>"), "c"));
    }

    [Fact]
    public void LinesInSeveralBlocksAreCountedTogether()
    {
        Assert.Equal(60, Height(Page("<div id=c style='line-clamp:3'><p style='margin:0'>a<br>b</p><p style='margin:0'>c<br>d</p></div>"), "c"));
    }

    [Fact]
    public void ABlockAfterTheClampPointHasNoFragment()
    {
        InteractivePage p = Page("<div style='line-clamp:1'><p id=a style='margin:0'>one</p><p id=b style='margin:0'>two</p></div>");
        Assert.True(p.Layout.GetBoundingClientRect(Ix.Id(p, "a")).Height > 0);
        Assert.Equal(0, p.Layout.GetBoundingClientRect(Ix.Id(p, "b")).Height);
    }

    [Theory]
    [InlineData("line-clamp:0")]
    [InlineData("line-clamp:-1")]
    [InlineData("line-clamp:2 3")]
    [InlineData("max-lines:0")]
    public void InvalidValuesAreDropped(string style)
    {
        Assert.Equal(100, Height(Page($"<div id=c style='continue:collapse;{style}'>{Five}</div>"), "c"));
    }

    [Fact]
    public void ContinueCollapseWithMaxLinesClamps()
    {
        Assert.Equal(40, Height(Page($"<div id=c style='continue:collapse;max-lines:2'>{Five}</div>"), "c"));
    }
}
