using OneRender.Image;
using OneRender.Interaction;
using OneRender.Layout;
using Xunit;

namespace OneRender.Tests;

/// <summary>A fixed box inside a positioned vertical box is laid out against the viewport, in the page's axes (CSS Position 3 section 2.1).</summary>
public class VerticalFixedBoxTests
{
    private const string Html = "<!DOCTYPE html><body style='margin:0'><div id=o style='position:OUTER;writing-mode:vertical-lr;left:0;top:0;width:500px;height:500px'>"
        + "<div id=i style='position:fixed;right:0;top:0;width:400px;height:100px'></div></div>";

    private static Rect Inner(InteractivePage p)
    {
        Assert.True(p.Page.Fragments.TryGetBorderBox(p.Page.Document.GetElementById("i"), out Rect r));
        return r;
    }

    [Theory]
    [InlineData("fixed")]
    [InlineData("absolute")]
    [InlineData("relative")]
    public void ItKeepsItsSizeAndItsPlaceAgainstTheViewport(string position)
    {
        var options = new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 800, ViewportHeight = 600 };
        Assert.Equal(new Rect(400, 0, 400, 100), Inner(InteractivePage.Create(Html.Replace("OUTER", position), options)));
    }

    [Fact]
    public void ATransformGivenAndTakenAwayLaysOutAsAFreshPageDoes()
    {
        var options = new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 800, ViewportHeight = 600 };
        string html = Html.Replace("OUTER", "absolute");
        const string Style = "position:absolute;writing-mode:vertical-lr;left:0;top:0;width:500px;height:500px";
        InteractivePage p = InteractivePage.Create(html, options);
        foreach (string extra in new[] { ";transform:translateX(0px)", "", ";filter:blur(0px)", "" })
        {
            p.SetAttribute(p.Page.Document.GetElementById("o"), "style", Style + extra);
            p.Flush();
            InteractivePage fresh = InteractivePage.Create(html.Replace(Style, Style + extra), options);
            Assert.Equal(Inner(fresh), Inner(p));
        }
    }
}
