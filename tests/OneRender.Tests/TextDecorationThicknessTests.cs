using OneRender.Image;
using OneRender.TestSupport;
using Xunit;

namespace OneRender.Tests;

/// <summary>An underline's automatic thickness as Chrome 156 draws it with Liberation Sans: a tenth of the font size in whole px (probed at 15, 28, 30 and 32 px).</summary>
public class TextDecorationThicknessTests
{
    private static int Rows(int size, string thickness = "")
    {
        RgbaImage img = HtmlRender.ToImage(
            $"<html><body style='margin:0;font:{size}px/{size * 2}px Liberation Sans'><div style='text-decoration:underline;text-decoration-skip-ink:none{thickness}'>&nbsp;ab</div></body></html>",
            new HtmlRenderOptions { Width = 80, Height = size * 2, Fonts = FontProviders.CreateDefault() });
        int rows = 0;
        for (int y = 0; y < img.Height; y++)
        {
            // Column 1 is inside the leading no-break space, so only the line is dark there.
            if (img.Pixels[((y * img.Width) + 1) * 4] < 64)
            {
                rows++;
            }
        }

        return rows;
    }

    [Theory]
    [InlineData(15, 1)]
    [InlineData(28, 2)]
    [InlineData(30, 3)]
    [InlineData(32, 3)]
    public void AutoThicknessIsATenthOfTheFontSizeInWholePixels(int size, int rows) => Assert.Equal(rows, Rows(size));

    [Fact]
    public void AnAuthorThicknessIsKept() => Assert.Equal(5, Rows(32, ";text-decoration-thickness:5px"));
}
