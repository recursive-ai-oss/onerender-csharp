using OneRender.Image;
using OneRender.Painting;
using OneRender.Interaction;
using Xunit;

namespace OneRender.Tests;

/// <summary>The caret of an empty field is drawn over its placeholder.</summary>
public class PlaceholderCaretTests
{
    [Theory]
    [InlineData("<input id=f placeholder='\u2588\u2588'>")]
    [InlineData("<textarea id=f placeholder='\u2588\u2588'></textarea>")]
    public void TheCaretCoversThePlaceholder(string field)
    {
        InteractivePage p = Ix.Page(field, extraStyle: "#f{border:0;padding:0;margin:0;outline:none;font:20px Liberation Sans;caret-color:#f00}");
        p.Focus(Ix.Id(p, "f"), FocusReason.Script);
        p.Flush();
        var list = new RetainedDisplayList();
        p.Repaint(new Painter(), list, new PaintOptions(100, 40) { Fonts = FontProviders.CreateDefault(), Scroll = p.Page.Scroll });
        RgbaImage image = DisplayListRasterizer.Render(list.Current, 100, 40, new RasterOptions { Background = PaintColor.White });
        int at = ((10 * 100) + 0) * 4;
        Assert.Equal((255, 0, 0), (image.Pixels[at], image.Pixels[at + 1], image.Pixels[at + 2]));
    }
}
