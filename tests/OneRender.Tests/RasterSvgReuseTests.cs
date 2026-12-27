using OneRender.Image;
using OneRender.Painting;
using Xunit;

namespace OneRender.Tests;

/// <summary>The kept pixels of an inline SVG are used only for the same size and colour, and draw what a first drawing draws.</summary>
public class RasterSvgReuseTests
{
    private static RgbaImage Draw(string markup, float size, PaintColor color, float x)
    {
        var list = new DisplayList();
        list.SvgImage(new ItemId(1), new RectF(x, 3, size, size), markup, color);
        return DisplayListRasterizer.Render(list, 80, 80);
    }

    [Fact]
    public void ASecondDrawingIsTheSameAndOtherSizesAndColoursAreDrawnAnew()
    {
        // A string of its own for every fresh drawing, so that nothing is kept for it yet.
        static string Icon() => new("<svg xmlns='http://www.w3.org/2000/svg' viewBox='0 0 16 16'><circle cx='8' cy='8' r='7' fill='currentColor'/></svg>".ToCharArray());
        string kept = Icon();
        var red = new PaintColor(1, 0, 0, 1);
        var blue = new PaintColor(0, 0, 1, 1);
        foreach ((float size, PaintColor color, float x) in new[] { (16f, red, 2f), (16f, red, 2f), (16f, blue, 2f), (32f, red, 2f), (16f, red, 20.5f), (16f, blue, 2f) })
        {
            Assert.Equal(Draw(Icon(), size, color, x).Pixels, Draw(kept, size, color, x).Pixels);
        }
    }
}
