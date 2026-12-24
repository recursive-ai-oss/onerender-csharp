using OneRender.Image;
using OneRender.Interaction;
using Xunit;

namespace OneRender.Tests;

/// <summary>
/// An inline-block takes the baseline of a flex or grid container inside it from the container (Box Alignment 3 section 9.1), not from the
/// lines within. The expected positions of the text beside it are Chrome 156's.
/// </summary>
public class InlineBlockContainerBaselineTests
{
    [Theory]
    [InlineData("<div class=f><div>a</div><div class=big>B</div></div>", 2)]
    [InlineData("<div class=f><div>a<br>b</div></div>", 2)]
    [InlineData("<div><div class=f><div class=ic></div><div>a</div></div></div>", 31)]
    [InlineData("<div class=g><div class=ic></div><div>a</div></div>", 31)]
    [InlineData("<div class=f style=flex-direction:column><div class=ic></div><div>a</div></div>", 31)]
    [InlineData("<div class=f style=flex-direction:row-reverse><div class=ic></div><div>a</div></div>", 2)]
    [InlineData("<div class=f style=flex-direction:row-reverse><div>a</div><div class=ic></div></div>", 31)]
    public void TheTextBesideSitsOnTheContainersBaseline(string inner, double y)
    {
        const string Css = "<!doctype html><style>body{margin:0;font:14px/20px Liberation Sans}#i{display:inline-block}.f{display:flex}.g{display:grid}"
            + ".big{font-size:30px;line-height:40px}.ic{width:10px;height:44px}</style>";
        InteractivePage p = InteractivePage.Create(Css + "<div><span id=s>x</span><div id=i>" + inner + "</div></div>",
            new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 800, ViewportHeight = 600 });
        Assert.Equal(y, p.Layout.GetBoundingClientRect(Ix.Id(p, "s")).Y);
    }
}
