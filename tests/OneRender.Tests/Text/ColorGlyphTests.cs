using OneRender.Image;
using OneRender.TestSupport;
using OneRender.Text;

namespace OneRender.Tests.Text;

// Colour glyphs from fonts made for the test: COLR 0 layers with a palette and the text colour, COLR 1 gradients, transforms and compositing.
public class ColorGlyphTests
{
    private static RgbaImage Render(byte[] font, string glyph, string style = "font-size:100px", int width = 140, int height = 120)
    {
        FontCatalog catalog = TestFonts.Defaults();
        Assert.True(catalog.AddFont(font));
        return HtmlRender.ToImage(
            "<!DOCTYPE html><html><body style=\"margin:0;font-family:ColrTest,SbixTest;line-height:100px;" + style + "\">" + glyph + "</body></html>",
            new HtmlRenderOptions { Width = width, Height = height, Fonts = new TextFontProvider(catalog) });
    }

    private static (int R, int G, int B) Px(RgbaImage img, int x, int y)
    {
        int o = ((y * img.Width) + x) * 4;
        return (img.Pixels[o], img.Pixels[o + 1], img.Pixels[o + 2]);
    }

    [Fact]
    public void Version0LayersTakePaletteColoursAndTheTextColour()
    {
        RgbaImage img = Render(ColorFontMaker.Colr(), "A", "font-size:100px;color:rgb(0,128,0)");
        Assert.Equal((0, 0, 255), Px(img, 25, 30));
        Assert.Equal((255, 0, 0), Px(img, 75, 30));
        Assert.Equal((0, 128, 0), Px(img, 50, 70));
    }

    [Fact]
    public void Version1LinearGradientRunsAcrossTheGlyph()
    {
        RgbaImage img = Render(ColorFontMaker.Colr(), "B");
        (int r1, _, int b1) = Px(img, 10, 40);
        (int r2, _, int b2) = Px(img, 50, 40);
        (int r3, _, int b3) = Px(img, 90, 40);
        Assert.True(r1 < r2 && r2 < r3, $"{r1} {r2} {r3}");
        Assert.True(b1 > b2 && b2 > b3, $"{b1} {b2} {b3}");
        Assert.InRange(r2, 100, 155);
        // Outside the glyph outline nothing is drawn.
        Assert.Equal((255, 255, 255), Px(img, 50, 90));
    }

    [Fact]
    public void Version1RadialGradientGoesFromTheCentreToTheEdge()
    {
        RgbaImage img = Render(ColorFontMaker.Colr(), "C");
        (int cr, int cg, int cb) = Px(img, 50, 40);
        (int er, int eg, _) = Px(img, 92, 40);
        Assert.True(cr < 40 && cg > 140 && cb < 40, $"{cr},{cg},{cb}");
        Assert.True(er > 200 && eg > 190, $"{er},{eg}");
    }

    [Fact]
    public void Version1SweepGradientTurnsAroundItsCentre()
    {
        RgbaImage img = Render(ColorFontMaker.Colr(), "D");
        // Just above the +x axis the sweep has hardly started (blue); just below it it has nearly come round (red).
        (int r1, _, int b1) = Px(img, 85, 36);
        (int r2, _, int b2) = Px(img, 85, 44);
        Assert.True(b1 > r1, $"{r1},{b1}");
        Assert.True(r2 > b2, $"{r2},{b2}");
    }

    [Fact]
    public void Version1CompositeMultipliesTheSourceIntoTheBackdrop()
    {
        RgbaImage img = Render(ColorFontMaker.Colr(), "E");
        (int lr, int lg, int lb) = Px(img, 25, 30); // green multiplied into yellow
        (int rr, int rg, int rb) = Px(img, 75, 30); // green over nothing
        Assert.InRange(lg, 125, 150);
        Assert.True(lr < 10 && lb < 10, $"{lr},{lg},{lb}");
        Assert.InRange(rg, 150, 170);
        Assert.True(rr < 10 && rb < 10, $"{rr},{rg},{rb}");
    }

    [Fact]
    public void AGlyphWithoutColourDataTakesTheTextColour()
    {
        RgbaImage img = Render(ColorFontMaker.Colr(), "F", "font-size:100px;color:rgb(10,20,30)");
        Assert.Equal((10, 20, 30), Px(img, 50, 40));
    }

    private static (int Red, int Blue) Count(RgbaImage img)
    {
        int red = 0, blue = 0;
        for (int i = 0; i < img.Pixels.Length; i += 4)
        {
            if (img.Pixels[i] > 200 && img.Pixels[i + 1] < 60 && img.Pixels[i + 2] < 60)
            {
                red++;
            }
            else if (img.Pixels[i + 2] > 200 && img.Pixels[i] < 60 && img.Pixels[i + 1] < 60)
            {
                blue++;
            }
        }

        return (red, blue);
    }

    [Fact]
    public void SbixStrikeIsPickedBySize()
    {
        byte[] font = ColorFontMaker.Sbix();
        // 100 px text takes the 160 ppem strike (blue); 16 px text the 20 ppem strike (red), the smallest that is big enough.
        (int r1, int b1) = Count(Render(font, "A", "font-size:100px"));
        (int r2, int b2) = Count(Render(font, "A", "font-size:16px", 40, 120));
        Assert.True(b1 > 5000 && r1 == 0, $"{r1} {b1}");
        Assert.True(r2 > 150 && b2 == 0, $"{r2} {b2}");
    }

    [Fact]
    public void SbixStrikeAtDevicePixelRatioTwoUsesTheLargerStrike()
    {
        byte[] font = ColorFontMaker.Sbix();
        FontCatalog catalog = TestFonts.Defaults();
        Assert.True(catalog.AddFont(font));
        RgbaImage img = HtmlRender.ToImage(
            "<!DOCTYPE html><html><body style=\"margin:0;font:12px SbixTest\">A</body></html>",
            new HtmlRenderOptions { Width = 30, Height = 30, DevicePixelRatio = 2, Fonts = new TextFontProvider(catalog) });
        (int r, int b) = Count(img);
        Assert.True(b > 0 && r == 0, $"{r} {b}"); // 12 px at 2x is 24 device pixels per em: past the 20 ppem strike
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void SvgGlyphsDrawFromTheirDocument(bool compressed)
    {
        RgbaImage img = Render(ColorFontMaker.Svg(compressed), "A", "font-family:SvgTest;font-size:100px;color:rgb(255,0,0)");
        (int r, int b) = Count(img);
        // The box is 100 by 80 px, blue; nothing is painted in the text colour.
        Assert.InRange(b, 7000, 8300);
        Assert.Equal(0, r);
    }
}
