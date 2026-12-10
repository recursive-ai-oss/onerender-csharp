using OneRender.Image;
using OneRender.Interaction;
using OneRender.Painting;
using OneRender.TestSupport;
using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Css;
using Xunit;

namespace OneRender.Tests;

/// <summary><c>:visited</c> painting (HTML Standard 4.16.3, Selectors 4 section 8.3) and links under forced colors (CSS Color Adjust 1 section 3.1).</summary>
public class VisitedAndForcedLinkTests
{
    private const string Page = "<!DOCTYPE html><html><head><style>body{margin:0}a{display:block;width:50px;height:20px;background:rgba(0,0,255,0.5);color:#00f}" +
        "a:visited{background:rgb(0,128,0);color:rgb(128,0,128);width:80px}</style></head><body><a id=v href=/seen>x</a><a id=u href=/new>y</a></body></html>";

    private static HtmlPageOptions Options(bool forced = false) =>
        new(FontProviders.CreateDefault()) { ViewportWidth = 400, ViewportHeight = 300, Scrollbars = OneRender.Layout.ScrollbarMode.Hidden, Media = forced ? new MediaFeatures { ForcedColors = true } : null, SystemColors = forced ? SystemColorPalette.ForcedLight.With("VisitedText", 0xFF800080) : null };

    private static bool IsSeen(Node n) => n.GetAttribute("href") == "/seen";

    private static (float R, float G, float B, float A)? FillAt(InteractivePage p, double width)
    {
        var list = new DisplayList();
        p.Page.Paint(list);
        for (int i = 0; i < list.Count; i++)
        {
            if (list[i].Kind == ItemKind.FillRect && Math.Abs(list[i].RootBounds.Width - width) < 0.5)
            {
                var c = list[i].Paint.Color;
                return (c.R, c.G, c.B, c.A);
            }
        }

        return null;
    }

    [Fact]
    public void AVisitedLinkPaintsItsVisitedColorsWithTheUnvisitedAlphaAndNothingElseChanges()
    {
        InteractivePage p = InteractivePage.Create(Page, Options());
        Assert.Null(FillAt(p, 80));
        Assert.Equal(InputOutcome.Relaid, p.SetVisitedLinks(IsSeen) & InputOutcome.Relaid);
        // Colors from :visited, alpha from the unvisited rule (0.5), and the width the :visited rule set is ignored.
        Assert.Null(FillAt(p, 80));
        var seen = FillAt(p, 50);
        Assert.NotNull(seen);
        var all = new DisplayList();
        p.Page.Paint(all);
        int green = 0, blue = 0;
        for (int i = 0; i < all.Count; i++)
        {
            if (all[i].Kind != ItemKind.FillRect || Math.Abs(all[i].RootBounds.Width - 50) > 0.5)
            {
                continue;
            }

            var c = all[i].Paint.Color;
            Assert.InRange(c.A, 0.49f, 0.51f);
            green += c.G > 0.4f ? 1 : 0;
            blue += c.B > 0.9f ? 1 : 0;
        }

        Assert.Equal(1, green);
        Assert.Equal(1, blue);

        // Queries answer as if unvisited.
        Assert.Equal("rgb(0, 0, 255)", p.GetResolvedValue(Ix.Id(p, "v"), "color"));
        Assert.Equal("50px", p.GetResolvedValue(Ix.Id(p, "v"), "width"));

        // Clearing the history paints them all unvisited again.
        p.SetVisitedLinks(null);
        int greens = 0;
        var list = new DisplayList();
        p.Page.Paint(list);
        for (int i = 0; i < list.Count; i++)
        {
            greens += list[i].Kind == ItemKind.FillRect && list[i].Paint.Color.G > 0.4f && list[i].Paint.Color.B < 0.1f ? 1 : 0;
        }

        Assert.Equal(0, greens);
    }

    [Fact]
    public void UnderForcedColorsALinkIsLinkTextAndAVisitedOneVisitedTextEvenWithAnAuthorReset()
    {
        const string html = "<!DOCTYPE html><html><head><style>a{color:inherit}</style></head><body style='margin:0'><a id=v href=/seen>x</a> <a id=u href=/new>y</a><p id=t>t</p></body></html>";
        InteractivePage p = InteractivePage.Create(html, Options(true));
        p.SetVisitedLinks(IsSeen);
        string text = p.GetResolvedValue(Ix.Id(p, "t"), "color")!;
        Assert.Equal("rgb(0, 0, 0)", text);
        Assert.Equal("rgb(0, 0, 159)", p.GetResolvedValue(Ix.Id(p, "u"), "color"));
        Assert.Equal("rgb(0, 0, 159)", p.GetResolvedValue(Ix.Id(p, "v"), "color")); // queries stay unvisited

        var list = new DisplayList();
        p.Page.Paint(list);
        var colors = new List<(float R, float G, float B)>();
        for (int i = 0; i < list.Count; i++)
        {
            if (list[i].Kind == ItemKind.GlyphRun)
            {
                var c = list[i].GlyphRun.Color;
                colors.Add((c.R, c.G, c.B));
            }
        }

        Assert.True(colors.Count == 4, string.Join(";", colors)); // x, the space between the links, y, t
        Assert.True(colors[0].R > 0.4f && colors[0].B > 0.4f && colors[0].G < 0.1f, "visited link is VisitedText: " + string.Join(";", colors));
        Assert.True(colors[2].B > 0.6f && colors[2].R < 0.1f, "link is LinkText: " + colors[2]);
        Assert.True(colors[3].B < 0.1f, "text is CanvasText: " + colors[3]);
    }

    // Measured in Chrome 156 with forced-colors emulation (light palette): a link whose author color is red, a hex color or `inherit` is LinkText,
    // and with forced-color-adjust: none the author's red stays. (An author `color: CanvasText` stays CanvasText in Chrome; here it becomes LinkText,
    // because the cascade does not say whether the winning value was written or inherited.)
    [Fact]
    public void UnderForcedColorsALinkWithAnAuthorColorIsLinkTextAndOptingOutKeepsTheAuthorColor()
    {
        const string html = "<!DOCTYPE html><html><head><style>#r{color:red}#h{color:#369}#c{color:inherit}#n{color:red;forced-color-adjust:none}</style></head><body><a id=u href=/a>u</a><a id=r href=/a>r</a><a id=h href=/a>h</a><a id=c href=/a>c</a><a id=n href=/a>n</a></body></html>";
        InteractivePage p = InteractivePage.Create(html, Options(true));
        foreach (string id in new[] { "u", "r", "h", "c" })
        {
            Assert.Equal("rgb(0, 0, 159)", p.GetResolvedValue(Ix.Id(p, id), "color"));
        }

        Assert.Equal("rgb(255, 0, 0)", p.GetResolvedValue(Ix.Id(p, "n"), "color"));
    }

    private static (int R, int G, int B) SvgPixel(InteractivePage p, ImageStore store, int x, int y)
    {
        var list = new DisplayList();
        p.Page.Paint(list);
        RgbaImage img = DisplayListRasterizer.Render(list, 60, 40, new RasterOptions { Images = store });
        int o = ((y * img.Width) + x) * 4;
        return (img.Pixels[o], img.Pixels[o + 1], img.Pixels[o + 2]);
    }

    [Fact]
    public void AVisitedLinkGivesFillAndStrokeToAnInlineSvgInsideIt()
    {
        const string html = "<!DOCTYPE html><html><head><style>body{margin:0}a{display:block;width:60px;height:40px;fill:#0000ff}" +
            "a:visited{fill:rgb(0,128,0)}a:visited .s{stroke:rgb(255,0,0)}.s{stroke:#0000ff;stroke-width:6}</style></head><body>" +
            "<a id=v href=/seen><svg width=60 height=40><rect width=30 height=40 /><path class=s d='M40 5v30' fill=none /></svg></a></body></html>";
        var store = new ImageStore(_ => null);
        InteractivePage p = InteractivePage.Create(html, new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 60, ViewportHeight = 40, Images = store, Scrollbars = OneRender.Layout.ScrollbarMode.Hidden });
        Assert.Equal((0, 0, 255), SvgPixel(p, store, 10, 20));
        Assert.Equal((0, 0, 255), SvgPixel(p, store, 40, 20));
        p.SetVisitedLinks(IsSeen);
        (int r, int g, int b) = SvgPixel(p, store, 10, 20);
        Assert.True(r < 5 && Math.Abs(g - 128) < 5 && b < 5, $"fill is {r},{g},{b}");
        (r, g, b) = SvgPixel(p, store, 40, 20);
        Assert.True(r > 250 && g < 5 && b < 5, $"stroke is {r},{g},{b}");
        p.SetVisitedLinks(null);
        Assert.Equal((0, 0, 255), SvgPixel(p, store, 10, 20));
    }
}
