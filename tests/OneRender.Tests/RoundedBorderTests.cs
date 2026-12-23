using OneRender.Image;
using Xunit;

namespace OneRender.Tests;

/// <summary>A rounded border goes round its corners, whatever its style (CSS Backgrounds 3 section 5).</summary>
public sealed class RoundedBorderTests
{
    private static RgbaImage Render(string style) =>
        HtmlRender.ToImage("<body style='margin:0'><div style='width:80px;height:60px;" + style + "'></div>", new HtmlRenderOptions { Width = 100, Height = 100 });

    // The pixels darker than the page in the top-left corner, away from the straight parts of both sides.
    private static int InkInCorner(RgbaImage image, int radius)
    {
        int ink = 0;
        for (int y = 3; y < radius - 3; y++)
        {
            for (int x = 3; x < radius - 3; x++)
            {
                ink += image.Pixels[((y * 100) + x) * 4] < 200 || image.Pixels[(((y * 100) + x) * 4) + 1] < 200 ? 1 : 0;
            }
        }

        return ink;
    }

    [Theory]
    [InlineData("border:1px dashed #000;border-radius:16px")]
    [InlineData("border:1px dotted #000;border-radius:16px")]
    [InlineData("border:3px dashed #000;border-radius:16px")]
    [InlineData("border:2px solid;border-color:#000 #00f #090 #f00;border-radius:16px")]
    [InlineData("border-style:solid dashed dotted double;border-width:3px;border-radius:16px")]
    [InlineData("border:2px inset #888;border-radius:16px")]
    [InlineData("border-top:3px solid #000;border-radius:16px")]
    public void TheCurveIsDrawn(string style) => Assert.True(InkInCorner(Render(style), 16) > 3);

    [Theory]
    [InlineData("border-top:5px solid #c00;border-radius:24px")]
    [InlineData("border-left:5px solid #c00;border-radius:24px")]
    public void ASideThatIsNotThereLeavesNoTraceAtItsCorners(string style)
    {
        RgbaImage image = Render(style);
        // The far edge from the side that shows: below the box's middle for a top border, right of it for a left one.
        bool top = style.StartsWith("border-top", StringComparison.Ordinal);
        for (int y = top ? 35 : 0; y < 70; y++)
        {
            for (int x = top ? 0 : 45; x < 90; x++)
            {
                Assert.Equal(255, image.Pixels[(((y * 100) + x) * 4) + 1]);
            }
        }
    }
}
