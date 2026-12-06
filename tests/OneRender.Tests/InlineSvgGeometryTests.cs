using OneRender.Image;
using OneRender.Layout;
using OneRender.Interaction;
using OneRender.Painting;
using System.Linq;
using Xunit;

namespace OneRender.Tests;

/// <summary>
/// Boxes of elements inside an inline svg (CSSOM View getBoundingClientRect, SVG 2 object bounding box), the svg engine's own measure of
/// them, and how SVG text resolves families the way the page's text does.
/// </summary>
public class InlineSvgGeometryTests
{
    private static HtmlPage Create(string body, ISvgGeometry? geometry = null, string head = "") =>
        HtmlPage.Create("<!DOCTYPE html><html><head><style>body{margin:0}" + head + "</style></head><body>" + body + "</body></html>",
            new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 400, ViewportHeight = 300, Scrollbars = ScrollbarMode.Hidden, SvgGeometry = geometry });

    private static ElementBox Box(HtmlPage p, string path)
    {
        foreach (ElementBox b in p.ElementBoxes())
        {
            if (b.Path == path)
            {
                return b;
            }
        }

        throw new Xunit.Sdk.XunitException("no box at " + path);
    }

    private static bool Has(HtmlPage p, string path)
    {
        foreach (ElementBox b in p.ElementBoxes())
        {
            if (b.Path == path)
            {
                return true;
            }
        }

        return false;
    }

    private sealed class Fixed : ISvgGeometry
    {
        public bool TryMeasure(string markup, double width, double height, List<SvgElementRect> into)
        {
            into.Add(new SvgElementRect(0, "svg", 0, 0, width, height));
            into.Add(new SvgElementRect(1, "rect", 3, 4, 5, 6));
            into.Add(new SvgElementRect(2, "circle", 99, 99, 9, 9)); // the name does not match the document's second element, so it is dropped
            return true;
        }
    }

    [Fact]
    public void ElementBoxesIncludeTheElementsOfAnInlineSvgInThePagesSpace()
    {
        HtmlPage p = Create("<div style='height:20px'></div><svg width=10 height=10><rect width=5 height=5 /></svg>");
        ElementBox rect = Box(p, "0/1/1/0");
        Assert.Equal((0d, Box(p, "0/1/1").Y, 5d, 5d), (rect.X, rect.Y, rect.Width, rect.Height));
        Assert.Equal(10, Box(p, "0/1/1").Width);
    }

    [Fact]
    public void AMeasurerAnswersForEveryElementAndAMismatchedNameIsNotTrusted()
    {
        HtmlPage p = Create("<div style='height:20px'></div><svg width=10 height=10><rect width=5 height=5 /><rect id=b width=5 height=5 /></svg>", new Fixed());
        ElementBox first = Box(p, "0/1/1/0");
        Assert.Equal((3d, Box(p, "0/1/1").Y + 4, 5d, 6d), (first.X, first.Y, first.Width, first.Height));
        Assert.False(Has(p, "0/1/1/1"));
    }

    [Fact]
    public void TheSvgEngineMeasuresNestedViewportsDisplayNoneAndText()
    {
        string svg = "<svg width=200 height=100 viewBox='0 0 100 50'><svg x=10 y=10 width=40 height=20 viewBox='0 0 20 10'><rect x=2 y=1 width=4 height=2 /></svg>" +
            "<rect width=9 height=9 style='display:none'/><text x=10 y=40 font-size=10 font-family='Liberation Sans'>Hi</text></svg>";
        HtmlPage p = Create(svg, new SvgElementGeometry());
        ElementBox inner = Box(p, "0/1/0/0/0");
        // The nested viewport scales 2x inside the outer 2x: the rect (2,1,4,2) lands at (10+2*2, 10+1*2) in outer units, then doubles.
        Assert.Equal((28d, 24d, 16d, 8d), (inner.X, inner.Y, inner.Width, inner.Height));
        Assert.False(Has(p, "0/1/0/1"));
        ElementBox text = Box(p, "0/1/0/2");
        Assert.Equal(2 * 10 * (1479 + 455) / 2048d, text.Width, 0.2); // the advances of H and i at 10 units, doubled
        Assert.True(text.Height > 20 && text.Height < 26);
    }

    [Fact]
    public void TheBoundingClientRectOfAnSvgElementUsesTheMeasurer()
    {
        const string html = "<!DOCTYPE html><html><body style='margin:0'><svg width=200 height=60><text id=t x=10 y=40 font-size=20 font-family=Arial>Hi</text></svg></body></html>";
        var options = new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 400, ViewportHeight = 300, SvgGeometry = new SvgElementGeometry() };
        InteractivePage page = InteractivePage.Create(html, options);
        OneRender.Layout.Rect r = page.Layout.GetBoundingClientRect(Ix.Id(page, "t"));
        Assert.Equal(20 * (1479 + 455) / 2048d, r.Width, 0.2);
        Assert.Equal(10, r.X, 0.01);
    }

    private static RgbaImage Render(string body, string head = "") =>
        HtmlRender.ToImage("<!DOCTYPE html><html><head><style>body{margin:0}" + head + "</style></head><body>" + body + "</body></html>", new HtmlRenderOptions { Width = 120, Height = 40 });

    private static bool Same(RgbaImage a, RgbaImage b) => a.Pixels.AsSpan().SequenceEqual(b.Pixels);

    private static int Ink(RgbaImage img)
    {
        int n = 0;
        for (int o = 0; o < img.Pixels.Length; o += 4)
        {
            if (img.Pixels[o] + img.Pixels[o + 1] + img.Pixels[o + 2] < 3 * 140)
            {
                n++;
            }
        }

        return n;
    }

    [Fact]
    public void SvgTextResolvesFamiliesAsPageTextDoes()
    {
        static string Svg(string family) => "<svg width=120 height=40><text x=4 y=28 font-size=24 font-family=\"" + family + "\">Hamburg</text></svg>";
        RgbaImage arial = Render(Svg("Arial"));
        Assert.True(Ink(arial) > 100);
        Assert.True(Same(arial, Render(Svg("Liberation Sans"))));
        Assert.True(Same(Render(Svg("sans-serif")), Render(Svg("Liberation Sans"))));
        Assert.True(Same(Render(Svg("Times New Roman")), Render(Svg("Liberation Serif"))));
        Assert.True(Same(Render(Svg("Courier New")), Render(Svg("monospace"))));
        Assert.False(Same(arial, Render(Svg("serif"))));
    }

    [Fact]
    public void SvgTextUsesTheFontFaceFilesThePageLoaded()
    {
        byte[] mono = OneRender.Fonts.DefaultFonts.Faces.First(f => f.Family == "Liberation Mono" && f.Weight == 400 && f.Slant == OneRender.Fonts.FontSlant.Normal).ReadAllBytes();
        string head = "@font-face{font-family:PageFace;src:url(face.ttf)}";
        string use = "<span style='font-family:PageFace;font-size:1px'>.</span>"; // text loads a face the first time it needs it
        static string Svg(string family) => "<svg width=120 height=40><text x=4 y=28 font-size=24 font-family=\"" + family + "\">Hamburg</text></svg>";
        RgbaImage Draw(string family) => HtmlRender.ToImage(
            "<!DOCTYPE html><html><head><style>body{margin:0}" + head + "</style></head><body>" + Svg(family) + use + "</body></html>",
            new HtmlRenderOptions { Width = 120, Height = 40, BaseUrl = "https://example.test/page.html", Resources = a => a.EndsWith("/face.ttf", StringComparison.Ordinal) ? mono : null });
        RgbaImage web = Draw("PageFace");
        Assert.True(Ink(web) > 100);
        Assert.True(Same(web, Draw("Liberation Mono")));
        Assert.False(Same(web, Draw("Liberation Serif")));
    }

    [Fact]
    public void NormalSourceOverTruncatesTheBackdropTermLikeAnEightBitRasterizer()
    {
        // 3/255 black over 200: the shift form keeps 200*253>>8 = 197 where the rounded form gives 198.
        RgbaImage img = Render("<div style='position:absolute;left:0;top:0;width:60px;height:40px;background:rgb(200,200,200)'></div><div style='position:absolute;left:0;top:0;width:60px;height:40px;background:rgba(0,0,0,0.0117647)'></div>");
        Assert.Equal(197, img.Pixels[((20 * img.Width) + 20) * 4]);
    }
}
