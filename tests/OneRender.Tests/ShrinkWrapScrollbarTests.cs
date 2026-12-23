using OneRender.Image;
using OneRender.Interaction;
using OneRender.TestSupport;
using Xunit;

namespace OneRender.Tests;

/// <summary>CSS Overflow 3 §3.1 with CSS 2 §10.3.7: a shrink-to-fit box that scrolls is wider by its classic scrollbar.</summary>
public class ShrinkWrapScrollbarTests
{
    [Theory]
    [InlineData("position:absolute", 115)]
    [InlineData("position:absolute;width:max-content", 115)]
    [InlineData("position:absolute;width:min-content", 115)]
    [InlineData("position:absolute;width:max-content;height:0;padding:16px", 147)]
    [InlineData("position:absolute;width:185px;padding:16px", 217)]
    [InlineData("position:absolute;width:max-content;max-width:90px", 90)]
    [InlineData("width:max-content", 115)]
    [InlineData("width:fit-content", 115)]
    [InlineData("width:max-content;float:left", 115)]
    [InlineData("float:left", 115)]
    [InlineData("display:inline-block", 115)]
    public void TheScrollbarAddsToTheWidth(string style, double width)
    {
        InteractivePage p = InteractivePage.Create("<!DOCTYPE html><style>body{margin:0}.d{overflow:hidden auto;height:30px;max-width:200px}i{display:block;width:100px;height:100px}</style><div style='position:relative;height:40px'><div class=d id=d style='" + style + "'><i></i></div></div>",
            new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 400, ViewportHeight = 300 });
        Assert.Equal(width, p.Layout.GetBoundingClientRect(p.Page.Document.GetElementById("d")).Width);
    }
}
