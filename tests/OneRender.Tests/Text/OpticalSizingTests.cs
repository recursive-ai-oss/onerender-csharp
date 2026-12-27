using System.Linq;
using OneFont;
using OneRender.Forms;
using OneRender.Style;
using OneRender.Text;
using Xunit;

namespace OneRender.Tests.Text;

/// <summary>
/// <c>font-optical-sizing: auto</c> (CSS Fonts 4 §7.2): the used <c>opsz</c> is the font size in CSS px, clamped to the font's range, unless
/// <c>font-variation-settings</c> sets it. Measured with Newsreader (SIL OFL, opsz 6 to 72).
/// </summary>
public class OpticalSizingTests
{
    private const string Serif = "variable/newsreader/newsreader-latin-opsz-normal.woff2";
    private const string Text = "mmmmnnnnoooo";

    private static FontCatalog MakeCatalog()
    {
        var resolver = new MapResolver().Add(Serif, TestFonts.Data(Serif));
        var catalog = new FontCatalog(resolver, new DefaultFontAliases());
        catalog.AddFontFace(TestFonts.Rule("N", "url(" + Serif + ") format(woff2)", ("font-weight", "200 800")));
        return catalog;
    }

    private static FontRequest Request(float size, FontVariationSettings? variations = null, bool auto = true)
    {
        Assert.True(FontCss.TryParseFamilyList("N", out FontFamilyName[] list));
        return new FontRequest(list, size, 400, FontStyleKind.Normal, 14, 100, FontSynthesis.All, null, null, variations, auto);
    }

    // The width the font's own instance gives, glyph by glyph; the text is letters with no kerning or ligature between them.
    private static double Advances(FontFace face, string text, float size)
    {
        double sum = 0;
        foreach (char c in text)
        {
            sum += face.GetAdvance(face.GetGlyphIndex(c));
        }

        return sum * size / face.UnitsPerEm;
    }

    [Theory]
    [InlineData(11f)]
    [InlineData(16f)]
    [InlineData(24f)]
    [InlineData(48f)]
    public void TheShapedInstanceIsTheFontsOwnInstanceAtTheFontSize(float size)
    {
        FontCatalog catalog = MakeCatalog();
        var shaper = new TextShaper(catalog);
        ShapedText shaped = shaper.Shape(Text, Request(size));
        FontFace used = shaped.Segments[0].Face.Face;
        FontFace baseFace = catalog.Resolve(Request(size)).PrimaryFace!.Entry.Face!;
        FontAxis opsz = baseFace.Axes.First(a => a.Tag == "opsz");
        float expected = Math.Clamp(size, opsz.Minimum, opsz.Maximum);

        Assert.Equal(expected, used.Variations.First(v => v.Tag == "opsz").Value);

        // The face the shaper chose has the advances the font gives at that axis value, and the line is as wide as their sum.
        FontFace own = baseFace.WithVariations(new FontVariation("opsz", expected), new FontVariation("wght", 400));
        Assert.Equal(own.GetAdvance(own.GetGlyphIndex('H')), used.GetAdvance(used.GetGlyphIndex('H')));
        Assert.Equal(Advances(own, Text, size), shaped.Width, 0.05);
    }

    [Fact]
    public void NoneAndVariationSettingsFollowTheSpecification()
    {
        FontCatalog catalog = MakeCatalog();
        var shaper = new TextShaper(catalog);
        float Opsz(FontRequest r) => shaper.Shape(Text, r).Segments[0].Face.Face.Variations.First(v => v.Tag == "opsz").Value;

        FontAxis axis = catalog.Resolve(Request(16)).PrimaryFace!.Entry.Face!.Axes.First(a => a.Tag == "opsz");
        Assert.Equal(axis.Default, Opsz(Request(16, auto: false)));
        Assert.Equal(30, Opsz(Request(16, new FontVariationSettings(["opsz"], [30]))));
        Assert.Equal(axis.Maximum, Opsz(Request(400)));
        Assert.Equal(axis.Minimum, Opsz(Request(2)));
    }

    [Fact]
    public void AFormFieldIsMeasuredAtTheInstanceItIsDrawnWith()
    {
        FontCatalog catalog = MakeCatalog();
        var fonts = new TextFontProvider(catalog);
        ComputedValues v = ComputedValues.Initial;
        v.FontFamily = new FontFamilyList(["N"], [false]);
        v.FontSize = 24;

        FontFace? face = FormMetrics.PrimaryFace(fonts, in v);
        Assert.NotNull(face);
        Assert.Equal(24, face!.Variations.First(x => x.Tag == "opsz").Value);
    }

    [Theory]
    [InlineData(11f)]
    [InlineData(24f)]
    public void TheSafariFieldWidthIsTwentyZerosOfTheInstanceAtTheFontSizePlusTwo(float size)
    {
        FontCatalog catalog = MakeCatalog();
        var fonts = new TextFontProvider(catalog);
        ComputedValues v = ComputedValues.Initial;
        v.FontFamily = new FontFamilyList(["N"], [false]);
        v.FontSize = size;

        FontFace baseFace = catalog.Resolve(Request(size)).PrimaryFace!.Entry.Face!;
        FontFace own = baseFace.WithVariations(new FontVariation("opsz", Math.Clamp(size, 6, 72)), new FontVariation("wght", 400));
        double zero = own.GetAdvance(own.GetGlyphIndex('0')) * size / own.UnitsPerEm;
        Assert.Equal((20 * zero) + 2, FormMetrics.TextFieldWidth(fonts, in v, 20, safari: true), 0.01);
        Assert.Equal(Math.Ceiling(20 * zero), FormMetrics.TextAreaWidth(fonts, in v, 20, scrollbar: false, safari: true), 0.01);
        // Safari's scrollbars overlay the text, so a textarea that can scroll is no wider for them.
        Assert.Equal(Math.Ceiling(20 * zero), FormMetrics.TextAreaWidth(fonts, in v, 20, scrollbar: true, safari: true), 0.01);
    }
}
