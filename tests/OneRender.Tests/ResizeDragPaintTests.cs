using OneRender.Image;
using OneRender.Interaction;
using Xunit;

namespace OneRender.Tests;

/// <summary>Dragging a resize handle (CSS UI 4 §5.1): the box takes the new size and the next paint shows it, measured on a Chrome capture.</summary>
public class ResizeDragPaintTests
{
    private const string Css = "body{margin:0;background:#fff}div{margin:0;position:absolute;box-sizing:border-box;border:1px solid #888;overflow:auto;resize:both;width:80px;height:50px}#a{left:10px;top:10px}";

    [Fact]
    public void ADragResizesTheBoxAndThePaintFollows()
    {
        InteractivePage p = Ix.Page("<div id=a></div>", 220, 120, Css);
        p.HandlePointer(Ix.Move(85, 55, 1));
        p.HandlePointer(Ix.Down(85, 55, 2));
        for (int i = 1; i <= 4; i++)
        {
            p.HandlePointer(Ix.Move(85 + 60 * i / 4.0, 55 + 40 * i / 4.0, 2 + i, MouseButtons.Primary));
        }

        p.HandlePointer(Ix.Up(145, 95, 7));
        var r = p.Layout.GetBoundingClientRect(Ix.Id(p, "a"));
        Assert.Equal(140, r.Width);
        Assert.Equal(90, r.Height);

        var list = new OneRender.Painting.DisplayList();
        p.Page.Paint(list);
        RgbaImage image = DisplayListRasterizer.Render(list, 220, 120);
        int border = 0, grip = 0;
        for (int i = 0; i < image.Pixels.Length; i += 4)
        {
            if (image.Pixels[i] == 0x88 && image.Pixels[i + 1] == 0x88 && image.Pixels[i + 2] == 0x88)
            {
                border++;
            }
            else if (image.Pixels[i] == 0x66 && image.Pixels[i + 1] == 0x66 && image.Pixels[i + 2] == 0x66)
            {
                grip++;
            }
        }

        // The Chrome capture of the same drag has a 140 x 90 outline (456 px of #888) and the handle's 10 px of #666.
        Assert.Equal(456, border);
        Assert.Equal(10, grip);
    }
}
