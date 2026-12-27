using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using OnePdf;
using OnePdf.Text;
using OneRender.Image;
using OneRender.Pdf;

namespace OneRender.FontPackageTests;

// Hebrew and Arabic are drawn last character first. Readers put them back in order from where the glyphs are (UAX #9), so what
// matters is that each glyph says its own text and that no replacement text covers more than one cluster: a reader takes the
// characters of an /ActualText to lie left to right and would reverse them a second time.
public class RightToLeftExtractionTests
{
    private const string Hebrew = "\u05E9\u05DC\u05D5\u05DD \u05E2\u05D5\u05DC\u05DD";
    private const string Pointed = "\u05D1\u05BC\u05B0\u05E8\u05B5\u05D0\u05E9\u05C1\u05B4\u05D9\u05EA \u05D1\u05BC\u05B8\u05E8\u05B8\u05D0";
    private const string Arabic = "\u0645\u0631\u062D\u0628\u0627 \u0628\u0627\u0644\u0639\u0627\u0644\u0645";
    private const string Marked = "\u0627\u0644\u0652\u0639\u064E\u0631\u064E\u0628\u0650\u064A\u064E\u0651\u0629\u064F \u0644\u064E\u0627";

    private static readonly string s_wrapped = string.Join(' ', Enumerable.Repeat("\u05D0\u05D1\u05D2 \u05D3\u05D4\u05D5", 8));

    private static byte[] Render(string body)
    {
        AllPackages.RegisterAll();
        string html = "<!DOCTYPE html><meta charset=\"utf-8\"><title>rtl</title><body style=\"font:16px sans-serif\">" + body + "</body>";
        return HtmlPdf.ToPdf(html, new HtmlPdfOptions { Fonts = FontProviders.CreateDefault() });
    }

    // What a reader may vary: spaces, the direction controls it adds, and the order of the marks on one letter.
    private static string Letters(string s) => string.Concat(s.Normalize(NormalizationForm.FormD)
        .Where(c => CharUnicodeInfo.GetUnicodeCategory(c) is not (UnicodeCategory.NonSpacingMark or UnicodeCategory.Format or UnicodeCategory.SpaceSeparator or UnicodeCategory.Control)));

    private static string Marks(string s) => string.Concat(s.Normalize(NormalizationForm.FormD)
        .Where(c => CharUnicodeInfo.GetUnicodeCategory(c) == UnicodeCategory.NonSpacingMark).Order());

    [Theory]
    [InlineData(Hebrew)]
    [InlineData(Arabic)]
    public void GlyphsAreWrittenWhereTheyAreDrawnEachWithItsOwnText(string line)
    {
        byte[] pdf = Render("<p dir=\"rtl\">" + line + "</p>");
        using PdfDocument doc = PdfDocument.Open(pdf);
        IReadOnlyList<PdfTextGlyph> glyphs = doc.Pages[0].ExtractText().ReadGlyphs();

        Assert.All(glyphs, g => Assert.True(g.ActualText is null || Letters(g.ActualText).Length <= 1, "replacement text over more than one letter: " + g.ActualText));
        // Left to right on the page is the text backwards, a ligature keeping its own characters in order.
        string drawn = string.Concat(glyphs.OrderBy(g => g.Matrix.E).Select(g => g.ActualText ?? g.Text).Reverse());
        Assert.Equal(Letters(line), Letters(drawn));
    }

    [Theory]
    [InlineData(Pointed)]
    [InlineData(Arabic)]
    [InlineData(Marked)]
    public void OnePdfExtractsWordsWhole(string line)
    {
        using PdfDocument doc = PdfDocument.Open(Render("<p dir=\"rtl\">" + line + "</p>"));
        Assert.Equal(line.Normalize(NormalizationForm.FormD), doc.Pages[0].ExtractText().Text.Trim().Normalize(NormalizationForm.FormD));
    }

    [Theory]
    [InlineData("<p dir=\"rtl\">" + Hebrew + "</p>", Hebrew)]
    [InlineData("<p dir=\"rtl\">" + Pointed + "</p>", Pointed)]
    [InlineData("<p dir=\"rtl\">" + Arabic + "</p>", Arabic)]
    [InlineData("<p dir=\"rtl\">" + Marked + "</p>", Marked)]
    [InlineData("<table dir=\"rtl\"><tr><td>" + Arabic + "</td></tr></table>", Arabic)]
    [InlineData("<p style=\"text-align:right\">" + Hebrew + "</p>", Hebrew)]
    public void PopplerExtractsEveryLetterAndMarkInOrder(string body, string expected) => AssertPoppler(Render(body), expected);

    [Fact]
    public void PopplerExtractsWrappedRightToLeftTextInOrder() => AssertPoppler(Render("<p dir=\"rtl\" style=\"width:120px\">" + s_wrapped + "</p>"), s_wrapped);

    // Other programs are also called pdftotext and order text their own way.
    private static bool HasPoppler()
    {
        try
        {
            using Process process = Process.Start(new ProcessStartInfo("pdftotext", "-v") { RedirectStandardError = true })!;
            string version = process.StandardError.ReadToEnd();
            process.WaitForExit();
            return version.Contains("Poppler", StringComparison.Ordinal);
        }
        catch (Win32Exception)
        {
            return false;
        }
    }

    private static void AssertPoppler(byte[] pdf, string expected)
    {
        Assert.SkipUnless(HasPoppler(), "Poppler's pdftotext is not installed");
        string file = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName() + ".pdf");
        File.WriteAllBytes(file, pdf);
        try
        {
            foreach (string mode in (string[])["", "-layout"])
            {
                string text = PdfToText(mode, file);
                Assert.Equal(Letters(expected), Letters(text));
                Assert.Equal(Marks(expected), Marks(text));
            }
        }
        finally
        {
            File.Delete(file);
        }
    }

    private static string PdfToText(string mode, string file)
    {
        var start = new ProcessStartInfo("pdftotext") { RedirectStandardOutput = true, StandardOutputEncoding = Encoding.UTF8 };
        foreach (string argument in (string[])["-enc", "UTF-8", mode, file, "-"])
        {
            if (argument.Length > 0)
            {
                start.ArgumentList.Add(argument);
            }
        }

        using Process process = Process.Start(start)!;
        string text = process.StandardOutput.ReadToEnd();
        process.WaitForExit();
        Assert.Equal(0, process.ExitCode);
        return text;
    }
}
