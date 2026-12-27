using System;
using System.Text;
using OneRender.Image;
using OneRender.Interaction;
using OneRender.Painting;
using OneRender.Tree;
using Xunit;

namespace OneRender.Tests;

/// <summary>
/// A paint leaves out what a scroll container cannot show (text and boxes more than a page beyond its visible band). The pixels a host
/// shows must still be a fresh paint's at every scroll position, edit and size, and a paint that leaves nothing out is the reference.
/// </summary>
public class ScrollCullTests
{
    private const int W = 600, H = 420;

    private static byte[] Pixels(DisplayList list) => DisplayListRasterizer.Render(list, W, H, new RasterOptions { Background = PaintColor.White }).Pixels;

    private static string RowsPage(int rows)
    {
        var sb = new StringBuilder("<!DOCTYPE html><html><head><style>body{margin:0}.r{display:flex;gap:6px;height:24px;padding:2px 4px;border-bottom:1px solid #ddd;box-sizing:border-box}" +
            ".sh{box-shadow:0 2px 6px rgba(0,0,0,.4)}.ts{text-shadow:2px 2px 3px #f00}.rel{position:relative;top:3px}.ab{position:absolute;right:2px;top:2px;width:30px;height:10px;background:#09f}" +
            ".in{height:70px;overflow:auto;border:1px solid #888}.hd{position:sticky;top:0;background:#fe0;height:20px;z-index:2}.tr{transform:rotate(1deg)}</style></head>" +
            "<body><div id=s style='overflow:auto;width:480px;height:360px;margin:10px'><div class=hd>sticky header</div>");
        for (int i = 0; i < rows; i++)
        {
            string cls = i % 37 == 5 ? " sh" : i % 41 == 7 ? " ts" : i % 43 == 9 ? " rel" : i % 47 == 11 ? " tr" : "";
            sb.Append("<div class='r").Append(cls).Append("'><span style='flex:1'>Item number ").Append(i).Append("</span><span>").Append(i % 97).Append("</span><button>Open</button>");
            if (i % 29 == 3)
            {
                sb.Append("<span class=ab></span>");
            }

            sb.Append("</div>");
            if (i % 113 == 50)
            {
                sb.Append("<div class=in id=in").Append(i).Append('>');
                for (int j = 0; j < 120; j++)
                {
                    sb.Append("<div>inner ").Append(j).Append("</div>");
                }

                sb.Append("</div>");
            }
        }

        return sb.Append("</div></body></html>").ToString();
    }

    private static Box BoxOf(HtmlPage page, string id) =>
        page.Boxes.PrincipalBox(page.Styled.FindBySource(page.Document.GetElementById(id).Index));

    private static DisplayList Reference(HtmlPage page, PaintOptions options)
    {
        var list = new DisplayList();
        Painter.DisableCulling = true;
        try
        {
            new Painter().Paint(page.Fragments, list, options);
        }
        finally
        {
            Painter.DisableCulling = false;
        }

        return list;
    }

    [Fact]
    public void AScrolledListShowsAFreshPaintAtEveryPositionAndLeavesOutWhatIsFarAway()
    {
        HtmlPage page = HtmlPage.Create(RowsPage(3000), new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = W, ViewportHeight = H });
        var options = new PaintOptions(W, H) { Scroll = page.Scroll };
        Box s = BoxOf(page, "s");
        var painter = new Painter();
        var retained = new RetainedDisplayList();
        painter.Paint(page.Fragments, retained, options);
        DisplayList whole = Reference(page, options);
        Assert.True(retained.Current.Count * 8 < whole.Count, $"culled {retained.Current.Count} of {whole.Count} items");
        Assert.Equal(Pixels(whole), Pixels(retained.Current));

        var rng = new Random(7);
        double y = 0;
        int healed = 0, moved = 0;
        for (int step = 0; step < 60; step++)
        {
            double to = step % 3 == 0 ? rng.Next(0, 75000) : Math.Max(0, y + rng.Next(-300, 300) + ((step % 5 == 1) ? rng.Next(-3000, 3000) : 0));
            y = to;
            page.Scroll.SetOffset(s, 0, y);
            if (rng.Next(4) == 0)
            {
                page.Scroll.SetOffset(BoxOf(page, "in50"), 0, rng.Next(0, 3000));
            }

            DisplayList before = retained.Current;
            int changed = painter.PatchScroll(retained);
            Assert.True(changed >= 0, "a retained list is always brought up to date");
            if (!ReferenceEquals(before, retained.Current))
            {
                healed++;
            }
            else
            {
                moved++;
            }

            Assert.Equal(Pixels(Reference(page, options)), Pixels(retained.Current));
        }

        Assert.True(healed > 5 && moved > 5, $"healed {healed}, moved {moved}");
    }

    [Fact]
    public void AScrollPastTheMarginOfAPaintThatLeftNothingOutStillShowsAFreshPaint()
    {
        // A positioned scroller whose positioned child overflows it: nothing is far enough away at position 0 to be left out, and at the end
        // of its range the first line is. The patched list keeps it (clipped away); the pixels are those of a fresh paint (found by the fuzzer).
        HtmlPage page = HtmlPage.Create("<v id=v style='position:absolute;overflow:auto'><div style=position:absolute>$$$$$$$$$$$$$$$$$<v></div>",
            new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = W, ViewportHeight = H });
        var options = new PaintOptions(W, H) { Scroll = page.Scroll };
        var painter = new Painter();
        var retained = new RetainedDisplayList();
        painter.Paint(page.Fragments, retained, options);
        foreach (double y in new[] { 94.0, 192, 290, 0 })
        {
            page.Scroll.SetOffset(BoxOf(page, "v"), 0, y);
            Assert.True(painter.PatchScroll(retained) >= 0);
            Assert.Equal(Pixels(Reference(page, options)), Pixels(retained.Current));
        }
    }

    [Fact]
    public void AScrollInsideTheMarginOnlyMovesTheContent()
    {
        HtmlPage page = HtmlPage.Create(RowsPage(3000), new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = W, ViewportHeight = H });
        var options = new PaintOptions(W, H) { Scroll = page.Scroll };
        Box s = BoxOf(page, "s");
        var painter = new Painter();
        var retained = new RetainedDisplayList();
        page.Scroll.SetOffset(s, 0, 20000);
        painter.Paint(page.Fragments, retained, options);
        int count = retained.Current.Count;
        for (int i = 1; i <= 10; i++)
        {
            page.Scroll.SetOffset(s, 0, 20000 + (i * 30));
            DisplayList before = retained.Current;
            Assert.True(painter.PatchScroll(retained) > 0);
            Assert.Same(before, retained.Current);
            Assert.Equal(count, retained.Current.Count);
        }

        // A plain list has no way to be painted again by the painter: it is told to.
        var plain = new DisplayList();
        var other = new Painter();
        other.Paint(page.Fragments, plain, options);
        page.Scroll.SetOffset(s, 0, 60000);
        Assert.Equal(-1, other.PatchScroll(plain));
    }

    private static InteractivePage Editor(int lines, out Painter painter, out RetainedDisplayList list, out PaintOptions options)
    {
        var sb = new StringBuilder("<!DOCTYPE html><html><body style='margin:0'><textarea id=ta style='width:560px;height:300px;font:13px monospace'>");
        for (int i = 0; i < lines; i++)
        {
            sb.Append("Line ").Append(i).Append(": the quick brown fox jumps over the lazy dog\n");
        }

        sb.Append("</textarea></body></html>");
        var fonts = FontProviders.CreateDefault();
        InteractivePage p = InteractivePage.Create(sb.ToString(), new HtmlPageOptions(fonts) { ViewportWidth = W, ViewportHeight = H });
        painter = new Painter();
        list = new RetainedDisplayList();
        options = new PaintOptions(W, H) { Fonts = fonts, Scroll = p.Page.Scroll };
        p.Repaint(painter, list, in options);
        return p;
    }

    private static void Key(InteractivePage p, string key)
    {
        p.HandleKey(new KeyInput { Down = true, Key = key, Code = key });
        p.HandleKey(new KeyInput { Down = false, Key = key, Code = key });
    }

    [Fact]
    public void EditingAHugeTextareaShowsAFreshPaintAfterEveryEditAndScroll()
    {
        InteractivePage p = Editor(4000, out Painter painter, out RetainedDisplayList list, out PaintOptions options);
        var host = p.Page.Document.Root.QuerySelectorAll("textarea")[0];
        p.Focus(host);
        var rng = new Random(11);
        int len = p.GetValue(host).Length;
        double t = 100;
        for (int step = 0; step < 60; step++)
        {
            int at = step % 7 == 0 ? rng.Next(0, len) : Math.Clamp(p.GetValue(host).Length / 2 + rng.Next(-400, 400), 0, p.GetValue(host).Length);
            if (step % 4 == 0)
            {
                p.SetSelection(host, at, at);
            }

            switch (step % 6)
            {
                case 0: Key(p, "Enter"); break;
                case 1: Key(p, "Backspace"); break;
                case 2: p.InsertText("a\nb\nc\nd\ne\n", t += 30); break;
                case 3: p.InsertText("x", t += 30); break;
                case 4:
                    for (int k = 0; k < 1 + rng.Next(40); k++)
                    {
                        Key(p, "ArrowDown");
                    }

                    break;
                default:
                    InputOutcome o = p.HandleWheel(new WheelInput { X = 100, Y = 100, DeltaY = rng.Next(-4000, 4000) });
                    break;
            }

            p.Repaint(painter, list, in options);
            painter.PatchScroll(list);
            byte[] shown = DisplayListRasterizer.Render(list.Current, W, H, new RasterOptions { Background = PaintColor.White }).Pixels;

            Painter.DisableCulling = true;
            try
            {
                var freshList = new RetainedDisplayList();
                p.Repaint(new Painter(), freshList, in options);
                byte[] fresh = DisplayListRasterizer.Render(freshList.Current, W, H, new RasterOptions { Background = PaintColor.White }).Pixels;
                Assert.True(fresh.AsSpan().SequenceEqual(shown), "step " + step + " (" + (step % 6) + ") differs from a paint that leaves nothing out");
            }
            finally
            {
                Painter.DisableCulling = false;
            }
        }

        Assert.True(list.Current.Count < 1500, "items " + list.Current.Count);
    }

    [Fact]
    public void ResizingAScrolledListShowsAFreshPaint()
    {
        var fonts = FontProviders.CreateDefault();
        InteractivePage p = InteractivePage.Create(RowsPage(2000), new HtmlPageOptions(fonts) { ViewportWidth = W, ViewportHeight = H });
        var painter = new Painter();
        var list = new RetainedDisplayList();
        var options = new PaintOptions(W, H) { Fonts = fonts, Scroll = p.Page.Scroll };
        p.Repaint(painter, list, in options);
        var rng = new Random(3);
        for (int step = 0; step < 20; step++)
        {
            p.HandleWheel(new WheelInput { X = 100, Y = 100, DeltaY = rng.Next(-6000, 9000) });
            painter.PatchScroll(list);
            if (step % 3 == 2)
            {
                int w = 500 + rng.Next(150), h = 380 + rng.Next(80);
                p.Resize(w, h);
                options = new PaintOptions(w, h) { Fonts = fonts, Scroll = p.Page.Scroll };
                p.Repaint(painter, list, in options);
            }

            byte[] shown = DisplayListRasterizer.Render(list.Current, (int)options.ViewportWidth, (int)options.ViewportHeight, new RasterOptions { Background = PaintColor.White }).Pixels;
            Painter.DisableCulling = true;
            try
            {
                var fresh = new RetainedDisplayList();
                p.Repaint(new Painter(), fresh, in options);
                byte[] expected = DisplayListRasterizer.Render(fresh.Current, (int)options.ViewportWidth, (int)options.ViewportHeight, new RasterOptions { Background = PaintColor.White }).Pixels;
                Assert.True(expected.AsSpan().SequenceEqual(shown), "step " + step);
            }
            finally
            {
                Painter.DisableCulling = false;
            }
        }
    }
}
