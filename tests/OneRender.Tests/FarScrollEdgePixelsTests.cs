using System.Collections.Generic;
using System.Linq;
using OneRender.Image;
using OneRender.Interaction;
using OneRender.Painting;
using OneRender.TestSupport;
using OneRender.Layout;
using RecursiveAI.OneHtml;
using Xunit;

namespace OneRender.Tests;

/// <summary>
/// Box edges land on whole device pixels however far down a long table the viewport is: a table of flat colour cells shows only its own
/// colours, never a blend of two at an edge.
/// </summary>
public class FarScrollEdgePixelsTests
{
    private static readonly string[] Palette = { "#ef4444", "#22c55e", "#3b82f6", "#eab308", "#a855f7", "#14b8a6" };

    private static string Page(int rows, bool fixedLayout)
    {
        var sb = new System.Text.StringBuilder();
        for (int i = 0; i < rows; i++)
        {
            sb.Append("<tr style='height:20px'><td style='width:120px;padding:0;background-color:").Append(Palette[i % 6])
              .Append("'></td><td style='width:80px;padding:0;background-color:").Append(Palette[(i / 6) % 6])
              .Append("'></td><td style='width:60px;padding:0;background-color:#e4e4e7'></td></tr>");
        }

        string style = "border-collapse:separate;border-spacing:0" + (fixedLayout ? ";table-layout:fixed;width:360px" : "");
        return "<body style='margin:0;background:#ffffff'><div id=bar style='height:40px'></div><div id=sc style='height:680px;overflow:auto;scrollbar-width:none'>" +
               "<table id=t style='" + style + "'><tbody>" + sb + "</tbody></table></div></body>";
    }

    [Theory]
    [InlineData(false, 20000)]
    [InlineData(true, 20000)]
    [InlineData(false, 100000)]
    [InlineData(true, 100000)]
    public void TheLastRowsOfALongTablePaintOnlyTheirOwnColours(bool fixedLayout, int rows)
    {
        var fonts = FontProviders.CreateDefault();
        var page = InteractivePage.Create(Page(rows, fixedLayout), new HtmlPageOptions(fonts) { ViewportWidth = 960, ViewportHeight = 720, Scrollbars = ScrollbarMode.Hidden });
        var painter = new Painter();
        var list = new RetainedDisplayList();
        var options = new PaintOptions(960, 720) { Fonts = fonts, Scroll = page.Page.Scroll, Images = new ImageStore(_ => null) };
        page.Repaint(painter, list, in options);
        page.HandlePointer(Ix.Down(100, 300));
        page.HandlePointer(Ix.Up(100, 300));
        InputOutcome oc = page.HandleKey(Ix.Key("End"));
        Assert.True((oc & InputOutcome.Scrolled) != 0);
        if (painter.PatchScroll(list) < 0)
        {
            page.Repaint(painter, list, in options);
        }

        page.Repaint(painter, list, in options);
        var s = DisplayListRasterizer.Render(list.Current, 960, 720, new RasterOptions { DevicePixelRatio = 1f });
        var seen = new HashSet<uint>();
        for (int y = 40; y < 720; y++)
        {
            for (int x = 0; x < 260; x++)
            {
                int o = ((y * 960) + x) * 4;
                seen.Add((uint)(s.Pixels[o] << 16 | s.Pixels[o + 1] << 8 | s.Pixels[o + 2]));
            }
        }

        // The six palette colours and the grey third column, nothing between them.
        Assert.True(seen.Count <= 7, $"{seen.Count} distinct colours: " + string.Join(",", seen.Select(c => c.ToString("x6"))));
    }
}
