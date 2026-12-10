using System.IO;
using OneRender.Image;
using OneRender.Interaction;
using OneRender.Painting;
using OneRender.Style;
using RecursiveAI.OneHtml.Mutation;
using Xunit;

namespace OneRender.Tests;

// CSS UI 4 §5.1 resize: the computed value, the handle, and dragging it.
public class ResizeTests
{
    private static void Drag(InteractivePage p, double x0, double y0, double x1, double y1)
    {
        p.HandlePointer(new PointerInput { Action = PointerAction.Move, X = x0, Y = y0, Time = 1 });
        p.HandlePointer(new PointerInput { Action = PointerAction.Down, X = x0, Y = y0, Button = 0, Buttons = MouseButtons.Primary, Time = 2 });
        p.HandlePointer(new PointerInput { Action = PointerAction.Move, X = (x0 + x1) / 2, Y = (y0 + y1) / 2, Buttons = MouseButtons.Primary, Time = 3 });
        p.HandlePointer(new PointerInput { Action = PointerAction.Move, X = x1, Y = y1, Buttons = MouseButtons.Primary, Time = 4 });
        p.HandlePointer(new PointerInput { Action = PointerAction.Up, X = x1, Y = y1, Button = 0, Time = 5 });
    }

    [Fact]
    public void ResizeIsComputedAndOnlyATextareaHasItByDefault()
    {
        InteractivePage p = Ix.Page("<textarea id=t></textarea><div id=d style='resize:vertical;overflow:auto'></div><p id=n></p>", 400, 300);
        Assert.Equal("both", p.GetResolvedValue(Ix.Id(p, "t"), "resize"));
        Assert.Equal("vertical", p.GetResolvedValue(Ix.Id(p, "d"), "resize"));
        Assert.Equal("none", p.GetResolvedValue(Ix.Id(p, "n"), "resize"));
    }

    [Fact]
    public void DraggingABoxHandleSetsItsInlineSize()
    {
        InteractivePage p = Ix.Page("<div id=d style='resize:both;overflow:auto;width:100px;height:80px;border:1px solid'>x</div>", 400, 300);
        Layout.Rect r = p.Layout.GetBoundingClientRect(Ix.Id(p, "d"));
        Drag(p, r.X + r.Width - 5, r.Y + r.Height - 5, r.X + r.Width + 45, r.Y + r.Height + 25);
        Layout.Rect after = p.Layout.GetBoundingClientRect(Ix.Id(p, "d"));
        Assert.Equal(r.Width + 50, after.Width);
        Assert.Equal(r.Height + 30, after.Height);
        Assert.Equal("150px", p.GetResolvedValue(Ix.Id(p, "d"), "width"));
    }

    [Fact]
    public void AHorizontalHandleChangesOnlyTheWidthAndMinAndMaxHold()
    {
        InteractivePage p = Ix.Page("<div id=d style='resize:horizontal;overflow:hidden;width:100px;height:80px;min-width:60px;max-width:130px;box-sizing:border-box'></div>", 400, 300);
        Layout.Rect r = p.Layout.GetBoundingClientRect(Ix.Id(p, "d"));
        Drag(p, r.X + r.Width - 5, r.Y + r.Height - 5, r.X + r.Width + 200, r.Y + r.Height + 40);
        Layout.Rect big = p.Layout.GetBoundingClientRect(Ix.Id(p, "d"));
        Assert.Equal(130, big.Width);
        Assert.Equal(80, big.Height);
        Drag(p, big.X + big.Width - 5, big.Y + big.Height - 5, big.X - 300, big.Y + 40);
        Assert.Equal(60, p.Layout.GetBoundingClientRect(Ix.Id(p, "d")).Width);
    }

    [Fact]
    public void ATextareaResizesAndKeepsItsOtherInlineStyle()
    {
        InteractivePage p = Ix.Page("<textarea id=t style='color:red' rows=3 cols=20></textarea>", 400, 300);
        Layout.Rect r = p.Layout.GetBoundingClientRect(Ix.Id(p, "t"));
        Drag(p, r.X + r.Width - 4, r.Y + r.Height - 4, r.X + r.Width + 36, r.Y + r.Height + 16);
        Layout.Rect after = p.Layout.GetBoundingClientRect(Ix.Id(p, "t"));
        Assert.Equal(r.Width + 40, after.Width);
        Assert.Equal(r.Height + 20, after.Height);
        Assert.Equal("rgb(255, 0, 0)", p.GetResolvedValue(Ix.Id(p, "t"), "color"));
        Assert.Equal(CursorKind.SeResize, p.GetCursor(after.X + after.Width - 4, after.Y + after.Height - 4).Kind);
    }

    [Fact]
    public void NoneAndVisibleOverflowHaveNoHandle()
    {
        InteractivePage p = Ix.Page("<div id=a style='resize:none;overflow:auto;width:100px;height:80px'></div><div id=b style='resize:both;width:100px;height:80px'></div>", 400, 300);
        foreach (string id in new[] { "a", "b" })
        {
            Layout.Rect r = p.Layout.GetBoundingClientRect(Ix.Id(p, id));
            Assert.False(p.IsOverResizeHandle(r.X + r.Width - 5, r.Y + r.Height - 5));
        }
    }

    [Fact]
    public void ABoxHandleIsPaintedAboveItsContent()
    {
        InteractivePage p = Ix.Page("<div style='resize:both;overflow:auto;width:100px;height:80px'><div style='height:300px;background:#00f'></div></div>", 400, 300);
        var list = new DisplayList();
        p.Page.Paint(list);
        int lines = 0;
        for (int i = 0; i < list.Count; i++)
        {
            if (list[i].Kind == ItemKind.FillPath && list[i].Paint.Color is { R: < 0.1f, A: > 0.55f and < 0.65f })
            {
                lines++;
            }
        }

        Assert.True(lines >= 1, "the dark stroke of the handle");
    }

    // The handle against Chrome's own (testdata/resize, a probe page captured at 1x): the 16 px square at the bottom right of each box, mean absolute
    // difference per channel.
    [Theory]
    [InlineData("t")]
    [InlineData("a")]
    [InlineData("h")]
    [InlineData("n")]
    public void TheHandleLooksLikeChromes(string id)
    {
        string html = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "testdata", "resize", "probe.html"));
        var md = MutableDocument.Parse(html);
        InteractivePage p = InteractivePage.Create(md, new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 380, ViewportHeight = 220 });
        var painter = new Painter();
        var list = new RetainedDisplayList();
        p.Repaint(painter, list, new PaintOptions(380, 220) { Fonts = FontProviders.CreateDefault() });
        RgbaImage ours = DisplayListRasterizer.Render(list.Current, 380, 220, new RasterOptions());
        if (Environment.GetEnvironmentVariable("ONERENDER_DUMP") is { Length: > 0 } dump)
        {
            File.WriteAllBytes(Path.Combine(dump, "ours-resize.png"), ours.ToPng());
        }

        OneImage.Image chrome = OneImage.Image.Load(Path.Combine(AppContext.BaseDirectory, "testdata", "resize", "chrome-resize.png"));
        OneImage.Rgba32[] px = chrome.ToArray<OneImage.Rgba32>();
        Layout.Rect r = p.Layout.GetBoundingClientRect(Ix.Id(p, id));
        int x0 = (int)Math.Round(r.X + r.Width) - 16, y0 = (int)Math.Round(r.Y + r.Height) - 16;
        double sum = 0;
        for (int row = y0; row < y0 + 15; row++)
        {
            for (int col = x0; col < x0 + 15; col++)
            {
                int i = (row * 380) + col;
                sum += Math.Abs(px[i].R - ours.Pixels[i * 4]) + Math.Abs(px[i].G - ours.Pixels[(i * 4) + 1]) + Math.Abs(px[i].B - ours.Pixels[(i * 4) + 2]);
            }
        }

        double mean = sum / (15 * 15 * 3);
        Assert.True(mean < 2.0, id + " handle mean difference " + mean);
    }

    // A right-to-left box has its handle in the bottom left corner (Chrome's capture of testdata/resize/rtl-probe.html): same look mirrored, same mean difference bound.
    [Theory]
    [InlineData("t")]
    [InlineData("a")]
    [InlineData("n")]
    public void TheHandleOfARightToLeftBoxIsAtTheLeftAndLooksLikeChromes(string id)
    {
        string html = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "testdata", "resize", "rtl-probe.html"));
        var md = MutableDocument.Parse(html);
        InteractivePage p = InteractivePage.Create(md, new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 380, ViewportHeight = 220 });
        var painter = new Painter();
        var list = new RetainedDisplayList();
        p.Repaint(painter, list, new PaintOptions(380, 220) { Fonts = FontProviders.CreateDefault() });
        RgbaImage ours = DisplayListRasterizer.Render(list.Current, 380, 220, new RasterOptions());
        if (Environment.GetEnvironmentVariable("ONERENDER_DUMP") is { Length: > 0 } dump)
        {
            File.WriteAllBytes(Path.Combine(dump, "ours-resize-rtl.png"), ours.ToPng());
        }

        OneImage.Image chrome = OneImage.Image.Load(Path.Combine(AppContext.BaseDirectory, "testdata", "resize", "chrome-resize-rtl.png"));
        OneImage.Rgba32[] px = chrome.ToArray<OneImage.Rgba32>();
        Layout.Rect r = p.Layout.GetBoundingClientRect(Ix.Id(p, id));
        int x0 = (int)Math.Round(r.X) + 1, y0 = (int)Math.Round(r.Y + r.Height) - 16;
        double sum = 0;
        for (int row = y0; row < y0 + 15; row++)
        {
            for (int col = x0; col < x0 + 15; col++)
            {
                int i = (row * 380) + col;
                sum += Math.Abs(px[i].R - ours.Pixels[i * 4]) + Math.Abs(px[i].G - ours.Pixels[(i * 4) + 1]) + Math.Abs(px[i].B - ours.Pixels[(i * 4) + 2]);
            }
        }

        double mean = sum / (15 * 15 * 3);
        Assert.True(mean < 2.0, id + " handle mean difference " + mean);
        Assert.True(p.IsOverResizeHandle(r.X + 4, r.Y + r.Height - 4));
        Assert.False(p.IsOverResizeHandle(r.X + r.Width - 4, r.Y + r.Height - 4));
    }

    [Fact]
    public void DraggingTheLeftHandleOfARightToLeftBoxLeftwardsWidensIt()
    {
        InteractivePage p = Ix.Page("<div dir=rtl><div id=d style='resize:both;overflow:auto;width:100px;height:80px;border:1px solid'>x</div></div>", 400, 300);
        Layout.Rect r = p.Layout.GetBoundingClientRect(Ix.Id(p, "d"));
        Drag(p, r.X + 5, r.Y + r.Height - 5, r.X - 35, r.Y + r.Height + 15);
        Layout.Rect after = p.Layout.GetBoundingClientRect(Ix.Id(p, "d"));
        Assert.Equal(r.Width + 40, after.Width);
        Assert.Equal(r.Height + 20, after.Height);
    }
}
