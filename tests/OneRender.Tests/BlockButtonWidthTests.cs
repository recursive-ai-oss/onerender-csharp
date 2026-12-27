using OneRender.Image;
using OneRender.Interaction;
using OneRender.Layout;
using OneRender.Tests.Support;
using Xunit;

namespace OneRender.Tests;

/// <summary>A button displayed as a block is as wide as its content (HTML, the button element).</summary>
public class BlockButtonWidthTests
{
    [Theory]
    [InlineData("<button id=a style='display:block;margin:0 auto'><div style='width:100px'></div></button>")]
    [InlineData("<button id=a style='display:block;margin:0 auto;appearance:none'><div style='width:100px'></div></button>")]
    [InlineData("<input id=a type=button style='display:block;margin:0 auto;width:auto;min-width:0' value=go>")]
    public void ItShrinksToItsContentAndAutoMarginsCentreIt(string button)
    {
        InteractivePage p = InteractivePage.Create(
            "<!DOCTYPE html><body style='margin:0'>" + button,
            new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 800, ViewportHeight = 600 });
        var r = p.Layout.GetBoundingClientRect(Ix.Id(p, "a"));
        Assert.InRange(r.Width, 20, 150);
        Assert.Equal((800 - r.Width) / 2, r.X, 1.0);
    }
}
