using OnePdf;

namespace OneRender.Pdf.Tests;

/// <summary>Structure of list markers and table header scopes in tagged output (ISO 32000-2 14.8.4.3.3, ISO 14289-1 7.5), and reading order of right-to-left text.</summary>
public class TaggedListAndTableTests
{
    private static List<PdfDictionary> Elements(byte[] pdf, PdfDocument doc)
    {
        var found = new List<PdfDictionary>();
        var stack = new Stack<PdfObject>();
        if (doc.StructureTreeRoot?.Get("K") is { } root)
        {
            stack.Push(root);
        }

        while (stack.Count > 0)
        {
            PdfObject o = stack.Pop();
            if (o is PdfArray arr)
            {
                for (int i = arr.Count - 1; i >= 0; i--)
                {
                    if (arr[i] is { } item)
                    {
                        stack.Push(item);
                    }
                }
            }
            else if (o is PdfDictionary d)
            {
                if (d.GetName("S") is not null)
                {
                    found.Add(d);
                }

                if (d.Get("K") is { } kids)
                {
                    stack.Push(kids);
                }
            }
        }

        _ = pdf;
        return found;
    }

    [Fact]
    public void EveryListMarkerIsALabel()
    {
        byte[] pdf = HtmlPdf.ToPdf("<ul><li>bullet</li></ul><ol><li>numbered</li><li>second</li></ol><ul style=\"list-style:square\"><li>sq</li></ul>");
        using PdfDocument doc = PdfDocument.Open(pdf);
        List<string> types = Elements(pdf, doc).Select(d => d.GetName("S")!).Where(s => s is "LI" or "Lbl").ToList();
        Assert.Equal("LI Lbl LI Lbl LI Lbl LI Lbl", string.Join(" ", types));
    }

    [Fact]
    public void HeaderCellScopeFollowsTheAttribute()
    {
        byte[] pdf = HtmlPdf.ToPdf("<table><tr><th scope=\"col\">H</th><th scope=\"row\">R</th></tr><tr><td>a</td><td>b</td></tr></table>");
        using PdfDocument doc = PdfDocument.Open(pdf);
        List<string?> scopes = Elements(pdf, doc).Where(d => d.GetName("S") == "TH").Select(d => (d.Get("A") as PdfDictionary)?.GetName("Scope")).ToList();
        Assert.Equal(["Column", "Row"], scopes);
    }

    [Fact]
    public void RightToLeftTextExtractsInLogicalOrder()
    {
        byte[] pdf = HtmlPdf.ToPdf("<p dir=\"rtl\" style=\"font-family:'Liberation Sans'\">\u05e9\u05dc\u05d5\u05dd</p>");
        using PdfDocument doc = PdfDocument.Open(pdf);
        string text = string.Concat(doc.Pages.Select(p => p.ExtractText().Text)).Trim();
        Assert.Contains("\u05e9\u05dc\u05d5\u05dd", text);
    }
}
