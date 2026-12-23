using OneRender.Image;
using OneRender.Interaction;
using OneImage;
using OneRender.TestSupport;
using Xunit;

namespace OneRender.Tests;

/// <summary>A body below the anonymous boxes of a table root still gives the canvas its background (CSS Backgrounds 3 §2.11.2).</summary>
public class TableRootBodyTests
{
    [Theory]
    [InlineData("position:absolute;left:10px;top:10px;width:20px;height:20px")]
    [InlineData("display:table-cell;width:20px;height:20px")]
    [InlineData("width:20px;height:20px")]
    public void TheBodyBackgroundCoversTheCanvas(string body)
    {
        RgbaImage image = HtmlRender.ToImage("<!DOCTYPE html><html style='display:table'><body style='margin:0;background:#ff0000;" + body + "'></body></html>",
            new HtmlRenderOptions { Width = 100, Height = 100 });
        Rgba32 p = Golden.Pixel(image, 90, 90);
        Assert.Equal((255, 0, 0), ((int)p.R, (int)p.G, (int)p.B));
    }
}
