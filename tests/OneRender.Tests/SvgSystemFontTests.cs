using OneFont;
using OneRender.Image;
using OneRender.Layout;
using OneRender.Painting;
using OneRender.Style;
using OneRender.TestSupport;
using OneRender.Text;

namespace OneRender.Tests;

/// <summary>Text in SVG is drawn with the host's installed fonts where the packaged fonts lack a character, as HTML text is.</summary>
public sealed class SvgSystemFontTests
{
    private const string Svg = "<svg xmlns='http://www.w3.org/2000/svg' width='100' height='60'><text x='0' y='50' font-size='50'>T</text></svg>";

    // A font whose one character is a full box, so a drawn character shows as ink.
    private static byte[] BoxFont(int codePoint)
    {
        var fb = new FontBuilder(1000) { FamilyName = "Installed" };
        fb.Map(codePoint, fb.AddGlyph(ColorFontMaker.Box(0, 0, 1000, 800), 1000));
        return fb.Build();
    }

    private sealed class Installed(int codePoint) : ISystemFontProvider
    {
        private readonly SystemFontFace _face = new("Installed", 400, FontStyleKind.Normal, 100, null, null, () => BoxFont(codePoint));

        public int Asked { get; private set; }

        public IReadOnlyList<SystemFontFace> GetFaces(string family) => [];

        public SystemFontFace? FindByName(string name) => null;

        public SystemFontFace? FindFallback(int cp)
        {
            Asked++;
            return cp == codePoint ? _face : null;
        }

        public SystemFontFace? FindColorEmojiFace() => codePoint >= 0x1F000 ? _face : null;
    }

    private static int Ink(RgbaImage image)
    {
        int n = 0;
        for (int i = 0; i < image.Pixels.Length; i += 4)
        {
            n += image.Pixels[i] < 128 ? 1 : 0;
        }

        return n;
    }

    private static string Body(bool picture, string text) => "<body style='margin:0'>" + (picture ? "<img src=t.svg>" : Svg.Replace("T", text, StringComparison.Ordinal));

    private static HtmlRenderOptions Options(TextFontProvider fonts, string text) => new()
    {
        Width = 100,
        Height = 60,
        Fonts = fonts,
        Resources = url => url.EndsWith("t.svg", StringComparison.Ordinal) ? System.Text.Encoding.UTF8.GetBytes(Svg.Replace("T", text, StringComparison.Ordinal)) : null,
    };

    [Theory]
    [InlineData(false, 0x1F600, "\U0001F600")]
    [InlineData(true, 0x1F600, "\U0001F600")]
    [InlineData(false, 0x6F22, "&#x6F22;")]
    [InlineData(true, 0x6F22, "\u6F22")]
    public void ACharacterOnlyAnInstalledFontHasIsDrawn(bool picture, int codePoint, string text)
    {
        RgbaImage without = HtmlRender.ToImage(Body(picture, text), Options(FontProviders.CreateDefault(), text));
        RgbaImage with = HtmlRender.ToImage(Body(picture, text), Options(FontProviders.CreateDefault(systemFonts: new Installed(codePoint)), text));

        Assert.True(Ink(without) < 100, $"{Ink(without)}");
        Assert.True(Ink(with) > 1000, $"{Ink(with)}");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AHostThatRastersTheListItselfSetsNothingFurther(bool picture)
    {
        const string Text = "\u6F22";
        var provider = new Installed(0x6F22);
        HtmlRenderOptions render = Options(FontProviders.CreateDefault(systemFonts: provider), Text);
        var images = new ImageStore(render.Resources!, null);
        var page = HtmlPage.Create(Body(picture, Text), new HtmlPageOptions(render.Fonts!) { Images = images, Replaced = images, ViewportWidth = 100, ViewportHeight = 60 });
        var list = new DisplayList();
        page.Paint(list);

        RgbaImage drawn = DisplayListRasterizer.Render(list, 100, 60, new RasterOptions { Images = images });

        Assert.True(Ink(drawn) > 1000, $"{Ink(drawn)}");
    }

    [Fact]
    public void AsciiTextAsksNothingOfTheHost()
    {
        var provider = new Installed(0x6F22);
        HtmlRender.ToImage(Body(false, "abc"), Options(FontProviders.CreateDefault(systemFonts: provider), "abc"));

        Assert.Equal(0, provider.Asked);
    }
}
