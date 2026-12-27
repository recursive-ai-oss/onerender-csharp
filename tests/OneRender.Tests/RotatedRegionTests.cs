using System.Linq;
using OneImage;
using OneRender.Image;
using OneRender.Interaction;
using OneRender.Painting;
using OneRender.TestSupport;
using Xunit;

namespace OneRender.Tests;

/// <summary>A redraw of a region gives the pixels a full render gives there, also for content under a rotation.</summary>
[Collection("ContainedLayoutSwitch")]
public class RotatedRegionTests
{
    private const int W = 600, H = 400;

    private static string Rows(int n) => string.Concat(Enumerable.Range(0, n).Select(i => "<div style='height:20px'>Row " + i + " some text</div>"));

    [Theory]
    [InlineData(1f)]
    [InlineData(2f)]
    public void ARegionOverARotatedScrollerEqualsAFullRender(float dpr)
    {
        var (page, painter, list, options) = ScrollCostTests.Open(ScrollCostTests.Doc("<div style='transform:rotate(2deg);margin:40px'><div id=s style='height:200px;overflow:auto'>" + ScrollCostTests.Rows2(200) + "</div></div>"));
        var ro = new RasterOptions { DevicePixelRatio = dpr };
        int pw = (int)(W * dpr), ph = (int)(H * dpr);
        RgbaImage surface = DisplayListRasterizer.Render(list.Current, pw, ph, ro);
        list.ClearDamage();
        Assert.True(page.ScrollBy(Ix.Id(page, "s"), new ScrollToOptions { Top = 40 }));
        painter.PatchScroll(list);
        RgbaImage full = DisplayListRasterizer.Render(list.Current, pw, ph, ro);
        DamageRegion d = list.Damage;
        RgbaImage region = surface;
        RectI area = new((int)(30 * dpr), (int)(30 * dpr), (int)(530 * dpr), (int)(230 * dpr));
        DisplayListRasterizer.RenderRegion(list.Current, region, area, ro);
        string detail = "";

        int bad = 0, bx0 = int.MaxValue, bx1 = -1, by0 = int.MaxValue, by1 = -1;
        for (int y = area.Y; y < area.Bottom; y++)
        {
            for (int x = area.X; x < area.Right; x++)
            {
                int o = ((y * pw) + x) * 4;
                if (!region.Pixels.AsSpan(o, 4).SequenceEqual(full.Pixels.AsSpan(o, 4)))
                {
                    bad++;
                    if (bad <= 6) { detail += $" ({x},{y}) region {region.Pixels[o]},{region.Pixels[o+1]},{region.Pixels[o+2]} full {full.Pixels[o]},{full.Pixels[o+1]},{full.Pixels[o+2]};"; }
                    bx0 = Math.Min(bx0, x); bx1 = Math.Max(bx1, x); by0 = Math.Min(by0, y); by1 = Math.Max(by1, y);
                }
            }
        }

        Assert.True(bad == 0, $"{bad} pixels differ in x {bx0}..{bx1}, y {by0}..{by1}; damage {d.Count} first {(d.Count > 0 ? d[0].ToString() : "")}{detail}");
    }

    [Theory]
    [InlineData(1f)]
    [InlineData(2f)]
    public void AnySubRegionOfARotatedScrollerEqualsTheFullRender(float dpr)
    {
        var (page, painter, list, options) = ScrollCostTests.Open(ScrollCostTests.Doc("<div style='transform:rotate(2deg);margin:40px'><div id=s style='height:200px;overflow:auto'>" + ScrollCostTests.Rows2(200) + "</div></div>"));
        var ro = new RasterOptions { DevicePixelRatio = dpr };
        int pw = (int)(W * dpr), ph = (int)(H * dpr);
        Assert.True(page.ScrollBy(Ix.Id(page, "s"), new ScrollToOptions { Top = 40 }));
        painter.PatchScroll(list);
        RgbaImage full = DisplayListRasterizer.Render(list.Current, pw, ph, ro);
        string report = "";
        var rnd = new Random(7);
        for (int k = 0; k < 24; k++)
        {
            int w = rnd.Next(20, 300), h = rnd.Next(10, 150);
            RectI area = new((int)(rnd.Next(20, 400) * dpr), (int)(rnd.Next(20, 200) * dpr), (int)(w * dpr), (int)(h * dpr));
            RgbaImage surf = new(pw, ph, new byte[pw * ph * 4]);
            Array.Fill(surf.Pixels, (byte)7);
            DisplayListRasterizer.RenderRegion(list.Current, surf, area, ro);
            int bad = 0;
            string first = "";
            for (int y = area.Y; y < area.Bottom; y++)
            {
                for (int x = area.X; x < area.Right; x++)
                {
                    int o = ((y * pw) + x) * 4;
                    // A region is drawn through a clip of its own, so the coverage of a rotated edge may round one level apart from the full render's.
                    if (Math.Abs(surf.Pixels[o] - full.Pixels[o]) > 1 || Math.Abs(surf.Pixels[o + 1] - full.Pixels[o + 1]) > 1 || Math.Abs(surf.Pixels[o + 2] - full.Pixels[o + 2]) > 1 || surf.Pixels[o + 3] != full.Pixels[o + 3])
                    {
                        if (bad++ == 0) { first = $"({x},{y}) {surf.Pixels[o]} vs {full.Pixels[o]}"; }
                    }
                }
            }

            if (bad > 0) { report += $" [{area.X},{area.Y},{area.Width},{area.Height}: {bad} first {first}]"; }
        }

        Assert.True(report.Length == 0, report);
    }
}
