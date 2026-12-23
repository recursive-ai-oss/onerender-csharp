using OneRender.Interaction;
using OneRender.Layout;
using OneRender.Tests.Support;
using OneRender.Image;
using Xunit;

namespace OneRender.Tests;

/// <summary>A scrollbar takes room beside the content of a shrink-to-fit box, positioned ones too.</summary>
public class AbsoluteScrollbarWidthTests
{
    [Theory]
    [InlineData("height:0")]
    [InlineData("max-height:100px")]
    public void AnAbsoluteBoxGrowsByItsVerticalScrollbar(string height)
    {
        InteractivePage p = InteractivePage.Create(
            "<!DOCTYPE html><body style='margin:0'><div id=a style='position:absolute;overflow:hidden auto;padding:16px;" + height + "'><div id=b style='width:150px;height:300px'></div></div>",
            new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 800, ViewportHeight = 600 });
        Assert.Equal(197, p.Layout.GetBoundingClientRect(Ix.Id(p, "a")).Width);
        Assert.Equal(150, p.Layout.GetBoundingClientRect(Ix.Id(p, "b")).Width);
    }

    [Theory]
    [InlineData("width:max-content")]
    [InlineData("width:min-content")]
    [InlineData("width:fit-content")]
    [InlineData("width:max-content;position:absolute")]
    [InlineData("max-width:max-content")]
    [InlineData("width:10px;min-width:max-content")]
    public void AContentSizedScrollerHoldsItsScrollbar(string width)
    {
        string scroller = "<div id=a style='overflow-y:auto;height:40px;" + width + "'><div style='width:150px;height:300px'></div></div>";
        InteractivePage p = InteractivePage.Create(
            "<!DOCTYPE html><body style='margin:0'>" + scroller + "<div id=o style='width:max-content'>" + scroller.Replace("id=a", "id=i") + "</div>",
            new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 800, ViewportHeight = 600 });
        Assert.Equal(165, p.Layout.GetBoundingClientRect(Ix.Id(p, "a")).Width);
        Assert.Equal(165, p.Layout.GetBoundingClientRect(Ix.Id(p, "i")).Width);
        if (!width.Contains("absolute"))
        {
            Assert.Equal(165, p.Layout.GetBoundingClientRect(Ix.Id(p, "o")).Width);
        }
    }

    // Flex and grid items: their padding already counts the scrollbar, so it is held once.
    [Theory]
    [InlineData("display:flex")]
    [InlineData("display:grid;justify-content:start")]
    public void AContentSizedScrollingItemHoldsItsScrollbarOnce(string container)
    {
        InteractivePage p = InteractivePage.Create(
            "<!DOCTYPE html><body style='margin:0'><div style='" + container + "'><div id=a style='overflow-y:scroll;height:40px;min-width:min-content'><div style='width:150px'></div></div></div>",
            new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 800, ViewportHeight = 600 });
        Assert.Equal(165, p.Layout.GetBoundingClientRect(Ix.Id(p, "a")).Width);
    }
}
