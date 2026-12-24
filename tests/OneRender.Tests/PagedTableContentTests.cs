using System.Text.RegularExpressions;
using OneRender.Image;
using OneRender.Paged;
using OneRender.Painting;
using OneRender.TestSupport;
using Xunit;

namespace OneRender.Tests;

/// <summary>
/// Print keeps every word of a table whose cells hold boxes that cannot break at a line: a cut is found in the empty room beside
/// them, and a header or footer group drawn whole is still cut when no page holds it.
/// </summary>
public sealed partial class PagedTableContentTests
{
    private const string Head =
        "<!doctype html><style>@page{size:300px 300px;margin:0}body{margin:0;font:10px/20px sans-serif}td{padding:0}table{border-spacing:0}</style>";

    [GeneratedRegex(@"\bw(\d)\b(?![^<]*>)")]
    private static partial Regex Word();

    // How many pages show each word, told apart by the colour behind it.
    private static int[] PagesShowing(string body, int words)
    {
        string html = Head + Word().Replace(body, m => "<span style='background:rgb(250," + (40 * int.Parse(m.Groups[1].Value)) + ",1)'>" + m.Value + "</span>");
        PagedDocument doc = PagedDocument.Create(html, new PagedOptions(FontProviders.CreateDefault()));
        int[] pages = new int[words];
        for (int i = 0; i < doc.PageCount; i++)
        {
            RectF region = doc.GetPage(i).ContentRegion;
            var list = new DisplayList();
            doc.PaintContent(list, region.X, region.Y);
            RgbaImage image = DisplayListRasterizer.Render(list, 300, 300);
            var seen = new bool[words];
            for (int p = 0; p < image.Pixels.Length; p += 4)
            {
                if (image.Pixels[p] == 250 && image.Pixels[p + 2] == 1 && image.Pixels[p + 1] % 40 == 0 && image.Pixels[p + 1] / 40 < words)
                {
                    seen[image.Pixels[p + 1] / 40] = true;
                }
            }

            for (int w = 0; w < words; w++)
            {
                pages[w] += seen[w] ? 1 : 0;
            }
        }

        return pages;
    }

    [Theory]
    // A float and a shifted box in a cell beside an empty one.
    [InlineData("<div style='height:630px;margin-top:30px'></div><table><div style='margin-bottom:200px'>w0</div><td rowspan=2><div>w1</div>" +
        "<div style='height:630px;float:left'>w2</div><div style='position:relative;top:30px'></div></td><td></td></table>", 3)]
    // A table that runs over the foot of a column, with a cell that holds only an empty multi-column box.
    [InlineData("<div style='columns:3;height:400px'><div style='height:280px'></div><div style='height:630px'></div><table><td rowspan=2>" +
        "<div style='columns:2;height:150px'></div></td><td><div style='height:90px;margin-bottom:200px'>w0</div></td><div style='height:90px'></div></table></div>", 1)]
    // A grid taller than the page with a float in it.
    [InlineData("<div style='height:241px'></div><table><td><div style='display:grid'><div style='height:630px'></div><div style='float:left'>w0<div>w1</div></div>" +
        "<div></div></div></td><td></td></table>", 2)]
    // A header group taller than the page, in a table inside a cell.
    [InlineData("<table><td><div style='margin-top:30px'>w0</div></td><td><table><div style='height:630px'></div><thead><td>" +
        "<div style='height:630px;margin-top:30px'></div></td></thead><tbody><td rowspan=2><div style='height:20px;margin-bottom:200px'></div>" +
        "<div style='height:40px'></div><div style='height:40px'></div><div style='height:630px;margin-bottom:200px'></div></td></tbody><td>w1</td></table></td></table>", 2)]
    // A cell that spans into a row of plain content.
    [InlineData("<div style='border:5px solid'><div style='margin-bottom:200px'></div></div><table><td rowspan=2><div style='height:340px'></div>" +
        "<div style='padding:10px'><div style='height:20px;width:70px'>w0 w1 w2 w3 w4 w5 w6</div></div></td><tr><td><div></div></td></tr></table>", 7)]
    public void EveryWordIsOnAPage(string body, int words)
    {
        Assert.DoesNotContain(0, PagesShowing(body, words));
    }

    // Rows after a header group taller than the page are printed once.
    [Fact]
    public void WhatFollowsAHeaderTallerThanThePageIsPrintedOnce()
    {
        const string body = "<table><thead><td><div style='height:630px;padding:40px 0'></div></td></thead><td rowspan=2><div style='height:280px'></div>" +
            "<div>w0</div>w1</td><tfoot><td><div style='height:20px;padding:40px 0;margin-top:-30px'></div></td></tfoot></table><div style='height:40px;float:right'>w2</div>";
        Assert.Equal([1, 1, 1], PagesShowing(body, 3));
    }
}
