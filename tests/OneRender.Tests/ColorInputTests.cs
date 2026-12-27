using OneRender.Image;
using OneRender.Interaction;
using OneRender.Painting;
using OneRender.TestSupport;
using Xunit;

namespace OneRender.Tests;

/// <summary>HTML rendering section 15.5: an input of type color is a 50 x 27 button holding a 40 x 15 swatch (measured on Chrome 156).</summary>
public class ColorInputTests
{
    private static (Layout.Rect Box, Func<int, int, (int R, int G, int B)> Pixel) Render(string input)
    {
        InteractivePage p = Ix.Page("<div style='margin:0'>" + input.Replace("<input", "<input id=i", StringComparison.Ordinal) + "</div>", 120, 60);
        var list = new DisplayList();
        p.Page.Paint(list);
        var img = DisplayListRasterizer.Render(list, 120, 60);
        Layout.Rect box = p.Layout.GetBoundingClientRect(Ix.Id(p, "i"));
        return (box, (x, y) =>
        {
            int o = ((((int)box.Y + y) * img.Width) + (int)box.X + x) * 4;
            return (img.Pixels[o], img.Pixels[o + 1], img.Pixels[o + 2]);
        });
    }

    [Theory]
    [InlineData("background-color", "rgb(239, 239, 239)")]
    [InlineData("border-top-width", "1px")]
    [InlineData("border-top-style", "solid")]
    [InlineData("border-top-color", "rgb(0, 0, 0)")]
    [InlineData("cursor", "default")]
    public void TheComputedStyleIsChromes(string property, string expected)
    {
        InteractivePage p = Ix.Page("<input id=i type=color>", 120, 60);
        Assert.Equal(expected, p.GetResolvedValue(Ix.Id(p, "i"), property));
    }

    [Theory]
    [InlineData("<input type=color style='display:block;margin:0'>")]
    [InlineData("<input type=color value='#ff0000' style='display:block;margin:0'>")]
    [InlineData("<input type=color style='display:block;margin:0;appearance:none'>")]
    public void TheBoxIs50By27(string input)
    {
        Layout.Rect r = Render(input).Box;
        Assert.Equal(50, r.Width, 0.01);
        Assert.Equal(27, r.Height, 0.01);
    }

    [Fact]
    public void TheSwatchShowsTheValueInsideA1PxBorderAfter4PxOfFace()
    {
        var (_, px) = Render("<input type=color value='#ff0000' style='display:block;margin:0'>");
        Assert.Equal((255, 0, 0), px(25, 13));
        Assert.Equal((119, 119, 119), px(13 - 8, 13));
        Assert.Equal((239, 239, 239), px(2, 13));
        Assert.Equal((118, 118, 118), px(0, 13));
        Assert.Equal((255, 0, 0), px(6, 7));
        Assert.Equal((119, 119, 119), px(25, 6));
    }

    [Fact]
    public void ADefaultValueIsBlackAndAnInvalidOneToo()
    {
        Assert.Equal((0, 0, 0), Render("<input type=color style='display:block;margin:0'>").Pixel(25, 13));
        Assert.Equal((0, 0, 0), Render("<input type=color value=zzz style='display:block;margin:0'>").Pixel(25, 13));
        // Chrome reads a CSS color in the value attribute, not only #rrggbb (checked in a browser).
        Assert.Equal((255, 0, 0), Render("<input type=color value=red style='display:block;margin:0'>").Pixel(25, 13));
        Assert.Equal((0, 128, 255), Render("<input type=color value='#0080FF' style='display:block;margin:0'>").Pixel(25, 13));
    }

    [Fact]
    public void WithoutTheNativeLookTheBorderIsBlackAndSquare()
    {
        var (_, px) = Render("<input type=color style='display:block;margin:0;appearance:none'>");
        Assert.Equal((0, 0, 0), px(0, 0));
        Assert.Equal((0, 0, 0), px(0, 13));
        Assert.Equal((239, 239, 239), px(2, 13));
    }

    [Fact]
    public void AnAuthorBackgroundColorDrawsThePlainBox()
    {
        var (_, px) = Render("<input type=color style='display:block;margin:0;background-color:#efefef'>");
        // The native look has rounded corners and a #767676 line; the plain box has neither.
        Assert.NotEqual((118, 118, 118), px(0, 13));
    }

    [Fact]
    public void AnAbsolutelyPositionedInputWithBothInsetsStretches()
    {
        // CSS Position 3 section 5.3: a semi-replaced element with an auto size and both insets fills them.
        InteractivePage p = Ix.Page("<div style='position:relative;width:150px;height:100px'><input id=i type=color style='position:absolute;box-sizing:border-box;top:3px;right:3px;bottom:3px;left:3px;margin:0'></div>", 200, 150);
        Layout.Rect r = p.Layout.GetBoundingClientRect(Ix.Id(p, "i"));
        Assert.Equal(144, r.Width, 0.01);
        Assert.Equal(94, r.Height, 0.01);
    }

    [Fact]
    public void ASizeSetBackToAutoFollowsFromTheSwatch()
    {
        // 1 px border and 1 px of padding around a wrapper with 4 px 2 px of padding and a swatch with a 1 px border (Chrome 149: 50 x 14 and 12 x 27).
        Assert.Equal(14, Render("<input type=color style='display:block;margin:0;height:auto'>").Box.Height, 0.01);
    }

    [Fact]
    public void TheSwatchTakesItsRules()
    {
        var (_, px) = Render("<style>::-webkit-color-swatch-wrapper{padding:0}::-webkit-color-swatch{border:3px solid #0000ff}</style>"
            + "<input type=color value='#ff0000' style='display:block;margin:0'>");
        Assert.Equal((0, 0, 255), px(3, 13));
        Assert.Equal((255, 0, 0), px(25, 13));
    }

    [Theory]
    [InlineData("appearance:base", 24, 24)]
    [InlineData("appearance:base;width:60px", 60, 24)]
    [InlineData("width:80px", 80, 27)]
    [InlineData("box-sizing:content-box", 50, 27)]
    public void TheDefaultSizeGivesWayToTheAuthors(string style, double width, double height)
    {
        Layout.Rect r = Render("<input type=color style='display:block;margin:0;" + style + "'>").Box;
        Assert.Equal(width, r.Width, 0.01);
        Assert.Equal(height, r.Height, 0.01);
    }
}
