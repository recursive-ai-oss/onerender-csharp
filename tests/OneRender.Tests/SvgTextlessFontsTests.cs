using System.Text;
using OneRender.Image;
using Xunit;

namespace OneRender.Tests;

/// <summary>An SVG document with no text is loaded without the fonts, and one that may have text is not.</summary>
public sealed class SvgTextlessFontsTests
{
    [Theory]
    [InlineData("<svg xmlns='http://www.w3.org/2000/svg'><path d='M0 0h4v4z'/></svg>", false)]
    [InlineData("<svg class='text-icon' xmlns='http://www.w3.org/2000/svg'/>", false)]
    [InlineData("<svg xmlns='http://www.w3.org/2000/svg'><text>a</text></svg>", true)]
    [InlineData("<s:svg xmlns:s='http://www.w3.org/2000/svg'><s:text>a</s:text></s:svg>", true)]
    [InlineData("<!DOCTYPE svg [<!ENTITY t '&#60;text/>'>]><svg xmlns='http://www.w3.org/2000/svg'>&t;</svg>", true)]
    public void TextIsFoundInTheDocument(string svg, bool expected) =>
        Assert.Equal(expected, Rasterizer.MayHaveText(Encoding.UTF8.GetBytes(svg)));

    [Fact]
    public void CompressedAndWideDocumentsGetTheFonts()
    {
        Assert.True(Rasterizer.MayHaveText([0x1F, 0x8B, 8, 1]));
        Assert.True(Rasterizer.MayHaveText(Encoding.Unicode.GetBytes("<svg/>")));
    }

    [Fact]
    public void AShapeIsDrawnWithoutTheFonts()
    {
        const string Svg = "<svg xmlns='http://www.w3.org/2000/svg' width='8' height='8'><rect width='8' height='8' fill='#f00'/></svg>";
        RgbaImage drawn = HtmlRender.ToImage("<body style='margin:0'>" + Svg, new HtmlRenderOptions { Width = 8, Height = 8 });
        Assert.Equal([255, 0, 0, 255], drawn.Pixels.AsSpan(0, 4).ToArray());
    }
}
