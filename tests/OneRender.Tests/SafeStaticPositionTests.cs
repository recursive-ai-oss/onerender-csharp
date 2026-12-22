using OneRender.Image;
using OneRender.Interaction;
using Xunit;

namespace OneRender.Tests;

/// <summary>Safe alignment of an absolutely positioned flex child at its static position (CSS Box Alignment 3 section 4.4).</summary>
public class SafeStaticPositionTests
{
    [Theory]
    [InlineData("row", "box div [0, 0, 70 x 70]")]
    [InlineData("column", "box div [0, 0, 70 x 70]")]
    public void AnOverflowingSafeCenteredChildStartsAtTheStartEdge(string direction, string expected)
    {
        string doc = "<!DOCTYPE html><style>body{margin:0}section{display:flex;position:relative;width:50px;height:50px;flex-direction:" + direction
            + ";justify-content:safe center}div{position:absolute;width:70px;height:70px;align-self:safe center}</style><section><div></div></section>";
        InteractivePage page = InteractivePage.Create(doc, new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 200, ViewportHeight = 200 });
        Assert.Contains(expected, page.Page.Fragments.Dump());
    }
}
