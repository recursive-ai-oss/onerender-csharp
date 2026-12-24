using OneRender.Image;
using OneRender.TestSupport;
using OneRender.Text;

namespace OneRender.Tests.Text;

// A text shadow of a colour glyph is the glyph's silhouette in the shadow colour, not a faded copy of its colours.
public class ColorGlyphShadowTests
{
    private static RgbaImage Render(string style)
    {
        FontCatalog catalog = TestFonts.Defaults();
        Assert.True(catalog.AddFont(ColorFontMaker.Colr()));
        return HtmlRender.ToImage(
            "<!DOCTYPE html><html><body style=\"margin:0;font-family:ColrTest;line-height:100px;font-size:100px;" + style + "\">A</body></html>",
            new HtmlRenderOptions { Width = 240, Height = 240, Fonts = new TextFontProvider(catalog) });
    }

    private static (int R, int G, int B, int A) Px(RgbaImage img, int x, int y)
    {
        int o = ((y * img.Width) + x) * 4;
        return (img.Pixels[o], img.Pixels[o + 1], img.Pixels[o + 2], img.Pixels[o + 3]);
    }

    [Fact]
    public void TheShadowIsTheSilhouetteInTheShadowColour()
    {
        // Moved 110 px down, clear of the glyph: its blue, red and text-colour parts all become the one shadow colour.
        RgbaImage img = Render("text-shadow:0 110px 0 rgb(0,0,255)");
        foreach ((int x, int y) in new[] { (25, 140), (75, 140), (50, 180) })
        {
            (int r, int g, int b, _) = Px(img, x, y);
            Assert.True(r < 8 && g < 8 && b > 247, $"({x},{y}) is {r},{g},{b}");
        }
    }

    [Fact]
    public void ABlurredShadowIsDrawnAndSoft()
    {
        RgbaImage img = Render("text-shadow:0 110px 6px rgb(0,0,255)");
        (int r, int g, int b, _) = Px(img, 50, 180);
        Assert.True(b > 150 && r < 100 && g < 100, $"centre {r},{g},{b}");
    }

    // Each shadow of a colour glyph is several items of the display list, and no two shadows may share an id.
    [Theory]
    [InlineData("0 110px 0 rgb(0,0,255), 0 0 0 red")]
    [InlineData("0 110px 2px rgb(0,0,255), 0 0 2px red, 1px 0 0 red, 2px 0 2px red, 3px 0 0 red, 4px 0 0 red")]
    public void SeveralShadowsAreAllDrawn(string shadows)
    {
        RgbaImage img = Render("text-shadow:" + shadows);
        (int r, int g, int b, _) = Px(img, 50, 180);
        Assert.True(b > 150 && r < 100 && g < 100, $"centre {r},{g},{b}");
    }
}
