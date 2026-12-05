using System.Linq;
using System.Text;
using OnePdf;
using OneRender.Pdf;

namespace OneRender.Pdf.Tests;

/// <summary>Content inside a shadow tree is written in flat-tree order and tagged from the HTML semantics of its elements.</summary>
public class ShadowTreePdfTests
{
    private const string Html =
        "<!DOCTYPE html><html lang=en><head><title>Shadow</title></head><body>" +
        "<div><template shadowrootmode=closed><h1>Heading in root</h1><div><slot></slot></div><p>Closing paragraph</p></template>" +
        "<p>Slotted paragraph</p><p slot=nowhere>Orphan paragraph</p></div></body></html>";

    private static byte[] Render() =>
        HtmlPdf.ToPdf(Html, new HtmlPdfOptions { Output = new PdfOutputOptions { Profile = PdfProfile.PdfUA1, Compress = false } });

    [Fact]
    public void TextFollowsTheFlatTreeAndOmitsUnassignedNodes()
    {
        string text = string.Join(' ', Support.AllText(Render()).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        int h = text.IndexOf("Heading in root", StringComparison.Ordinal);
        int s = text.IndexOf("Slotted paragraph", StringComparison.Ordinal);
        int c = text.IndexOf("Closing paragraph", StringComparison.Ordinal);
        Assert.True(h >= 0 && h < s && s < c, text);
        Assert.DoesNotContain("Orphan", text, StringComparison.Ordinal);
    }

    [Fact]
    public void StructureTreeTagsShadowContent()
    {
        string pdf = Encoding.Latin1.GetString(Render());
        Assert.Matches(@"/H1\s*<<\s*/MCID", pdf);
        // The structure tree is in a compressed object stream; the marked content in the page stream names the same tags.
        // Two paragraphs: the slotted one and the one in the root.
        int paragraphs = System.Text.RegularExpressions.Regex.Count(pdf, @"/P\s*<<\s*/MCID");
        Assert.Equal(2, paragraphs);
    }
}
