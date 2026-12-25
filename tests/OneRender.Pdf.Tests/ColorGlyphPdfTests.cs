using System.Text;
using System.Text.RegularExpressions;
using OnePdf;
using OneRender.Image;
using OneRender.TestSupport;
using OneRender.Text;

namespace OneRender.Pdf.Tests;

// Colour glyphs in PDF: COLR as vector paths, fills and shadings; sbix and SVG glyphs as pictures; the text stays extractable.
public class ColorGlyphPdfTests
{
    private static byte[] Pdf(byte[] font, string family, string glyph, out string content)
    {
        TextFontProvider fonts = FontProviders.CreateDefault();
        Assert.True(fonts.Catalog.AddFont(font));
        byte[] pdf = HtmlPdf.ToPdf(
            "<p style=\"font:80px '" + family + "';margin:0\">" + glyph + "</p>",
            new HtmlPdfOptions { Fonts = fonts, Output = new PdfOutputOptions { Profile = PdfProfile.None } });
        using PdfDocument doc = PdfDocument.Open(pdf);
        var sb = new StringBuilder();
        foreach (PdfPage page in doc.Pages)
        {
            foreach (PdfStream s in page.ContentStreams)
            {
                sb.Append(Encoding.Latin1.GetString(s.GetDecodedBytes().Span)).Append('\n');
            }
        }

        content = sb.ToString();
        return pdf;
    }

    [Fact]
    public void Version0LayersAreVectorFillsInPaletteColours()
    {
        byte[] pdf = Pdf(ColorFontMaker.Colr(), "ColrTest", "A", out string content);
        Assert.Matches(new Regex(@"(^|\s)0 0 1 rg", RegexOptions.Multiline), content); // the blue layer
        Assert.Matches(new Regex(@"(^|\s)1 0 0 rg", RegexOptions.Multiline), content); // the red layer
        Assert.Contains("A", Support.AllText(pdf), StringComparison.Ordinal);
    }

    [Fact]
    public void Version1GradientIsAShading()
    {
        byte[] pdf = Pdf(ColorFontMaker.Colr(), "ColrTest", "B", out string content);
        Assert.Matches(new Regex(@"(\bsh\b|/Pattern cs)"), content);
        Assert.Contains("B", Support.AllText(pdf), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(5, @"\bgs\b")] // src-in is a soft mask over the vector fill
    [InlineData(7, @"\bDo\b")] // src-out has no vector form: the glyph's composite is a picture
    [InlineData(11, @"\bDo\b")]
    public void Version1CompositeByAlphaIsMaskedAndItsTextStays(int mode, string operation)
    {
        byte[] pdf = Pdf(ColorFontMaker.Colr(mode), "ColrTest", "E", out string content);
        Assert.Matches(new Regex(operation), content);
        Assert.Contains("E", Support.AllText(pdf), StringComparison.Ordinal);
    }

    [Fact]
    public void SbixGlyphIsAPictureAndItsTextStays()
    {
        byte[] pdf = Pdf(ColorFontMaker.Sbix(), "SbixTest", "A", out string content);
        Assert.Matches(new Regex(@"\bDo\b"), content);
        Assert.Contains("A", Support.AllText(pdf), StringComparison.Ordinal);
    }

    [Fact]
    public void SvgGlyphIsAPictureAndItsTextStays()
    {
        byte[] pdf = Pdf(ColorFontMaker.Svg(true), "SvgTest", "A", out string content);
        Assert.Matches(new Regex(@"\bDo\b"), content);
        Assert.Contains("A", Support.AllText(pdf), StringComparison.Ordinal);
    }
}
