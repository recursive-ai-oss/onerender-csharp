using System.Text;
using OneRender.Pdf;

namespace OneRender.Pdf.Tests;

/// <summary>An SVG whose paths would take far longer than the page is worth is left out; ordinary ones are drawn.</summary>
public class SvgWorkTests
{
    private static string Zigzag(int segments, int height, string attributes)
    {
        var d = new StringBuilder("M0 0");
        for (int i = 0; i < segments; i++)
        {
            d.Append('L').Append(i * 7919 % 1200).Append(' ').Append(i * 104729 % height);
        }

        return "<svg width=\"1200\" height=\"700\"><path fill=\"none\" stroke=\"black\" " + attributes + " d=\"" + d + "\"/></svg>";
    }

    [Theory]
    [InlineData(4000, 700, "", true)]
    [InlineData(1500, 700, "stroke-dasharray=\"1\"", true)]
    [InlineData(4000, 20, "", false)]
    public void WorkOverTheLimitLeavesTheSvgOut(int segments, int height, string attributes, bool leftOut)
    {
        using var output = new MemoryStream();
        HtmlPdfResult result = HtmlPdf.ToPdf(Zigzag(segments, height, attributes), output, null, TestContext.Current.CancellationToken);
        Assert.Equal(leftOut, result.Diagnostics.Any(d => d.Message.Contains("MaxSvgPathWork", StringComparison.Ordinal)));
    }

    [Fact]
    public void TheLimitIsAnOption()
    {
        using var output = new MemoryStream();
        var options = new HtmlPdfOptions { Output = new PdfOutputOptions { MaxSvgPathWork = 1000 } };
        HtmlPdfResult result = HtmlPdf.ToPdf(Zigzag(200, 700, string.Empty), output, options, TestContext.Current.CancellationToken);
        Assert.Contains(result.Diagnostics, d => d.Message.Contains("MaxSvgPathWork", StringComparison.Ordinal));
    }
}
