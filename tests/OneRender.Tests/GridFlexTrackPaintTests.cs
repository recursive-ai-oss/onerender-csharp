using OneRender.Image;
using OneRender.Layout;
using OneRender.Painting;
using OneRender.TestSupport;
using OneRender.Tests.Support;

namespace OneRender.Tests;

/// <summary>Flexible tracks that sum to the grid's width paint without gaps.</summary>
public class GridFlexTrackPaintTests
{
    [Fact]
    public void NinetyNineFlexibleColumnsInAHundredPixelsLeaveNoSeam()
    {
        // CSS Grid 1 §12.7: ninety-nine 1fr tracks in 100 px are held in 1/64 px and add up to 100; each item's edges are snapped on their own, so the items
        // are contiguous and the red grid background never shows between them.
        var sb = new System.Text.StringBuilder("<!DOCTYPE html><html><body><p>Test passes if there is a filled green square.</p><div style='display:grid;grid-template-columns:");
        for (int i = 0; i < 99; i++)
        {
            sb.Append("1fr ");
        }

        sb.Append(";grid-template-rows:100px;width:100px;background:red'>");
        for (int i = 0; i < 99; i++)
        {
            sb.Append("<div style='background:green;grid-row:1/2;grid-column:" + (i + 1) + "/" + (i + 2) + "'></div>");
        }

        sb.Append("</div></body></html>");
        var page = HtmlPage.Create(sb.ToString(), new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 800, ViewportHeight = 600, Scrollbars = ScrollbarMode.Classic });
        var list = new DisplayList();
        page.Paint(list);
        RgbaImage img = DisplayListRasterizer.Render(list, 800, 600, new RasterOptions { Background = PaintColor.White });
        for (int y = 0; y < img.Height; y++)
        {
            for (int x = 0; x < img.Width; x++)
            {
                int o = ((y * img.Width) + x) * 4;
                Assert.False(img.Pixels[o] == 255 && img.Pixels[o + 1] == 0 && img.Pixels[o + 2] == 0, "the grid's background shows at " + x + "," + y);
            }
        }
    }
}
