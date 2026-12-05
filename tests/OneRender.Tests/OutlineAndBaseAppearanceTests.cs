using OneRender.Image;
using OneRender.Interaction;
using OneRender.Painting;
using OneRender.TestSupport;
using Xunit;

namespace OneRender.Tests;

/// <summary>CSS UI 4 outline-offset (inset, negative clamp), the accent color of an auto outline, and CSS Forms 1 base appearance.</summary>
public class OutlineAndBaseAppearanceTests
{
    private static byte[] Pixels(string html, int w = 200, int h = 200)
    {
        InteractivePage p = Ix.Page("<body style='margin:0;background:#fff'>" + html, w, h);
        var list = new DisplayList();
        p.Page.Paint(list);
        return DisplayListRasterizer.Render(list, w, h).Pixels;
    }

    private static (byte R, byte G, byte B) At(byte[] px, int x, int y, int w = 200)
    {
        int o = ((y * w) + x) * 4;
        return (px[o], px[o + 1], px[o + 2]);
    }

    [Fact]
    public void ANegativeOffsetNeverShrinksTheShapeBelowTwiceTheOutlineWidth()
    {
        // The outline box would be negative; the outline then fills the whole 100 x 100 square (CSS UI 4 section 4.3).
        byte[] px = Pixels("<div style='margin:50px;width:100px;height:100px;background:red;outline:solid 50px green;outline-offset:-150px'></div>");
        Assert.Equal((0, 128, 0), At(px, 100, 100));
        Assert.Equal((0, 128, 0), At(px, 52, 52));
    }

    [Fact]
    public void InsetIsAComputedOutlineOffsetOfTheBuilderFrontEnd()
    {
        // The HTML cascade needs OneHtml to accept the keyword; the engine's own parser already does.
        var tree = new OneRender.Tree.StyledTree();
        var inset = new OneRender.Style.StyleDeclaration();
        Assert.True(inset.TrySet("outline-offset", "inset"));
        Assert.True(inset.TrySet("outline", "3px solid red"));
        OneRender.Tree.StyledNode root = tree.AddRoot("div", inset);
        Assert.True(root.Values.OutlineOffsetInset);
        var length = new OneRender.Style.StyleDeclaration();
        Assert.True(length.TrySet("outline-offset", "-3px"));
        Assert.False(tree.AddElement(root, "div", length).Values.OutlineOffsetInset);
    }

    [Fact]
    public void AnAutoOutlineTakesTheAccentColor()
    {
        byte[] px = Pixels("<div style='margin:20px;width:100px;height:50px;outline:auto;accent-color:purple'></div>");
        Assert.Equal((128, 0, 128), At(px, 70, 19));
    }

    [Fact]
    public void BaseAppearanceFieldsAreBorderBoxPlainBoxes()
    {
        InteractivePage p = Ix.Page("<input id=a value=x style='appearance:base;width:150px'><textarea id=b style='appearance:base;width:150px;height:40px'>v</textarea><button id=c style='appearance:base'>go</button>", 400, 200);
        Assert.Equal(150, p.Layout.GetBoundingClientRect(Ix.Id(p, "a")).Width, 0.01);
        Assert.Equal(150, p.Layout.GetBoundingClientRect(Ix.Id(p, "b")).Width, 0.01);
        Assert.Equal("1px", p.GetResolvedValue(Ix.Id(p, "a"), "border-top-width"));
        Assert.Equal("0px", p.GetResolvedValue(Ix.Id(p, "a"), "padding-top"));
        Assert.Equal("rgba(0, 0, 0, 0)", p.GetResolvedValue(Ix.Id(p, "c"), "background-color"));
    }

    [Fact]
    public void ABaseColorInputIsA24PxSquareWithItsSwatchFillingIt()
    {
        InteractivePage p = Ix.Page("<input id=i type=color value='#ff0000' style='appearance:base;margin:0;display:block'>", 100, 60);
        Layout.Rect r = p.Layout.GetBoundingClientRect(Ix.Id(p, "i"));
        Assert.Equal(24, r.Width, 0.01);
        Assert.Equal(24, r.Height, 0.01);
        var list = new DisplayList();
        p.Page.Paint(list);
        var img = DisplayListRasterizer.Render(list, 100, 60);
        int o = ((12 * img.Width) + 12) * 4;
        Assert.Equal((255, 0, 0), (img.Pixels[o], img.Pixels[o + 1], img.Pixels[o + 2]));
    }

    [Fact]
    public void ABaseProgressIsATrackHoldingAFillOfTheValue()
    {
        InteractivePage p = Ix.Page("<div style='width:300px;color:green;font:16px Arial'><progress id=p value=50 max=100 style='appearance:base;display:block'></progress></div>", 400, 100);
        Layout.Rect r = p.Layout.GetBoundingClientRect(Ix.Id(p, "p"));
        Assert.Equal(300, r.Width, 0.01);
        Assert.Equal(18, r.Height, 0.01);
        var list = new DisplayList();
        p.Page.Paint(list);
        var img = DisplayListRasterizer.Render(list, 400, 100);
        int Px(int x, int y) => img.Pixels[(((y * img.Width) + x) * 4) + 1];
        Assert.Equal(128, Px(50, 9));   // inside the fill (half of the 298 px track)
        Assert.Equal(255, Px(250, 9));  // beyond it: the page
    }

    [Fact]
    public void ABaseMeterFillsItsTrackByTheValueAndColorsItByRegion()
    {
        InteractivePage p = Ix.Page("<div style='width:300px'><meter id=m min=0 max=100 low=25 high=50 optimum=75 value=20 style='appearance:base;display:block;margin:0'></meter></div>", 400, 100);
        Layout.Rect r = p.Layout.GetBoundingClientRect(Ix.Id(p, "m"));
        Assert.Equal(300, r.Width, 0.01);
        var list = new DisplayList();
        p.Page.Paint(list);
        var img = DisplayListRasterizer.Render(list, 400, 100);
        int o = ((8 * img.Width) + 30) * 4;
        Assert.Equal((255, 0, 0), (img.Pixels[o], img.Pixels[o + 1], img.Pixels[o + 2]));   // the red fill covers the first fifth
        o = ((8 * img.Width) + 200) * 4;
        Assert.Equal((255, 255, 255), (img.Pixels[o], img.Pixels[o + 1], img.Pixels[o + 2]));
    }
}
