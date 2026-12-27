using OneRender.Image;
using OneRender.Interaction;
using Xunit;

namespace OneRender.Tests;

/// <summary>A right-to-left block flow scrolls toward the left, so what overflows there is in the scroll width (CSSOM View section 6).</summary>
public class VerticalScrollSizeTests
{
    [Theory]
    [InlineData("vertical-rl")]
    [InlineData("sideways-rl")]
    [InlineData("vertical-lr")]
    public void TheScrollWidthOfAVerticalScrollerHoldsItsContent(string writingMode)
    {
        var options = new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 800, ViewportHeight = 600 };
        InteractivePage p = InteractivePage.Create("<!DOCTYPE html><div id=s style='writing-mode:" + writingMode + ";overflow:hidden;width:50px;height:50px'><div style='width:200px;height:10px'></div></div>", options);
        Assert.Equal(200, p.Layout.ScrollWidth(p.Page.Document.GetElementById("s")));
    }
}
