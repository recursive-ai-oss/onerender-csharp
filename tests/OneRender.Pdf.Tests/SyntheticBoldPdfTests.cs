using OnePdf;
using OneRender.Pdf;

namespace OneRender.Pdf.Tests;

/// <summary>CSS Fonts 4 §5.2 synthetic bold in the PDF: the outline is thickened by the text render mode, the text stays as written.</summary>
public class SyntheticBoldPdfTests
{
    private static readonly byte[] Sans = File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "testdata", "fonts", "variable", "schibsted-grotesk", "schibsted-grotesk-latin-arrows-wght.woff2"));

    private static string Text(string weight)
    {
        byte[] pdf = HtmlPdf.ToPdf(
            "<!DOCTYPE html><html lang='en'><head><title>B</title><style>@font-face{font-family:F;src:url(f.woff2) format('woff2');font-weight:400}body{font:24px F}</style></head><body><p style='font-weight:" + weight + "'>Hamburgefonstiv</p></body></html>",
            new HtmlPdfOptions
            {
                BaseUrl = "http://host/",
                Resources = a => a.EndsWith("f.woff2", StringComparison.Ordinal) ? Sans : null,
                Output = new PdfOutputOptions { Profile = PdfProfile.None },
            });
        using PdfDocument doc = PdfDocument.Open(pdf);
        return doc.Pages[0].ExtractText().Text.Trim();
    }

    [Fact]
    public void ExtractedTextOfASyntheticBoldRunIsTheSourceText()
    {
        Assert.Equal("Hamburgefonstiv", Text("400"));
        Assert.Equal("Hamburgefonstiv", Text("700"));
    }
}
