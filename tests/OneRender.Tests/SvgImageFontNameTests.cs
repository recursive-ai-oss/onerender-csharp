using System.Text;
using OneRender.Image;
using OneRender.Style;
using OneRender.Text;
using Xunit;

namespace OneRender.Tests;

// An SVG file used as an image knows the names the packaged fonts stand in for, as the page's text does.
public class SvgImageFontNameTests
{
    // No installed face is ever needed: asking for one still takes the load path of a host that has installed fonts.
    private sealed class Installed : ISystemFontProvider
    {
        private readonly SystemFontFace _face = new("Installed", 400, FontStyleKind.Normal, 100, null, null,
            static () => OneRender.Fonts.DefaultFonts.Faces[0].ReadAllBytes());

        public IReadOnlyList<SystemFontFace> GetFaces(string family) => [];

        public SystemFontFace? FindByName(string name) => null;

        public SystemFontFace? FindFallback(int codePoint) => _face;
    }

    private static byte[] Picture(string family, bool installed, bool background)
    {
        // A character beyond the packaged fonts makes the host's provider be asked.
        string extra = installed ? "<text y='58' font-size='8'>&#x6F22;</text>" : "";
        string svg = $"<svg xmlns='http://www.w3.org/2000/svg' width='200' height='60'><text y='40' font-family=\"{family}\" font-size='30'>Waffle gj 12</text>{extra}</svg>";
        string html = background
            ? "<body style='margin:0'><div style='width:200px;height:60px;background-image:url(t.svg)'></div>"
            : "<body style='margin:0'><img src=t.svg>";
        return HtmlRender.ToImage(html, new HtmlRenderOptions
        {
            Width = 200,
            Height = 60,
            Fonts = FontProviders.CreateDefault(systemFonts: installed ? new Installed() : null),
            Resources = url => url.EndsWith("t.svg", StringComparison.Ordinal) ? Encoding.UTF8.GetBytes(svg) : null,
        }).Pixels;
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void ANameAPackagedFontStandsInForIsDrawnWithIt(bool installed, bool background)
    {
        foreach ((string name, string packaged) in new[]
        {
            ("Arial", "Liberation Sans"), ("Helvetica", "Liberation Sans"), ("Times New Roman", "Liberation Serif"),
            ("Courier New", "Liberation Mono"), ("Calibri", "Carlito"), ("Cambria", "Caladea"),
        })
        {
            byte[] named = Picture(name, installed, background);
            Assert.True(named.AsSpan().SequenceEqual(Picture(packaged, installed, background)), name);
            if (packaged != "Liberation Serif")
            {
                Assert.False(named.AsSpan().SequenceEqual(Picture("serif", installed, background)), name + " is not the serif default");
            }
        }
    }
}
