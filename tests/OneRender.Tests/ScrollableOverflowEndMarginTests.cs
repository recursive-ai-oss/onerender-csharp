using OneRender.Image;
using OneRender.Layout;
using Xunit;

namespace OneRender.Tests;

/// <summary>CSS Overflow 3 section 2.2: the margin box of an in-flow child is part of its scroll container's scrollable overflow.</summary>
public class ScrollableOverflowEndMarginTests
{
    [Theory]
    [InlineData(0, "width:300px;margin-right:50px", 150)]
    [InlineData(10, "width:300px;margin-right:50px", 150)]
    [InlineData(0, "width:180px;margin-right:50px", 30)]
    [InlineData(0, "width:80px;margin-right:500px", 380)]
    [InlineData(10, "width:170px;margin-right:60px", 30)]
    [InlineData(0, "width:300px;margin-right:-50px", 100)]
    public void TheEndMarginOfAChildCanBeScrolledTo(int padding, string child, double expected)
    {
        string html = $"<!DOCTYPE html><body style='margin:0'><div id=s style='overflow:auto;width:200px;height:200px;padding:{padding}px'><div style='height:50px;{child}'></div></div>";
        HtmlPage page = HtmlPage.Create(html, new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 600, ViewportHeight = 600, Scrollbars = ScrollbarMode.Hidden });
        var box = page.Boxes.PrincipalBox(page.Styled.FindBySource(page.Document.GetElementById("s").Index));
        Assert.Equal(expected, ScrollState.GetRange(page.Fragments, box).MaxX, 0.01);
    }
}
