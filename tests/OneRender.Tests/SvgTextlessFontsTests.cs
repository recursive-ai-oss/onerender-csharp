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

    // The arrow is in none of the three generic families, so it comes from the fallback face registered last.
    [Theory]
    [InlineData("sans-serif")]
    [InlineData("No Such Family")]
    public void ACharacterTheFamilyLacksComesFromTheFallbackFace(string family)
    {
        string svg = "<svg xmlns='http://www.w3.org/2000/svg' width='40' height='40'><text x='4' y='30' font-size='30' font-family='" + family + "'>\u2794</text></svg>";
        OneImage.Image image = OneImage.Image.Load(Encoding.UTF8.GetBytes(svg), Rasterizer.SvgLoadOptions);
        byte[] pixels = new byte[40 * 40 * 4];
        image.CopyPixelsTo(pixels, new OneImage.ImageRect(0, 0, 40, 40));
        int ink = 0;
        for (int i = 3; i < pixels.Length; i += 4)
        {
            ink += pixels[i] > 0 ? 1 : 0;
        }

        Assert.True(ink > 100, $"{ink} pixels");
    }
}
