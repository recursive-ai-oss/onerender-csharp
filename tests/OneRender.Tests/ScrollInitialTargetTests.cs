using OneRender.Image;
using OneRender.Interaction;
using RecursiveAI.OneHtml;
using Xunit;

namespace OneRender.Tests;

/// <summary>CSS Scroll Snap 2 section 3.1: a scroll container starts at its initial scroll target.</summary>
public class ScrollInitialTargetTests
{
    private static InteractivePage Page(string targetStyle) => InteractivePage.Create(
        "<!DOCTYPE html><body style='margin:0'><div id=s style='width:400px;height:400px;overflow:hidden;position:relative'><div style='width:1000px;height:1000px'></div>"
        + "<div id=t style='position:absolute;left:400px;top:400px;width:100px;height:100px;" + targetStyle + "'></div></div>",
        new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 600, ViewportHeight = 600 });

    private static (double X, double Y) Offset(InteractivePage page)
    {
        var page2 = page.Page;
        var box = page2.Boxes.PrincipalBox(page2.Styled.FindBySource(page2.Document.GetElementById("s").Index));
        return page2.Scroll.GetOffset(page2.Fragments, box);
    }

    [Theory]
    [InlineData("scroll-initial-target:nearest", 400, 400)]
    [InlineData("scroll-initial-target:nearest;scroll-snap-align:center", 250, 250)]
    [InlineData("scroll-initial-target:nearest;scroll-snap-align:end", 100, 100)]
    [InlineData("", 0, 0)]
    public void TheContainerStartsAtItsTarget(string style, double x, double y) => Assert.Equal((x, y), Offset(Page(style)));

    [Fact]
    public void APositionSetByTheHostIsKept()
    {
        InteractivePage page = Page("scroll-initial-target:nearest");
        Node s = page.Page.Document.GetElementById("s");
        page.ScrollElementTo(s, 10, 20);
        Assert.Equal((10d, 20d), Offset(page));
    }
}
