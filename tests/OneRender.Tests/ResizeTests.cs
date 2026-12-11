using System.IO;
using OneRender.Image;
using OneRender.Interaction;
using OneRender.Painting;
using OneRender.Style;
using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Mutation;
using RecursiveAI.OneHtml.Css;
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

    private static PointerInput Finger(PointerAction a, double x, double y, double t, int id = 1) =>
        new() { Action = a, X = x, Y = y, Time = t, PointerType = "touch", PointerId = id, Button = 0, Buttons = a == PointerAction.Up ? MouseButtons.None : MouseButtons.Primary };

    private static void FingerDrag(InteractivePage p, double x0, double y0, double x1, double y1)
    {
        p.HandlePointer(Finger(PointerAction.Down, x0, y0, 2));
        for (int i = 1; i <= 4; i++)
        {
            p.HandlePointer(Finger(PointerAction.Move, x0 + ((x1 - x0) * i / 4), y0 + ((y1 - y0) * i / 4), 2 + i));
        }

        p.HandlePointer(Finger(PointerAction.Up, x1, y1, 8));
    }

    // A finger grabs the handle from a 31 px square in the corner, measured from a mobile browser; a mouse still needs the 15 px one.
    [Fact]
    public void AFingerResizesATextareaFromWellInsideTheCornerAndTheMouseCannot()
    {
        const string Html = "<style>body{margin:0;height:2000px}</style><textarea id=t style='margin:20px;width:200px;height:100px;box-sizing:border-box'></textarea>";
        InteractivePage p = Ix.Page(Html, 400, 300);
        Layout.Rect r = p.Layout.GetBoundingClientRect(Ix.Id(p, "t"));
        double x = r.X + r.Width - 25, y = r.Y + r.Height - 25;
        Assert.False(p.IsOverResizeHandle(x, y));
        Drag(p, x, y, x + 40, y + 30);
        Assert.Equal(r.Width, p.Layout.GetBoundingClientRect(Ix.Id(p, "t")).Width);

        FingerDrag(p, x, y, x + 40, y + 30);
        Layout.Rect after = p.Layout.GetBoundingClientRect(Ix.Id(p, "t"));
        Assert.Equal(r.Width + 40, after.Width);
        Assert.Equal(r.Height + 30, after.Height);
    }

    [Fact]
    public void AFingerOnTheHandleDoesNotScrollSelectOrReachThePage()
    {
        const string Html = "<style>body{margin:0;height:2000px}</style><textarea id=t style='margin:20px;width:200px;height:100px;box-sizing:border-box'>some text</textarea>";
        InteractivePage p = Ix.Page(Html, 400, 300);
        var seen = new List<string>();
        foreach (string type in new[] { "pointerdown", "pointermove", "pointerup", "pointercancel", "touchstart", "touchmove", "touchend", "mousedown", "click" })
        {
            p.Events.AddEventListener(EventTarget.Window, type, e => seen.Add(e.Type), new EventListenerOptions { Capture = true });
        }

        Layout.Rect r = p.Layout.GetBoundingClientRect(Ix.Id(p, "t"));
        double x = r.X + r.Width - 20, y = r.Y + r.Height - 20;
        FingerDrag(p, x, y, x + 30, y + 60);
        Assert.Empty(seen);
        Assert.Equal(0, p.Scroll.ViewportY);
        Assert.Equal(r.Width + 30, p.Layout.GetBoundingClientRect(Ix.Id(p, "t")).Width);
    }

    [Fact]
    public void AFingerJustOutsideTheCornerOrBeyondItsSquareDoesNotResize()
    {
        const string Html = "<style>body{margin:0;height:2000px}</style><div id=d style='margin:20px;width:200px;height:100px;box-sizing:border-box;resize:both;overflow:auto'>x</div>";
        InteractivePage p = Ix.Page(Html, 400, 300);
        Layout.Rect r = p.Layout.GetBoundingClientRect(Ix.Id(p, "d"));
        FingerDrag(p, r.X + r.Width - 40, r.Y + r.Height - 40, r.X + r.Width, r.Y + r.Height);
        FingerDrag(p, r.X + r.Width + 3, r.Y + r.Height + 3, r.X + r.Width + 40, r.Y + r.Height + 40);
        Assert.Equal(r.Width, p.Layout.GetBoundingClientRect(Ix.Id(p, "d")).Width);
        Assert.Equal(r.Height, p.Layout.GetBoundingClientRect(Ix.Id(p, "d")).Height);
    }

    // A phone has no fine pointer: its browsers draw no handle and offer no resize (checked in a touch-emulating Chrome, where computed `resize`
    // stays `both`). A host with a mouse or touchpad keeps both.
    private const string TouchOnlyPage = "<style>body{margin:8px}</style><textarea id=t style='width:160px;height:80px'>hello</textarea><div id=d style='resize:both;overflow:auto;width:120px;height:60px;border:1px solid #888'>box</div>";

    private static InteractivePage Phone(string html, PointerCapability any)
    {
        var media = new MediaFeatures { PrimaryPointer = any, AnyPointer = any, Hover = HoverCapability.None, AnyHover = HoverCapability.None };
        return InteractivePage.Create(Ix.Head + html + "</body></html>", new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 300, ViewportHeight = 200, Scrollbars = OneRender.Layout.ScrollbarMode.Hidden, Media = media });
    }

    private static RgbaImage Draw(InteractivePage p)
    {
        var list = new RetainedDisplayList();
        p.Repaint(new Painter(), list, new PaintOptions(300, 200) { Fonts = FontProviders.CreateDefault() });
        return DisplayListRasterizer.Render(list.Current, 300, 200, new RasterOptions());
    }

    private static void Dump(string name, RgbaImage image)
    {
        if (Environment.GetEnvironmentVariable("ONERENDER_DUMP") is { Length: > 0 } dump)
        {
            File.WriteAllBytes(Path.Combine(dump, name), image.ToPng());
        }
    }

    // How many pixels of the box's bottom right 16 px square differ from the same square of an image painted with no handle at all.
    private static int Differing(RgbaImage a, RgbaImage b, Layout.Rect r)
    {
        int n = 0;
        for (int y = (int)Math.Round(r.Y + r.Height) - 16; y < (int)Math.Round(r.Y + r.Height); y++)
        {
            for (int x = (int)Math.Round(r.X + r.Width) - 16; x < (int)Math.Round(r.X + r.Width); x++)
            {
                int i = ((y * a.Width) + x) * 4;
                if (!a.Pixels.AsSpan(i, 4).SequenceEqual(b.Pixels.AsSpan(i, 4)))
                {
                    n++;
                }
            }
        }

        return n;
    }

    // Chrome for Android (API 35 emulator, Chrome from its Play image) paints a handle on a textarea and a box with resize and a finger
    // drags it, so a host with no fine pointer keeps both; its glyph is smaller than this one (see docs/forms.md).
    [Theory]
    [InlineData(PointerCapability.Coarse)]
    [InlineData(PointerCapability.None)]
    public void ATouchOnlyHostKeepsTheHandleAndAFingerResizesWithIt(PointerCapability any)
    {
        InteractivePage touch = Phone(TouchOnlyPage, any);
        InteractivePage mouse = Phone(TouchOnlyPage, PointerCapability.Fine);
        foreach (string id in new[] { "t", "d" })
        {
            Layout.Rect r = touch.Layout.GetBoundingClientRect(Ix.Id(touch, id));
            Assert.True(touch.IsOverResizeHandle(r.X + r.Width - 5, r.Y + r.Height - 5), id + ": the handle is there");
            FingerDrag(touch, r.X + r.Width - 5, r.Y + r.Height - 5, r.X + r.Width + 40, r.Y + r.Height + 20);
            Layout.Rect after = touch.Layout.GetBoundingClientRect(Ix.Id(touch, id));
            Assert.True(after.Width > r.Width + 30 && after.Height > r.Height + 10, id + " grew with the finger");
        }

        // The handle is painted: the same box with resize: none differs in its corner.
        InteractivePage none = Phone(TouchOnlyPage.Replace("width:160px;height:80px", "width:160px;height:80px;resize:none", StringComparison.Ordinal), any);
        Layout.Rect tr = touch.Layout.GetBoundingClientRect(Ix.Id(touch, "t"));
        Assert.True(Differing(Draw(touch), Draw(none), tr) > 8);
    }

    // Chrome for Android draws a mark of ten device pixels (eight dark, two light) at any device pixel ratio, where the desktop glyph spans 7 by 9
    // CSS px; the capture it follows is in docs/forms.md.
    [Fact]
    public void ATouchOnlyHostDrawsAHandleOfAboutTenDevicePixelsAtAnyRatio()
    {
        const double dpr = 2.625;
        int coarse = HandlePixels(PointerCapability.Coarse, dpr, out int farCoarse);
        int fine = HandlePixels(PointerCapability.Fine, dpr, out _);
        Assert.True(coarse is >= 8 and <= 10, coarse + " pixels differ");
        Assert.Equal(0, farCoarse);
        Assert.True(fine > 2 * coarse, "the desktop glyph is larger: " + fine + " against " + coarse);
    }

    // Pixels that differ between a textarea with its handle and one with resize: none, and how many lie more than 9 device px from the corner.
    private static int HandlePixels(PointerCapability any, double dpr, out int far)
    {
        RgbaImage[] imgs = new RgbaImage[2];
        Layout.Rect r = default;
        for (int k = 0; k < 2; k++)
        {
            string html = "<style>body{margin:8px}</style><textarea id=t style='width:160px;height:80px" + (k == 0 ? "" : ";resize:none") + "'>hello</textarea>";
            var media = new MediaFeatures { PrimaryPointer = any, AnyPointer = any };
            InteractivePage p = InteractivePage.Create(Ix.Head + html + "</body></html>", new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 300, ViewportHeight = 200, DevicePixelRatio = dpr, Media = media });
            var list = new RetainedDisplayList();
            p.Repaint(new Painter(), list, new PaintOptions(300, 200) { Fonts = FontProviders.CreateDefault(), DevicePixelRatio = dpr });
            imgs[k] = DisplayListRasterizer.Render(list.Current, (int)(300 * dpr), (int)(200 * dpr), new RasterOptions { DevicePixelRatio = (float)dpr });
            r = p.Layout.GetBoundingClientRect(Ix.Id(p, "t"));
        }

        if (Environment.GetEnvironmentVariable("ONERENDER_DUMP") is { Length: > 0 } dump)
        {
            File.WriteAllBytes(Path.Combine(dump, "grip-" + any + ".png"), imgs[0].ToPng());
        }

        int cx = (int)Math.Round((r.X + r.Width) * dpr), cy = (int)Math.Round((r.Y + r.Height) * dpr);
        int differing = 0;
        far = 0;
        for (int y = 0; y < imgs[0].Height; y++)
        {
            for (int x = 0; x < imgs[0].Width; x++)
            {
                int o = ((y * imgs[0].Width) + x) * 4;
                if (!imgs[0].Pixels.AsSpan(o, 4).SequenceEqual(imgs[1].Pixels.AsSpan(o, 4)))
                {
                    differing++;
                    if (cx - x > 9 || cy - y > 9)
                    {
                        far++;
                    }
                }
            }
        }

        return differing;
    }
}
