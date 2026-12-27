using System.Globalization;
using System.Numerics;
using OneRender.Image;
using Xunit;

namespace OneRender.Tests;

/// <summary>A side without a width paints nothing, whatever transform the box is under (CSS Backgrounds 3 section 4).</summary>
public sealed class TransformedBorderTests
{
    private const int Size = 100;

    // A box of 44 by 44 px with borders on its left and bottom only, turned about its middle.
    private static RgbaImage Render(string style, string transform) => HtmlRender.ToImage(
        "<body style='margin:0'><div style='margin:28px;width:40px;height:40px;border-width:0 0 4px 4px;transform:" + transform + ";" + style + "'></div>",
        new HtmlRenderOptions { Width = Size, Height = Size });

    [Theory]
    [InlineData("border-style:solid", 0)]
    [InlineData("border-style:solid;border-color:#000 #000 #00f #000", 0)]
    [InlineData("border-style:dashed", 0)]
    [InlineData("border-style:dotted", 0)]
    [InlineData("border-style:double", 0)]
    [InlineData("border-style:groove;border-color:#666", 0)]
    [InlineData("border-style:inset;border-color:#666", 0)]
    [InlineData("border-style:solid;border-radius:10px", 10)]
    [InlineData("border-style:solid;border-color:#000 #000 #00f #000;border-radius:10px", 10)]
    [InlineData("border-style:dashed;border-radius:10px", 10)]
    public void OnlyTheSidesWithAWidthAreDrawn(string style, int radius)
    {
        foreach (string transform in (string[])["rotate(10deg)", "rotate(-135deg)", "skew(12deg,7deg)"])
        {
            RgbaImage image = Render(style, transform);
            Matrix3x2 local = transform.StartsWith("skew", StringComparison.Ordinal)
                ? new Matrix3x2(1, MathF.Tan(7 * MathF.PI / 180), MathF.Tan(12 * MathF.PI / 180), 1, 0, 0)
                : Matrix3x2.CreateRotation(float.Parse(transform[7..^4], CultureInfo.InvariantCulture) * MathF.PI / 180);
            Assert.True(Matrix3x2.Invert(local, out Matrix3x2 inverse));
            float reach = Math.Max(4, radius) + 1.5f;
            int ink = 0, stray = 0;
            for (int y = 0; y < Size; y++)
            {
                for (int x = 0; x < Size; x++)
                {
                    if (image.Pixels[((y * Size) + x) * 4] > 245)
                    {
                        continue;
                    }

                    ink++;
                    Vector2 p = Vector2.Transform(new Vector2(x + 0.5f - 50, y + 0.5f - 50), inverse) + new Vector2(22);
                    stray += p.X > reach && p.Y < 44 - reach ? 1 : 0;
                }
            }

            Assert.True(ink > 40, transform + " drew nothing");
            Assert.True(stray == 0, transform + " drew " + stray.ToString(CultureInfo.InvariantCulture) + " pixels away from its borders");
        }
    }

    [Theory]
    [InlineData("outline:0 solid")]
    [InlineData("columns:2;column-rule:0 solid")]
    [InlineData("border:0 dashed")]
    public void ALineOfNoWidthLeavesNothing(string style)
    {
        RgbaImage image = Render(style + ";border-style:none", "rotate(10deg)");
        for (int i = 0; i < image.Pixels.Length; i += 4)
        {
            Assert.Equal(255, image.Pixels[i]);
        }
    }
}
