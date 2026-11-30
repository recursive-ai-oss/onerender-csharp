using OneRender.Pdf;

namespace OneRender.Pdf.Tests;

/// <summary>Inline svg reaches the PDF through the same display-list item the raster uses, so the page's style rules colour it there too.</summary>
public class InlineSvgStyleTests
{
    private static byte[] Pdf(string css) => HtmlPdf.ToPdf(
        "<!DOCTYPE html><html><head><style>" + css + "</style></head><body><svg width='60' height='60'><rect class='r' width='60' height='60'/></svg></body></html>");

    [Fact]
    public void ARuleThatColoursAShapeChangesThePdf()
    {
        byte[] plain = Pdf("");
        byte[] red = Pdf(".r{fill:#f00}");
        byte[] blue = Pdf(".r{fill:#00f}");
        Assert.False(plain.AsSpan().SequenceEqual(red));
        Assert.False(red.AsSpan().SequenceEqual(blue));
        Assert.True(red.AsSpan().SequenceEqual(Pdf(".r{fill:#f00}")));
    }

    [Fact]
    public void AColourInAnySyntaxIsDrawnLikeItsSrgbEquivalent()
    {
        byte[] oklch = Pdf(".r{fill:oklch(0.556 0 0)}");
        Assert.True(oklch.AsSpan().SequenceEqual(Pdf(".r{fill:#737373}")));
        Assert.False(oklch.AsSpan().SequenceEqual(Pdf("")));
    }
}
