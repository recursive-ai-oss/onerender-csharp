using System.Linq;
using OneRender.Image;
using OneRender.Interaction;
using OneRender.Painting;
using RecursiveAI.OneHtml.Mutation;
using Xunit;

namespace OneRender.Tests;

/// <summary>
/// Content in an svg's <c>foreignObject</c> is painted once, where it stands, after the page around it was laid out again: the
/// layout, the patched display list and the pixels equal those of a fresh page.
/// </summary>
public class SvgForeignObjectReuseTests
{
    private const int Width = 320, Height = 200;

    private static string Item(int n, string scale) =>
        "<a class=i><svg style='width:32px;height:30px;display:block;position:relative;overflow:hidden'><g transform='translate(0.5,0.5)'><rect width=30 height=15 fill=none stroke=black /></g>" +
        "<g><g transform='scale(" + scale + ")'><foreignObject style='overflow:visible' width='200%' height='200%'>" +
        "<div style='display:flex;align-items:unsafe center;justify-content:unsafe center;width:58px;height:1px;padding-top:30px;margin-left:3px'>" +
        "<div style='text-align:center;font:12px/1.2 sans-serif'>T" + n + "</div></div></foreignObject></g></g></svg></a>";

    private static InteractivePage Make(MutableDocument md) =>
        InteractivePage.Create(md, new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = Width, ViewportHeight = Height });

    private static string Runs(DisplayList list) =>
        string.Join(' ', Enumerable.Range(0, list.Count).Where(i => list[i].Kind == ItemKind.GlyphRun).Select(i => list[i].RootBounds.ToString()).Order(StringComparer.Ordinal));

    [Theory]
    [InlineData("a.i{display:inline-block;width:34px;height:32px;overflow:hidden}", "0.5", 1f)]
    [InlineData("a.i{display:block;width:34px;height:32px}", "1", 1f)]
    [InlineData("a.i{float:left;width:34px;height:32px}", "0.37", 2f)]
    [InlineData("a.i{display:inline-block;width:34px;height:32px;position:relative}", "0.5", 1.5f)]
    public void IsPaintedOnceAfterEdits(string css, string scale, float ratio)
    {
        for (int seed = 0; seed < 12; seed++)
        {
            var random = new Random(seed);
            string items = string.Concat(Enumerable.Range(0, 6).Select(n => Item(n, scale)));
            var md = MutableDocument.Parse("<!DOCTYPE html><style>" + css + "</style><body style='margin:0'>" +
                "<div id=bar style='width:200px;height:150px;overflow:auto'><div id=h>title</div><div id=c>" + items + "</div><div id=d></div></div><p id=p>x</p>");
            InteractivePage p = Make(md);
            var painter = new Painter();
            var live = new RetainedDisplayList();
            var options = new PaintOptions(Width, Height) { Scroll = p.Page.Scroll, DevicePixelRatio = ratio };
            p.Repaint(painter, live, options);
            MutableNode body = md.Root.LastChild.LastChild, bar = body.FirstChild, h = bar.FirstChild, c = h.NextSibling, d = c.NextSibling, para = bar.NextSibling;
            var trail = new List<int>();
            for (int step = 0; step < 20; step++)
            {
                int op = random.Next(9);
                trail.Add(op);
                MutableNode item = c.FirstChild;
                for (int j = random.Next(8); j > 0 && !item.IsNull && !item.NextSibling.IsNull; j--)
                {
                    item = item.NextSibling;
                }

                switch (op)
                {
                    case 0: h.SetAttribute("style", "height:" + random.Next(5, 40) + "px"); break;
                    case 1: para.FirstChild.SetData("y" + step); break;
                    case 2 when !item.IsNull: c.AppendChild(item.CloneNode(true)); break;
                    case 3 when !item.IsNull: item.Remove(); break;
                    case 4: bar.SetAttribute("class", "k" + step); break;
                    case 5: d.AppendChild(md.CreateElement("div")).AppendChild(md.CreateTextNode("more")); break;
                    case 6 when !item.IsNull: item.SetAttribute("title", "t" + step); break;
                    case 7: c.SetAttribute("style", random.Next(2) == 0 ? "display:none" : "width:" + random.Next(60, 200) + "px"); break;
                    case 8 when !item.IsNull: item.SetAttribute("style", "opacity:0." + random.Next(2, 9)); break;
                }

                if (random.Next(2) == 0)
                {
                    continue;
                }

                p.Repaint(painter, live, options);
                InteractivePage fresh = Make(md);
                var expected = new RetainedDisplayList();
                fresh.Repaint(new Painter(), expected, new PaintOptions(Width, Height) { Scroll = fresh.Page.Scroll, DevicePixelRatio = ratio });
                string where = $"seed {seed}, changes {string.Join(' ', trail)}";
                Assert.True(p.Page.Fragments.Dump() == fresh.Page.Fragments.Dump(), where + ": layout");
                Assert.True(Runs(expected.Current) == Runs(live.Current), where + $": text at {Runs(live.Current)}, not {Runs(expected.Current)}");
                var raster = new RasterOptions { DevicePixelRatio = ratio };
                int w = (int)(Width * ratio), ht = (int)(Height * ratio);
                Assert.True(DisplayListRasterizer.Render(expected.Current, w, ht, raster).Pixels.SequenceEqual(DisplayListRasterizer.Render(live.Current, w, ht, raster).Pixels), where + ": pixels");
            }
        }
    }
}
