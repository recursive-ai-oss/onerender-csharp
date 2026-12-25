using OneFont;
using OneRender.Image;
using OneRender.Pdf;
using OneRender.Style;
using OneRender.TestSupport;
using OneRender.Text;

namespace OneRender.Pdf.Tests;

/// <summary>SVG text in a PDF is drawn with the host's installed fonts where the packaged fonts lack a character.</summary>
public sealed class SvgSystemFontPdfTests
{
    private const string Svg = "<svg xmlns='http://www.w3.org/2000/svg' width='100' height='60'><text x='0' y='50' font-size='50'>\u6F22</text></svg>";

    private sealed class Installed : ISystemFontProvider
    {
        private readonly SystemFontFace _face = new("Installed", 400, FontStyleKind.Normal, 100, null, null, () =>
        {
            var fb = new FontBuilder(1000) { FamilyName = "Installed" };
            fb.Map(0x6F22, fb.AddGlyph(ColorFontMaker.Box(0, 0, 1000, 800), 1000));
            return fb.Build();
        });

        public int Drawn { get; private set; }

        public IReadOnlyList<SystemFontFace> GetFaces(string family) => [];

        public SystemFontFace? FindByName(string name) => null;

        public SystemFontFace? FindFallback(int codePoint)
        {
            Drawn++;
            return _face;
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void SvgTextAsksForTheInstalledFontAndShowsIt(bool picture)
    {
        byte[] Make(ISystemFontProvider? system) => HtmlPdf.ToPdf(
            "<!DOCTYPE html><html lang='en'><head><title>S</title></head><body>" + (picture ? "<img alt='s' src=t.svg>" : Svg) + "</body></html>",
            new HtmlPdfOptions
            {
                Fonts = FontProviders.CreateDefault(systemFonts: system),
                Resources = a => a.EndsWith("t.svg", StringComparison.Ordinal) ? System.Text.Encoding.UTF8.GetBytes(Svg) : null,
                BaseUrl = "http://host/",
                Output = new PdfOutputOptions { Profile = PdfProfile.None },
            });

        var provider = new Installed();
        byte[] with = Make(provider);

        Assert.True(provider.Drawn > 0);
        Assert.NotEqual(Make(null).Length, with.Length);
    }
}
