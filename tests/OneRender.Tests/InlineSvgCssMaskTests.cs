using OneImage;
using OneRender.Image;

namespace OneRender.Tests;

/// <summary>CSS mask layers on elements inside an inline svg (Masking 1 §6).</summary>
public class InlineSvgCssMaskTests
{
    private static RgbaImage Render(string style, string svg = "<rect width='40' height='40' fill='#008000'/>") =>
        HtmlRender.ToImage(
            "<!DOCTYPE html><html><body style='margin:0'><style>rect,g{" + style + "}</style><svg width='60' height='60' style='display:block'>" + svg + "</svg>",
            new HtmlRenderOptions { Width = 60, Height = 60 });

    // True where the green rect shows, false where the white page does.
    private static bool Shown(RgbaImage img, int x, int y)
    {
        int o = ((y * img.Width) + x) * 4;
        Assert.True(img.Pixels[o] is < 8 or > 247, "pixel (" + x + "," + y + ") is partly covered");
        return img.Pixels[o] < 8;
    }

    // Left half, right half, top half: what each operator keeps of a top layer (left half) over a bottom layer (top half).
    [Theory]
    [InlineData("add", true, true, true, false)]
    [InlineData("subtract", false, false, true, false)]
    [InlineData("intersect", true, false, false, false)]
    [InlineData("exclude", false, true, true, false)]
    public void LayersAreCompositedByTheirOperator(string op, bool topLeft, bool topRight, bool bottomLeft, bool bottomRight)
    {
        RgbaImage img = Render("mask-image:linear-gradient(90deg,#000 50%,transparent 50%),linear-gradient(#000 50%,transparent 50%);mask-composite:" + op);
        Assert.Equal((topLeft, topRight, bottomLeft, bottomRight), (Shown(img, 10, 10), Shown(img, 30, 10), Shown(img, 10, 30), Shown(img, 30, 30)));
    }

    [Fact]
    public void ALayerIsSizedPositionedAndRepeatedAsABackgroundLayerIs()
    {
        RgbaImage once = Render("mask:linear-gradient(#000,#000) right bottom / 10px 10px no-repeat");
        Assert.True(Shown(once, 35, 35));
        Assert.False(Shown(once, 25, 35));

        RgbaImage along = Render("mask:linear-gradient(#000,#000) 0 0 / 10px 10px repeat-x");
        Assert.True(Shown(along, 35, 5));
        Assert.False(Shown(along, 5, 15));
    }

    [Fact]
    public void ALuminanceLayerMasksByItsColour()
    {
        RgbaImage img = Render("mask-image:linear-gradient(90deg,#fff 50%,#000 50%);mask-mode:luminance");
        Assert.True(Shown(img, 10, 20));
        Assert.False(Shown(img, 30, 20));
    }

    [Theory]
    [InlineData("url(nothing.png)", true)]
    [InlineData("url(#nothing)", true)]
    [InlineData("url(nothing.png),url(nothing.png)", false)]
    public void AMissingImageIsIgnoredAloneAndTransparentAmongOthers(string images, bool shown) =>
        Assert.Equal(shown, Shown(Render("mask-image:" + images), 20, 20));

    [Fact]
    public void AGroupIsMaskedByTheBoundsOfItsShapes()
    {
        RgbaImage img = Render("mask-image:linear-gradient(90deg,#000 50%,transparent 50%)", "<g><rect x='0' width='20' height='20' fill='#008000' style='mask-image:none'/>"
            + "<rect x='20' width='20' height='20' fill='#008000' style='mask-image:none'/></g>");
        Assert.True(Shown(img, 10, 10));
        Assert.False(Shown(img, 30, 10));
    }
}
