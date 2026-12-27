using System.IO;
using System.Threading;
using OneRender.Painting;

namespace OneRender.Pdf.Tests;

/// <summary>A filtered area too large to make any picture of.</summary>
public class OversizePictureTests
{
    [Fact]
    public void ItIsLeftOutWithADiagnostic()
    {
        var list = new DisplayList();
        list.PushFilter(ItemId.Of(1, 1, 1), [new FilterOp(FilterOpKind.Blur, 2f)]);
        list.FillRect(ItemId.Of(2, 1, 1), new RectF(0, 0, 1_000_000, 1_000_000), Paint.FromColor(new PaintColor(1f, 0f, 0f, 1f)));
        list.PopFilter();
        using var output = new MemoryStream();
        using var writer = new DisplayListPdfWriter(output);

        writer.AddPage(list, PdfPageSetup.A4, TestContext.Current.CancellationToken);
        writer.Finish(TestContext.Current.CancellationToken);

        Assert.Contains(writer.Diagnostics.Items, d => d.Kind == DiagnosticKind.Unsupported);
    }
}
