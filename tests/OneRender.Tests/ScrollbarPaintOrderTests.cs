using OneRender.Image;
using OneRender.Interaction;
using OneRender.Painting;
using Xunit;

namespace OneRender.Tests;

/// <summary>What a scroll container holds never paints over its scroll bars, whatever layer it is painted in (CSS Overflow 3 section 3).</summary>
public class ScrollbarPaintOrderTests
{
    private static byte[] Render(string scroller, string row)
    {
        string html = "<!DOCTYPE html><style>body{margin:0}#s{overflow:auto;width:100px;height:60px}#r{height:40px;width:200px;background:red}</style>"
            + $"<div id=s style='{scroller}'><div id=r style='{row}'></div><div style='height:100px'></div></div>";
        InteractivePage p = InteractivePage.Create(html, new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 160, ViewportHeight = 100 });
        var list = new RetainedDisplayList();
        p.Repaint(new Painter(), list, new PaintOptions(160, 100) { Scroll = p.Page.Scroll });
        return DisplayListRasterizer.Render(list.Current, 160, 100).Pixels;
    }

    [Theory]
    [InlineData("", "transform:translateX(3px)")]
    [InlineData("", "position:relative")]
    [InlineData("", "position:relative;z-index:5")]
    [InlineData("", "opacity:.9")]
    [InlineData("", "position:sticky;top:0")]
    [InlineData("position:relative", "position:absolute;top:0")]
    [InlineData("position:relative;z-index:1", "position:relative;z-index:5")]
    [InlineData("position:relative;z-index:1", "transform:translateX(3px)")]
    [InlineData("transform:translateX(0)", "position:fixed;top:0")]
    public void ARowStaysOffTheScrollBars(string scroller, string row)
    {
        byte[] with = Render(scroller, row), without = Render(scroller, row + ";background:transparent");
        // The two classic bars: 15 px at the right and at the bottom of the box.
        for (int y = 0; y < 60; y++)
        {
            for (int x = 0; x < 100; x++)
            {
                if (x >= 85 || y >= 45)
                {
                    int at = ((y * 160) + x) * 4;
                    Assert.True(with.AsSpan(at, 4).SequenceEqual(without.AsSpan(at, 4)), $"the row shows on a scroll bar at {x},{y}");
                }
            }
        }

        Assert.False(with.AsSpan(((10 * 160) + 40) * 4, 4).SequenceEqual(without.AsSpan(((10 * 160) + 40) * 4, 4)));
    }
}
