using OneRender.Image;
using Xunit;

namespace OneRender.Tests;

/// <summary>
/// A transformed stacking context that holds a blending group is composited in its own plane and the finished surface is transformed
/// (CSS Transforms 1 section 6, Compositing 1 section 3), so antialiased edges inside it leave no fringe of the blended source.
/// </summary>
public class LocalPlaneBlendTests
{
    private static RgbaImage Render(string body, int w = 120, int h = 120) =>
        HtmlRender.ToImage("<!DOCTYPE html><html><body style='margin:0'>" + body, new HtmlRenderOptions { Width = w, Height = h });

    private static int MaxRed(RgbaImage img, int w, int h)
    {
        int max = 0;
        for (int y = 0; y < h; y++)
        {
            for (int x = 0; x < w; x++)
            {
                max = Math.Max(max, img.Pixels[((y * img.Width) + x) * 4]);
            }
        }

        return max;
    }

    [Fact]
    public void RotatedClipWithBlendedChildHasNoFringe()
    {
        // The diamond's own background is lime, the child is red with mix-blend-mode: overlay over it. Overlay of red on lime is lime, so any
        // red in the 100x100 box is the coverage fringe c(1 - c) of blending along the antialiased diagonal edges.
        RgbaImage img = Render(
            "<style>div{width:100px;height:100px}</style>"
            + "<div style='background:lime;overflow:hidden'><div style='transform:rotate(45deg)'>"
            + "<div style='background:lime;overflow:hidden'><div style='background:red;transform:rotate(-45deg);mix-blend-mode:overlay;will-change:transform'></div></div></div></div>");
        Assert.True(MaxRed(img, 100, 100) <= 2, "red fringe " + MaxRed(img, 100, 100));
    }

    [Fact]
    public void PlaneKeepsTheContentAndTheBackdropInsideTheElement()
    {
        // The rotated element is a stacking context, so its multiply child blends with what is painted inside it (nothing) and not with
        // the red page behind: the child stays yellow.
        RgbaImage img = Render(
            "<div style='position:absolute;left:0;top:0;width:120px;height:120px;background:red'></div>"
            + "<div style='position:absolute;left:30px;top:30px;width:60px;height:60px;transform:rotate(30deg)'>"
            + "<div style='width:60px;height:60px;background:yellow;mix-blend-mode:multiply'></div></div>");
        int o = ((60 * img.Width) + 60) * 4;
        Assert.True(img.Pixels[o] > 247 && img.Pixels[o + 1] > 247 && img.Pixels[o + 2] < 8, img.Pixels[o] + "," + img.Pixels[o + 1] + "," + img.Pixels[o + 2]);
    }
}
