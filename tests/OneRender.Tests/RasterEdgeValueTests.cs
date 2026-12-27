using System.Linq;
using OneRender.Image;

namespace OneRender.Tests;

/// <summary>Small pages with values at the edge of what CSS allows are drawn, in a simpler form where need be.</summary>
public class RasterEdgeValueTests
{
    [Theory]
    [InlineData("width:1e7px;height:1e7px;outline:1px dotted;border:1px dashed;border-radius:50%")]
    [InlineData("width:1e9px;height:1e9px;border:1px dashed")]
    [InlineData("width:1e6px;aspect-ratio:1/1000000;border:1px dashed;background:red")]
    public void HugeBoxesAreDrawn(string css)
    {
        RgbaImage image = HtmlRender.ToImage("<style>body{margin:0}</style><div style='" + css + "'></div>");

        Assert.Equal(800, image.Width);
    }

    [Fact]
    public void TheNearSidesOfAHugeDashedBoxAreStillDrawn()
    {
        RgbaImage image = HtmlRender.ToImage("<style>body{margin:0}</style><div style='width:1e9px;height:1e9px;border:4px dashed black'></div>");

        Assert.Equal(0, image.Pixels[((1 * image.Width) + 5) * 4]);
    }

    [Fact]
    public void DeeplyNestedGroupsAreDrawn()
    {
        RgbaImage image = HtmlRender.ToImage(string.Concat(Enumerable.Repeat("<div style='opacity:.99'>", 100)) + "<div style='width:20px;height:20px;background:black'></div>");

        Assert.True(image.Pixels[((15 * image.Width) + 15) * 4] < 200);
    }

    [Fact]
    public void AnSvgOfOverAMillionCharactersIsDrawn()
    {
        string path = "M0 0H100V100H0z" + string.Concat(Enumerable.Repeat("M0.000001 0.000001", 70_000));
        RgbaImage image = HtmlRender.ToImage("<style>body{margin:0}</style><svg width=100 height=100><path d='" + path + "'/></svg>");

        Assert.Equal(0, image.Pixels[((50 * image.Width) + 50) * 4]);
    }
}
