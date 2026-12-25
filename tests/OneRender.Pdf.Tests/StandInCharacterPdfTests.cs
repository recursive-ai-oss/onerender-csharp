using OnePdf;
using OneRender.Pdf;

namespace OneRender.Pdf.Tests;

/// <summary>A character drawn with the glyph of its equivalent is still the character in the text of the PDF.</summary>
public class StandInCharacterPdfTests
{
    [Theory]
    [InlineData("USB\u2011C USB\u2010C")]
    [InlineData("USB\u2010C USB\u2011C")]
    public void ExtractedTextKeepsEachHyphenAsWritten(string text) => AssertExtracted("sans-serif", text, text);

    // Extraction reads every kind of space as U+0020, so what is checked is that each is there once, the text staying in its own font.
    [Fact]
    public void NoSpaceIsLostOrDoubledInTheExtractedText() => AssertExtracted("Caladea", "1 2\u00A03\u20074\u202F5", "1 2 3 4 5");

    private static void AssertExtracted(string family, string text, string extracted)
    {
        byte[] pdf = HtmlPdf.ToPdf("<!DOCTYPE html><html lang='en'><head><meta charset='utf-8'><title>H</title></head><body><p style='font:24px " + family + "'>" + text + "</p></body></html>");

        using PdfDocument doc = PdfDocument.Open(pdf);
        Assert.Equal(extracted, doc.Pages[0].ExtractText().Text.Trim());
    }
}
