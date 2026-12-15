using OneRender.Image;
using OneRender.TestSupport;
using OneRender.Text;

namespace OneRender.Tests.Text;

// A text box broken over several lines has one fragment per line; each fragment of paint-graph (COLR version 1) glyphs keeps its own list item ids.
public class ColorGlyphRunIdTests
{
    [Fact]
    public void AWrappedTextOfPaintGraphGlyphsPaintsEveryLine()
    {
        FontCatalog catalog = TestFonts.Defaults();
        Assert.True(catalog.AddFont(ColorFontMaker.Colr()));
        RgbaImage img = HtmlRender.ToImage(
            "<!DOCTYPE html><html><body style=\"margin:0;font:40px/50px ColrTest,'Liberation Sans'\"><p style=\"margin:0;width:60px\">B B B B</p></body></html>",
            new HtmlRenderOptions { Width = 300, Height = 220, Fonts = new TextFontProvider(catalog) });
        // Four lines: the page is drawn, the fourth line's glyph is painted.
        int o = ((170 * img.Width) + 20) * 4;
        Assert.True(img.Pixels[o + 3] > 0 && !(img.Pixels[o] > 250 && img.Pixels[o + 1] > 250 && img.Pixels[o + 2] > 250));
    }
}
