using OneRender.Image;
using OneRender.Interaction;
using OneRender.Layout;
using OneRender.Tests.Support;
using Xunit;

namespace OneRender.Tests;

/// <summary>A button of a given height centres whatever is in it, generated content included (HTML, the button element).</summary>
public class ButtonCentringTests
{
    [Fact]
    public void GeneratedContentThatFillsAButtonDoesNotOverflowIt()
    {
        InteractivePage p = InteractivePage.Create(
            "<!DOCTYPE html><style>#a{display:block;width:44px;height:44px;padding:0;border:0}#a::before{content:'';display:block;height:44px}</style>"
            + "<body style='margin:0'><div id=s style='height:44px;overflow:auto'><button id=a></button></div>",
            new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 800, ViewportHeight = 600 });
        Assert.Equal(44, p.Layout.ScrollHeight(Ix.Id(p, "s")));
    }
}
