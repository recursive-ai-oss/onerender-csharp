using OneRender.Pdf;

namespace OneRender.Pdf.Tests;

/// <summary>text-overflow in a PDF: the text that is cut off is not drawn and not extractable, as in a browser's print output.</summary>
public class TextOverflowPdfTests
{
    private static string Text(string overflow)
    {
        byte[] pdf = HtmlPdf.ToPdf(
            "<!DOCTYPE html><html><body><div style='width:160px;overflow:hidden;white-space:nowrap;text-overflow:" + overflow +
            "'>A long meeting title that does not fit the box</div></body></html>");
        return Support.AllText(pdf);
    }

    [Fact]
    public void TheCutTextIsNotExtractedAndTheEllipsisIs()
    {
        string t = Text("ellipsis");
        Assert.Contains("A long meeting", t, StringComparison.Ordinal);
        Assert.Contains('\u2026', t);
        Assert.DoesNotContain("the box", t, StringComparison.Ordinal);
        Assert.DoesNotContain('\u2026', Text("clip"));
    }
}
