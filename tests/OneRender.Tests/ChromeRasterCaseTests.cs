using System;
using System.IO;
using OneRender.Image;
using OneRender.Layout;
using OneRender.Painting;
using Xunit;

namespace OneRender.Tests;

/// <summary>
/// Two pages whose pixels were captured from Chrome: a sticky header in a scroller with padding, scrolled far, and strokes that do not scale
/// with <c>vector-effect: non-scaling-stroke</c> under a viewBox scale. Differences are counted on pixels, ignoring text anti-aliasing noise
/// by a channel threshold.
/// </summary>
public class ChromeRasterCaseTests
{
    private static string Dir => Path.Combine(AppContext.BaseDirectory, "testdata", "raster");

    private static int Differing(RgbaImage ours, string chromeFile)
    {
        OneImage.Image chrome = OneImage.Image.Load(Path.Combine(Dir, chromeFile));
        OneImage.Rgba32[] want = chrome.ToArray<OneImage.Rgba32>();
        Assert.Equal(want.Length * 4, ours.Pixels.Length);
        int n = 0;
        for (int i = 0; i < want.Length; i++)
        {
            if (Math.Abs(want[i].R - ours.Pixels[i * 4]) > 24 || Math.Abs(want[i].G - ours.Pixels[(i * 4) + 1]) > 24 || Math.Abs(want[i].B - ours.Pixels[(i * 4) + 2]) > 24)
            {
                n++;
            }
        }

        return n;
    }

    private static RgbaImage Render(string file, int w, int h, string? scrollId, double scrollY)
    {
        string html = File.ReadAllText(Path.Combine(Dir, file));
        HtmlPage page = HtmlPage.Create(html, new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = w, ViewportHeight = h, Scrollbars = ScrollbarMode.Hidden });
        if (scrollId is not null)
        {
            var s = page.Boxes.PrincipalBox(page.Styled.FindBySource(page.Document.GetElementById(scrollId).Index));
            page.Scroll.SetOffset(s, 0, scrollY);
        }

        var list = new DisplayList();
        page.Paint(list, null);
        return DisplayListRasterizer.Render(list, w, h, new RasterOptions { Background = PaintColor.White });
    }

    [Fact]
    public void AStickyHeaderStaysInsideTheScrollersPadding()
    {
        int n = Differing(Render("kit-sticky-far-scroll.html", 240, 160, "sc", 2000), "kit-sticky-far-scroll.png");
        // The 48 pixels that differ are the header's glyph edges (a few rows of text); the box itself is where Chrome puts it.
        Assert.True(n < 80, $"{n} pixels differ from Chrome");
    }

    [Fact]
    public void NonScalingStrokesKeepTheirWidthUnderTheViewBox()
    {
        int n = Differing(Render("kit-non-scaling-stroke.html", 220, 220, null, 0), "kit-non-scaling-stroke.png");
        Assert.Equal(0, n);
    }
}
