using System.Text;
using OneRender.Image;
using Xunit;

namespace OneRender.Tests;

/// <summary>
/// The alpha plane a float shape is read from (CSS Shapes 1 section 6.2) is the image's own: a root svg background is
/// composited exactly once, so a 20% background stays 20% and a 0.3 threshold excludes it.
/// </summary>
public class SvgImageAlphaTests
{
    private const string Svg = "<svg width=\"100px\" height=\"100px\" style=\"background-color: rgba(0,0,0,0.2)\" version=\"1.1\" xmlns=\"http://www.w3.org/2000/svg\"><path fill=\"#006400\" d=\"M0 0H50V100H0Z\"/></svg>";

    [Fact]
    public void RootBackgroundIsCompositedOnce()
    {
        var store = new ImageStore(a => a == "a.svg" ? Encoding.UTF8.GetBytes(Svg) : null);
        Assert.True(store.TryGetImageAlpha("a.svg", out int w, out int h, out ReadOnlyMemory<byte> alpha));
        Assert.Equal((100, 100), (w, h));
        Assert.Equal(255, alpha.Span[(50 * w) + 10]);
        Assert.InRange((int)alpha.Span[(50 * w) + 80], 50, 52);
    }

    [Theory]
    [InlineData("background-color: rgba(0,0,0,0.2)")]
    [InlineData("background: rgba(0,0,0,0.2)")]
    [InlineData("background-color: #00000033")]
    public void RootBackgroundSpellingsAllComposeOnce(string css)
    {
        string svg = Svg.Replace("background-color: rgba(0,0,0,0.2)", css);
        var store = new ImageStore(a => a == "a.svg" ? Encoding.UTF8.GetBytes(svg) : null);
        Assert.True(store.TryGetImageAlpha("a.svg", out int w, out _, out ReadOnlyMemory<byte> alpha));
        Assert.InRange((int)alpha.Span[(50 * w) + 80], 50, 52);
    }
}
