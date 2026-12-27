using OneRender.Interaction;
using OneRender.Layout;
using OneRender.Tests.Support;
using OneRender.Image;
using Xunit;

namespace OneRender.Tests;

/// <summary>Content is compared with its scrollport in whole px, as browsers do, so a fraction past the edge makes no scrollbar.</summary>
public class FractionalOverflowTests
{
    // Each row: the scroller's height, its content's height, whether Chrome gives it a scrollbar (the content then gets 185 of 200 px).
    [Theory]
    [InlineData(100, 100.4, false)]
    [InlineData(100, 100.5, true)]
    [InlineData(100.4, 100.8, true)]
    [InlineData(100.6, 101.2, false)]
    public void AScrollerComparesRoundedSizes(double port, double content, bool bar)
    {
        InteractivePage p = Page(FormattableString.Invariant(
            $"<div style='position:absolute;top:0.2px;width:200px;height:{port}px;overflow:auto'><div id=a style='height:{content}px'></div></div>"));
        Assert.Equal(bar ? 185 : 200, p.Layout.GetBoundingClientRect(Ix.Id(p, "a")).Width);
    }

    [Theory]
    [InlineData(0.2, 800)]
    [InlineData(0.6, 785)]
    public void TheViewportComparesRoundedSizes(double top, double width)
    {
        InteractivePage p = Page(FormattableString.Invariant($"<div id=a style='position:absolute;top:{top}px;left:0;width:100%;height:100%'></div>"));
        Assert.Equal(width, p.Layout.GetBoundingClientRect(Ix.Id(p, "a")).Width);
    }

    private static InteractivePage Page(string body) => InteractivePage.Create(
        "<!DOCTYPE html><body style='margin:0'>" + body,
        new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 800, ViewportHeight = 600 });
}
