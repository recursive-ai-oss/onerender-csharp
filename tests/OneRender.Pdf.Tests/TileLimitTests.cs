using OneRender.Painting;
using OneRender.Pdf;

namespace OneRender.Pdf.Tests;

/// <summary>A few bytes of CSS can ask for billions of tiles; the output stays bounded and says what it simplified.</summary>
public class TileLimitTests
{
    private const string Png = "data:image/png;base64,iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8DwHwAFBQIAX8jx0gAAAABJRU5ErkJggg==";

    [Theory]
    [InlineData("background-image:linear-gradient(red,blue);background-size:0.01px 0.01px", "average colour")]
    [InlineData("background:red;mask-image:linear-gradient(red,blue);mask-size:0.01px 0.01px", "average colour")]
    [InlineData("background-image:url(PNG);background-size:0.01px 0.01px", "stretched")]
    [InlineData("background-image:url(PNG);background-size:2px 2px", "image tiles")]
    [InlineData("border:1px solid;border-image:linear-gradient(red,blue) 49.9999% fill / 0.01px round", "border-image")]
    public void ManyTilesEndWithADiagnostic(string css, string said)
    {
        string html = "<div style=\"width:100000px;height:100000px;" + css.Replace("PNG", Png, StringComparison.Ordinal) + "\"></div>";
        using var output = new MemoryStream();
        HtmlPdfResult result = HtmlPdf.ToPdf(html, output, null, TestContext.Current.CancellationToken);
        Assert.Contains(result.Diagnostics, d => d.Message.Contains(said, StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("<style>@page{size:1px}</style><p>hello")]
    [InlineData("<style>p{letter-spacing:1e7px}</style><p>hello world</p>")]
    public void ExtremeValuesDoNotThrow(string html) => Assert.NotEmpty(HtmlPdf.ToPdf(html, cancellationToken: TestContext.Current.CancellationToken));
}
