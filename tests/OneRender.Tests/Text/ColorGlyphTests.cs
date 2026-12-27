using System.Linq;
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

    // The source is a green box, the backdrop a yellow box under its left half: what shows on each side tells the operator.
    [Theory]
    [InlineData(0, "white", "white")] // clear
    [InlineData(1, "green", "green")] // src
    [InlineData(2, "yellow", "white")] // dest
    [InlineData(3, "green", "green")] // src-over
    [InlineData(4, "yellow", "green")] // dest-over
    [InlineData(5, "green", "white")] // src-in
    [InlineData(6, "yellow", "white")] // dest-in
    [InlineData(7, "white", "green")] // src-out
    [InlineData(8, "white", "white")] // dest-out
    [InlineData(9, "green", "white")] // src-atop
    [InlineData(10, "yellow", "green")] // dest-atop
    [InlineData(11, "white", "green")] // xor
    public void Version1CompositeOperatorsKeepTheirShareOfEachSide(int mode, string left, string right)
    {
        static (int, int, int) Colour(string name) => name == "green" ? (0, 160, 0) : name == "yellow" ? (255, 220, 0) : (255, 255, 255);

        RgbaImage img = Render(ColorFontMaker.Colr(mode), "E");

        Assert.Equal(Colour(left), Px(img, 25, 30));
        Assert.Equal(Colour(right), Px(img, 75, 30));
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

    // A host that draws a colour glyph itself asks for its picture: it must be the pixels page text paints for the same glyph at the same size.
    // The test font's A is version 0 layers (palette colours and the text colour), B to E version 1 graphs (gradients, a transform, compositing).
    [Theory]
    [InlineData('A', 100)]
    [InlineData('B', 100)]
    [InlineData('C', 100)]
    [InlineData('D', 100)]
    [InlineData('E', 100)]
    [InlineData('B', 37)]
    [InlineData('A', 23)]
    public void ARasterizedColrGlyphMatchesPageText(char glyph, int size)
    {
        byte[] font = ColorFontMaker.Colr();
        OneFont.FontFace face = OneFont.FontFace.Load(font);
        int id = 5 + (glyph - 'A');
        var green = new OneRender.Painting.PaintColor(0f, 128 / 255f, 0f, 1f);
        ColorGlyphPicture? pic = ColorGlyphBitmaps.TryRasterize(face, id, size, green);
        Assert.NotNull(pic);

        RgbaImage page = Render(font, glyph.ToString(), "font-size:" + size + "px;color:rgb(0,128,0)", 140, 120);
        // The line box is 100 px tall; find the baseline row the page used by trying each (the picture itself is placed on whole pixels).
        int px = (int)Math.Round(pic!.LeftEm * size);
        double best = double.MaxValue;
        int bestBaseline = -1;
        for (int baseline = 0; baseline < 120; baseline++)
        {
            double d = Difference(page, pic, px, baseline - (int)Math.Round(pic.TopEm * size));
            if (d < best)
            {
                best = d;
                bestBaseline = baseline;
            }
        }

        Assert.True(best < 1.0, $"mean difference {best:F3} at baseline {bestBaseline}");
        // Something is drawn: the picture is not blank.
        Assert.Contains(Enumerable.Range(0, pic.Image.Width * pic.Image.Height), i => pic.Image.Pixels[(i * 4) + 3] > 0);
    }

    private static double Difference(RgbaImage page, ColorGlyphPicture pic, int x0, int y0)
    {
        double sum = 0;
        for (int y = 0; y < page.Height; y++)
        {
            for (int x = 0; x < page.Width; x++)
            {
                int o = ((y * page.Width) + x) * 4;
                double r = 255, g = 255, b = 255;
                int sx = x - x0, sy = y - y0;
                if (sx >= 0 && sy >= 0 && sx < pic.Image.Width && sy < pic.Image.Height)
                {
                    int q = ((sy * pic.Image.Width) + sx) * 4;
                    double a = pic.Image.Pixels[q + 3] / 255.0;
                    r = (pic.Image.Pixels[q] * a) + (255 * (1 - a));
                    g = (pic.Image.Pixels[q + 1] * a) + (255 * (1 - a));
                    b = (pic.Image.Pixels[q + 2] * a) + (255 * (1 - a));
                }

                sum += Math.Abs(page.Pixels[o] - r) + Math.Abs(page.Pixels[o + 1] - g) + Math.Abs(page.Pixels[o + 2] - b);
            }
        }

        return sum / (page.Width * page.Height * 3);
    }

    [Fact]
    public void AFaceWithoutColourDataForTheGlyphGivesNoColrPicture()
    {
        OneFont.FontFace face = OneFont.FontFace.Load(ColorFontMaker.Colr());
        Assert.Null(ColorGlyphBitmaps.TryRasterize(face, 10, 50, OneRender.Painting.PaintColor.Black)); // F: a plain box
        Assert.Null(ColorGlyphBitmaps.TryRasterize(face, 5, 0, OneRender.Painting.PaintColor.Black));
        Assert.NotNull(ColorGlyphBitmaps.TryRasterize(face, 5, 50, OneRender.Painting.PaintColor.Black, paletteIndex: 99)); // an unknown palette is the default one
    }
}
