using System.Collections.Generic;
using OneRender.Image;
using OneRender.Interaction;
using Xunit;

namespace OneRender.Tests;

/// <summary>Widths of text and inline boxes that the geometry differential on real pages found apart from the reference browser.</summary>
public class RealPageInlineTests
{
    private static Dictionary<string, ElementBox> Lay(string body)
    {
        string html = "<!DOCTYPE html><html><head><meta charset=utf-8><style>body{margin:0;font:14px sans-serif}</style></head><body>" + body + "</body></html>";
        var map = new Dictionary<string, ElementBox>();
        foreach (ElementBox b in GeometryProbe.LayOut(html, null, null, 800, 600, FontProviders.ForCurrentThread()))
        {
            map[b.Path] = b;
        }

        return map;
    }

    // A percentage of a width that shrink-wrapped text is never narrower than the text, so it does not wrap.
    [Theory]
    [InlineData("width:100%")]
    [InlineData("max-width:100%")]
    public void APercentageOfAShrinkWrappedWidthDoesNotWrapTheText(string style) =>
        Assert.Equal(16, Lay("<div style='display:inline-block'><div style='" + style + "'>Go now</div></div>")["0/1/0/0"].Height, 3);

    // HTML: an img with no source and no alternative text has no natural size; each dimension is what the page says.
    [Theory]
    [InlineData("<img>", 0, 0)]
    [InlineData("<img data-src=a.png class=lazy>", 0, 0)]
    [InlineData("<img width=100>", 100, 0)]
    [InlineData("<img alt='' width=100>", 100, 0)]
    [InlineData("<img style='display:block;height:30px'>", 0, 30)]
    [InlineData("<img width=100 height=50>", 100, 50)]
    [InlineData("<img style='min-width:30px;min-height:20px'>", 30, 20)]
    public void AnImageWithoutASourceHasNoNaturalSize(string body, double width, double height)
    {
        ElementBox box = Lay(body)["0/1/0"];
        Assert.Equal(width, box.Width, 3);
        Assert.Equal(height, box.Height, 3);
    }
}
