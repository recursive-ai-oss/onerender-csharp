using System.Buffers.Binary;
using System.Text;
using System.Text.RegularExpressions;
using OnePdf;
using OneRender.Pdf;

namespace OneRender.Pdf.Tests;

/// <summary>A variable font reaches the PDF as the instance the page asked for: each instance is its own embedded font program.</summary>
public class VariableFontPdfTests
{
    private static readonly byte[] Sans = File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "testdata", "fonts", "variable", "schibsted-grotesk", "schibsted-grotesk-latin-arrows-wght.woff2"));

    private const string Head = "<!DOCTYPE html><html lang='en'><head><title>V</title><style>@font-face{font-family:V;src:url(v.woff2) format('woff2');font-weight:400 900}body{font-family:V;font-size:24px}p{margin:4px}</style></head><body>";

    private static byte[] Make(string body, out HtmlPdfResult result)
    {
        using var ms = new MemoryStream();
        result = HtmlPdf.ToPdf(Head + body + "</body></html>", ms, new HtmlPdfOptions
        {
            BaseUrl = "http://host/",
            Resources = a => a.EndsWith("v.woff2", StringComparison.Ordinal) ? Sans : null,
            Output = new PdfOutputOptions { LeaveOpen = true, Profile = PdfProfile.None },
        });
        return ms.ToArray();
    }

    // The embedded font programs and the glyph widths the page declares for each (/W of the CID font, in 1/1000 em).
    private static List<(byte[] Program, double WidthSum)> Embedded(byte[] pdf)
    {
        using PdfDocument doc = PdfDocument.Open(pdf);
        var found = new List<(byte[], double)>();
        foreach (PdfPage page in doc.Pages)
        {
            if (page.Resources.GetDictionary("Font") is not { } fonts)
            {
                continue;
            }

            foreach (KeyValuePair<string, PdfObject> kv in fonts.Entries)
            {
                PdfDictionary? font = fonts.GetDictionary(kv.Key);
                PdfDictionary? cid = font?.GetArray("DescendantFonts")?[0] as PdfDictionary ?? font;
                if (cid?.GetDictionary("FontDescriptor")?.GetStream("FontFile2") is not { } file)
                {
                    continue;
                }

                double sum = 0;
                if (cid.GetArray("W") is { } w)
                {
                    for (int k = 0; k < w.Count; k++)
                    {
                        if (w[k] is PdfArray run)
                        {
                            for (int m = 0; m < run.Count; m++)
                            {
                                sum += run.GetDouble(m);
                            }
                        }
                    }
                }

                found.Add((file.GetDecodedBytes().ToArray(), sum));
            }
        }

        return found;
    }

    private static bool HasTable(byte[] sfnt, string tag) => Encoding.Latin1.GetString(sfnt, 12, Math.Min(sfnt.Length - 12, BinaryPrimitives.ReadUInt16BigEndian(sfnt.AsSpan(4)) * 16)).Contains(tag, StringComparison.Ordinal);

    [Fact]
    public void EachWeightIsItsOwnFontProgramAndTheTextReadsBack()
    {
        byte[] pdf = Make("<p style='font-weight:400'>Hamburgefonstiv</p><p style='font-weight:900'>Hamburgefonstiv</p><p style='font-weight:900'>Hamburgefonstiv again</p>", out HtmlPdfResult r);
        Assert.DoesNotContain(r.Diagnostics, d => d.Message.Contains("font", StringComparison.OrdinalIgnoreCase));
        var programs = Embedded(pdf);
        Assert.Equal(2, programs.Count);
        Assert.NotEqual(programs[0].Program, programs[1].Program);
        Assert.All(programs, p => Assert.False(HasTable(p.Program, "fvar") || HasTable(p.Program, "gvar"), "a PDF font program is a static instance"));
        string text = Support.AllText(pdf);
        Assert.Contains("Hamburgefonstiv", text);
        Assert.Contains("Hamburgefonstiv again", text);
    }

    [Fact]
    public void TheHeavierInstanceReachesThePdfWithItsOwnAdvances()
    {
        var light = Assert.Single(Embedded(Make("<p style='font-weight:400'>Hamburgefonstiv</p>", out _)));
        var heavy = Assert.Single(Embedded(Make("<p style='font-weight:900'>Hamburgefonstiv</p>", out _)));
        Assert.True(heavy.WidthSum > light.WidthSum + 100, "the 900 instance's widths are written: " + light.WidthSum + " vs " + heavy.WidthSum);
        Assert.Equal(Support.AllText(Make("<p style='font-weight:400'>Hamburgefonstiv</p>", out _)), Support.AllText(Make("<p style='font-weight:900'>Hamburgefonstiv</p>", out _)));
    }

    [Fact]
    public void TheBuiltFontFileIsTheInstanceGlyphForGlyph()
    {
        var resolver = new Resolver(Sans);
        var catalog = new OneRender.Text.FontCatalog(resolver);
        catalog.AddFontFace(OneRender.Text.FontFaceRule.Create(
            [new("font-family", "V"), new("src", "url(v.woff2) format('woff2')"), new("font-weight", "400 900")], "http://host/")!);
        var shaper = new OneRender.Text.TextShaper(catalog);
        Assert.True(OneRender.Text.FontCss.TryParseFamilyList("V", out OneRender.Text.FontFamilyName[] names));
        OneFont.FontFace instance = shaper.Shape("Hamburgefonstiv", new OneRender.Text.FontRequest(names, 30, 900)).Segments[0].Face.Face;
        Assert.True(instance.IsVariable);

        byte[]? file = SfntBuilder.Build(instance);
        Assert.NotNull(file);
        OneFont.FontFace built = OneFont.FontFace.Load(file!);
        Assert.False(built.IsVariable);
        Assert.Equal(instance.GlyphCount, built.GlyphCount);
        for (int g = 0; g < instance.GlyphCount; g++)
        {
            Assert.Equal(instance.GetAdvance(g), built.GetAdvance(g));
            OneFont.GlyphOutline a = instance.GetOutline(g), b = built.GetOutline(g);
            Assert.Equal(a.IsEmpty, b.IsEmpty);
            if (!a.IsEmpty)
            {
                (float x0, float y0, float x1, float y1) = a.TightBox();
                (float bx0, float by0, float bx1, float by1) = b.TightBox();
                Assert.True(Math.Abs(x0 - bx0) <= 1 && Math.Abs(y0 - by0) <= 1 && Math.Abs(x1 - bx1) <= 1 && Math.Abs(y1 - by1) <= 1, "glyph " + g);
            }
        }
    }

    private sealed class Resolver(byte[] font) : OneRender.Text.IFontResourceResolver
    {
        public byte[]? LoadFont(string url, string? baseUrl) => font;
    }
}
