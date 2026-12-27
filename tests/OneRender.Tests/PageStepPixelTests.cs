using OneRender.Interaction;
using RecursiveAI.OneHtml;
using Xunit;

namespace OneRender.Tests;

/// <summary>A page step by key lands on a whole device pixel.</summary>
public class PageStepPixelTests
{
    [Fact]
    public void PageDownInAScrollerOf500MovesWholePixels()
    {
        InteractivePage p = Ix.Page(
            "<div id=sc style='position:absolute;left:0;top:0;width:200px;height:500px;overflow:auto'><div style='height:5000px'></div></div>", 300, 600);
        p.HandlePointer(Ix.Down(10, 10));
        p.HandlePointer(Ix.Up(10, 10));
        p.HandleKey(Ix.Key("PageDown"));
        // 0.875 x 500 = 437.5, cut down to the device pixel as a browser's page step is.
        Assert.Equal(437, p.Layout.ScrollTop(Ix.Id(p, "sc")));
    }
}
