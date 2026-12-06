using System.Text;
using System.Text.RegularExpressions;
using OnePdf;
using OneRender.Pdf;

namespace OneRender.Pdf.Tests;

/// <summary>Corner-shaped and border-shaped boxes reach the PDF as vector paths, not pictures.</summary>
public class CornerShapePdfTests
{
    private static (string Content, string File) Make(string box)
    {
        byte[] pdf = HtmlPdf.ToPdf(
            "<!DOCTYPE html><html lang='en'><head><title>Shapes</title></head><body style='margin:0'>" + box + "</body></html>",
            new HtmlPdfOptions { Output = new PdfOutputOptions { Compress = false } });
        using PdfDocument doc = PdfDocument.Open(pdf);
        string content = string.Concat(doc.Pages[0].ContentStreams.Select(c => Encoding.Latin1.GetString(c.GetDecodedBytes().Span)));
        return (content, Encoding.Latin1.GetString(pdf));
    }

    [Fact]
    public void ACornerShapedBoxIsDrawnAsLinePaths()
    {
        (string content, string file) = Make("<div style='margin:20px;width:100px;height:100px;box-sizing:border-box;border:4px solid #00c;border-radius:30px;corner-shape:bevel;background:#c00'></div>");
        // The bevelled outline is straight chords: moves and lines, a closed fill, and no curve operators for the box.
        Assert.Matches(new Regex(@"\d+(\.\d+)? \d+(\.\d+)? m\n(\d+(\.\d+)? \d+(\.\d+)? l\n)+h"), content);
        Assert.DoesNotContain(" c\n", content);
        Assert.DoesNotContain("/Subtype /Image", file);
        Assert.DoesNotContain("/Subtype/Image", file);
    }

    [Fact]
    public void ABorderShapeIsDrawnAsPathsWithItsColors()
    {
        (string content, string file) = Make("<div style='margin:20px;width:80px;height:80px;border:10px solid #080;background:#fe0;border-shape:polygon(0 0,100% 0,50% 100%) border-box'></div>");
        // The fill of the background (#fe0) and of the stroke (#008000) are both path fills; the triangle has three vertices.
        Assert.Contains("1 0.9333 0 rg", content);
        Assert.Contains("0 0.5333 0 rg", content);
        Assert.Contains("20 20 m\n120 20 l\n70 120 l\nh\nf", content);
        Assert.Matches(new Regex(@" m\n(\S+ \S+ l\n)+h\n"), content);
        Assert.DoesNotContain("/Subtype /Image", file);
        Assert.DoesNotContain("/Subtype/Image", file);
    }
}
