using System.Numerics;
using OneRender.Image;
using OneRender.Painting;

namespace OneRender.Pdf.Tests;

/// <summary><c>filter: url(#f)</c> in PDF: the filtered content goes to a picture through a copy of its part of the display list.</summary>
public class SvgFilterPdfTests
{
    private const string Filtered = "<!DOCTYPE html><style>body{margin:0}div{position:absolute;width:30px;height:20px;background:#000}</style>"
        + "<svg width=0 height=0><filter id=f x=-1 y=-1 width=4 height=4><feOffset dx=10 dy=5 /></filter>"
        + "<filter id=r><feColorMatrix type=matrix values='0 0 0 0 1 0 0 0 0 0 0 0 0 0 0 0 0 0 1 0' /></filter></svg>"
        + "<div style='left:10px;top:10px;filter:url(#f) url(#r) blur(1px)'></div>";

    [Theory]
    [InlineData("filter:url(#f)")]
    [InlineData("filter:url(#f) url(#r)")]
    [InlineData("filter:url(#r);mask-image:linear-gradient(black,black)")]
    [InlineData("opacity:.5;transform:scale(2);filter:url(#f)")]
    public void AReferencedFilterIsWritten(string style)
    {
        string html = Filtered + "<div style='left:60px;top:60px;" + style + "'></div>";
        Assert.NotEmpty(HtmlPdf.ToPdf(html));
    }

    // The picture reaches as far as the filter moves the ink: 1 px of margin around the region, four times the box each way.
    [Fact]
    public void ThePictureCoversTheFilterRegion()
    {
        using var output = new MemoryStream();
        HtmlPdfResult result = HtmlPdf.ToPdf(Filtered.Replace(" url(#r) blur(1px)", string.Empty), output);
        Assert.Contains(result.Diagnostics, d => d.Message.Contains("244×164 px image", StringComparison.Ordinal));
    }

    [Fact]
    public void ACopyOfTheDisplayListKeepsTheFilters()
    {
        var list = new DisplayList();
        HtmlPage.Create(Filtered, new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 100, ViewportHeight = 60 }).Paint(list, null, default);
        var copy = new DisplayList();
        copy.PushTransform(ItemId.Of(uint.MaxValue, ushort.MaxValue, ushort.MaxValue), Matrix3x2.CreateTranslation(20, 10));
        DisplayListCopier.Copy(list, 0, list.Count - 1, copy, new Vector2(20, 10));
        copy.PopTransform();

        RgbaImage was = DisplayListRasterizer.Render(list, 100, 60, new RasterOptions());
        RgbaImage moved = DisplayListRasterizer.Render(copy, 120, 70, new RasterOptions());
        Assert.Contains(was.Pixels, b => b != 0);
        for (int y = 0; y < 60; y++)
        {
            Assert.True(was.Pixels.AsSpan(y * 400, 400).SequenceEqual(moved.Pixels.AsSpan(((y + 10) * 480) + 80, 400)), "row " + y);
        }
    }
}
