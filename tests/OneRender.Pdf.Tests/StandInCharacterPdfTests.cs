using OnePdf;
using OneRender.Pdf;

namespace OneRender.Pdf.Tests;

/// <summary>A character drawn with the glyph of its equivalent is still the character in the text of the PDF.</summary>
public class StandInCharacterPdfTests
{
    [Theory]
    [InlineData("USB\u2011C USB\u2010C")]
    [InlineData("USB\u2010C USB\u2011C")]
    public void ExtractedTextKeepsEachHyphenAsWritten(string text)
    {
        byte[] pdf = HtmlPdf.ToPdf("<!DOCTYPE html><html lang='en'><head><meta charset='utf-8'><title>H</title></head><body><p style='font:24px sans-serif'>" + text + "</p></body></html>");

        using PdfDocument doc = PdfDocument.Open(pdf);
        Assert.Equal(text, doc.Pages[0].ExtractText().Text.Trim());
    }
}
