using OneRender.Image;
using OneRender.Interaction;
using OneRender.Painting;
using OneRender.TestSupport;
using Xunit;

namespace OneRender.Tests;

/// <summary>Filter Effects 1 §15.1: a displacement map fed a tainted map passes its input through.</summary>
public class SvgFilterTaintTests
{
    private static (int R, int G) Centre(string primitives)
    {
        string svg = "<svg width=100 height=100 style='display:block'><filter id=f color-interpolation-filters=sRGB>" + primitives +
            "</filter><rect width=100 height=100 fill='#f00'/><rect width=100 height=100 fill='#008000' filter='url(#f)'/></svg>";
        InteractivePage page = InteractivePage.Create("<!DOCTYPE html><html><body style='margin:0'>" + svg + "</body></html>",
            new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 100, ViewportHeight = 100, Scrollbars = OneRender.Layout.ScrollbarMode.Hidden });
        var list = new RetainedDisplayList();
        var options = new PaintOptions(100, 100) { Fonts = FontProviders.CreateDefault(), Scroll = page.Page.Scroll };
        page.Repaint(new Painter(), list, in options);
        RgbaImage img = DisplayListRasterizer.Render(list.Current, 100, 100, new RasterOptions());
        int i = (50 * img.Width + 75) * 4;
        return (img.Pixels[i], img.Pixels[i + 1]);
    }

    private const string Displace = "<feDisplacementMap in=SourceGraphic xChannelSelector=G yChannelSelector=B scale=100 />";

    [Theory]
    [InlineData("<feFlood flood-color=currentcolor style='color:#0f8'/>")]
    [InlineData("<feFlood style='color:#0f8; flood-color:color-mix(in srgb, currentcolor 99%, black)'/><feOffset/>")]
    [InlineData("<feFlood result=a flood-color=currentColor color='#0f8'/><feMerge><feMergeNode in=a /></feMerge>")]
    public void ATaintedMapLeavesTheInputWhereItIs(string map) => Assert.Equal((0, 128), Centre(map + Displace));

    [Fact]
    public void AMapOfAPlainColourStillDisplaces() =>
        // Green 1 moves the sample 50 px to the right, so the right half samples outside the shape and shows what is behind.
        Assert.Equal((255, 0), Centre("<feFlood flood-color='#0f8'/>" + Displace));
}
