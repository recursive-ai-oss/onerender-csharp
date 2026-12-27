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
    [InlineData(8000, 700, "", "only its fills")]
    [InlineData(3000, 700, "stroke-dasharray=\"1\"", "drawn solid")]
    [InlineData(8000, 20, "", null)]
    public void WorkOverTheLimitSimplifiesTheSvg(int segments, int height, string attributes, string? said)
    {
        using var output = new MemoryStream();
        HtmlPdfResult result = HtmlPdf.ToPdf(Zigzag(segments, height, attributes), output, null, TestContext.Current.CancellationToken);
        string[] limits = [.. result.Diagnostics.Select(d => d.Message).Where(m => m.Contains("MaxSvgPathWork", StringComparison.Ordinal))];
        if (said is null)
        {
            Assert.Empty(limits);
        }
        else
        {
            Assert.Contains(said, Assert.Single(limits), StringComparison.Ordinal);
        }
    }

    // A chart on each page fits on each page, and one that stands on every page is drawn once.
    [Fact]
    public void EveryPageHasTheAllowanceAndARepeatedSvgIsDrawnOnce()
    {
        string charts = string.Concat(Enumerable.Range(0, 4).Select(i => "<div style='break-after:page'>" + Zigzag(300 + i, 100, string.Empty) + "</div>"));
        var options = new HtmlPdfOptions { Output = new PdfOutputOptions { MaxSvgPathWork = 200_000 } };
        using var output = new MemoryStream();
        HtmlPdfResult result = HtmlPdf.ToPdf(charts, output, options, TestContext.Current.CancellationToken);
        Assert.DoesNotContain(result.Diagnostics, d => d.Message.Contains("MaxSvgPathWork", StringComparison.Ordinal));

        string header = "<div style='position:fixed;top:0'>" + Zigzag(300, 100, string.Empty) + "</div><div style='height:5000px'></div>";
        byte[] repeated = HtmlPdf.ToPdf(header, cancellationToken: TestContext.Current.CancellationToken);
        byte[] once = HtmlPdf.ToPdf(header.Replace("5000px", "10px", StringComparison.Ordinal), cancellationToken: TestContext.Current.CancellationToken);
        Assert.True(repeated.Length < once.Length * 2, $"{repeated.Length} against {once.Length}");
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
