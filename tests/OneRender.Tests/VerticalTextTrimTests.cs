using System.Collections.Generic;
using OneRender.Image;
using Xunit;

namespace OneRender.Tests;

/// <summary>Text box trimming and inline boxes in vertical writing modes (CSS Inline 3 sections 3.2 and 6).</summary>
public class VerticalTextTrimTests
{
    private static Dictionary<string, ElementBox> Lay(string body)
    {
        string html = "<!DOCTYPE html><html><head><meta charset=utf-8><style>body{margin:0;font:100px/2 sans-serif}</style></head><body>" + body + "</body></html>";
        var map = new Dictionary<string, ElementBox>();
        foreach (ElementBox b in GeometryProbe.LayOut(html, null, null, 800, 600, FontProviders.ForCurrentThread()))
        {
            map[b.Path] = b;
        }

        return map;
    }

    // Cap and ex heights stand on the alphabetic baseline, so trimming to them takes the same from a line whether its text is turned
    // sideways (alphabetic baseline) or set on the central baseline.
    [Theory]
    [InlineData("cap alphabetic")]
    [InlineData("ex alphabetic")]
    public void TrimToFontMetricsDoesNotDependOnTheBaselineOfVerticalText(string edge)
    {
        string style = "float:left;writing-mode:vertical-rl;text-box-trim:trim-both;text-box-edge:" + edge;
        var m = Lay("<div style='" + style + "'>x</div><div style='" + style + ";text-orientation:sideways'>x</div>");
        Assert.InRange(m["0/1/0"].Width - m["0/1/1"].Width, -1, 1);
        Assert.True(m["0/1/0"].Width < 100);
    }

    // In vertical-lr the line-over side is the block-end side, so trim-end there cuts the edge that trim-start cuts in vertical-rl.
    [Fact]
    public void TrimEndInVerticalLrCutsTheSideThatTrimStartCutsInVerticalRl()
    {
        static string Span(string trim) => "<span style='text-box-edge:cap alphabetic;text-box-trim:" + trim + "'>x</span>";
        var rl = Lay("<div style='writing-mode:vertical-rl;width:200px'>" + Span("trim-start") + "</div>");
        var lr = Lay("<div style='writing-mode:vertical-lr;width:200px'>" + Span("trim-end") + "</div>");
        ElementBox r = rl["0/1/0/0"], l = lr["0/1/0/0"];
        Assert.Equal(r.Width, l.Width, 6);
        Assert.InRange(r.X - l.X, -1, 1);
    }

    // CSS2 section 9.4.3: the glyphs of a relatively positioned inline box move with it along the block axis of a vertical line too.
    [Theory]
    [InlineData("vertical-rl")]
    [InlineData("vertical-lr")]
    [InlineData("sideways-lr")]
    public void GlyphsOfARelativeInlineBoxMoveWithItInVerticalText(string mode)
    {
        string Page(string position) => "<!DOCTYPE html><html><body style='margin:0;font:40px/2 sans-serif'><div style='writing-mode:" + mode
            + ";width:80px;height:200px;margin-left:100px'><span style='" + position + "'>HH</span></div></body></html>";
        var options = new HtmlRenderOptions { Width = 300, Height = 200 };
        RgbaImage still = HtmlRender.ToImage(Page(string.Empty), options);
        RgbaImage moved = HtmlRender.ToImage(Page("position:relative;left:60px"), options);
        int a = FirstInkColumn(still), b = FirstInkColumn(moved);
        Assert.True(a >= 0);
        Assert.Equal(a + 60, b);
    }

    private static int FirstInkColumn(RgbaImage image)
    {
        for (int x = 0; x < image.Width; x++)
        {
            for (int y = 0; y < image.Height; y++)
            {
                if (image.Pixels[(y * image.Width * 4) + (x * 4)] < 128)
                {
                    return x;
                }
            }
        }

        return -1;
    }
}
