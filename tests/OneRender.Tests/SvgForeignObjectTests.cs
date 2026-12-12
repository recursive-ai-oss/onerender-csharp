using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using OneRender.Accessibility;
using OneRender.Image;
using OneRender.Interaction;
using OneRender.Layout;
using OneRender.Painting;
using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Accessibility.Rendered;
using Xunit;

namespace OneRender.Tests;

/// <summary>
/// SVG 2 §13.5: the HTML inside an inline svg's foreignObject is laid out under the viewBox and the transforms above it, painted, hit tested
/// and interactive. Expected boxes, hit targets and pixels come from Chrome.
/// </summary>
public class SvgForeignObjectTests
{
    private const string LayoutPage = """
        <!doctype html>
        <meta charset="utf-8">
        <body style="margin:0;background:#fff">
        <svg id="s" width="240" height="140" viewBox="0 0 120 70" style="display:block">
         <foreignObject x="5" y="5" width="60" height="40" transform="translate(10 5)">
          <div style="width:100px;height:20px"></div>
          <p style="margin:0;font:12px Liberation Sans">Hello</p>
         </foreignObject>
         <foreignObject x="75" y="10" width="40" height="40" style="opacity:.7">
          <div style="height:100%"></div>
         </foreignObject>
        </svg>
        """;

    private const string HitPage = """
        <!doctype html>
        <meta charset="utf-8">
        <body style="margin:0;background:#fff">
        <svg id="s" width="240" height="140" viewBox="0 0 120 70" style="display:block;background:#eee">
         <g transform="translate(10 5)">
          <foreignObject x="5" y="5" width="60" height="40" style="background:#cde">
           <div style="width:100px;height:20px;background:#e44"></div>
           <p style="margin:0;font:12px Liberation Sans;color:#123">Hello</p>
          </foreignObject>
         </g>
         <foreignObject x="75" y="10" width="40" height="40">
          <div style="height:100%;background:#2a2"></div>
         </foreignObject>
         <foreignObject x="5" y="50" width="30" height="15" style="opacity:.5"><div style="height:100%;background:#a2a"></div></foreignObject>
         <rect x="60" y="50" width="30" height="15" fill="#06c" fill-opacity=".6"/>
        </svg>
        """;

    private static InteractivePage Create(string html, int w = 1280, int h = 720) =>
        InteractivePage.Create(html, new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = w, ViewportHeight = h, Scrollbars = ScrollbarMode.Hidden });

    private static string PathOf(Node n)
    {
        var parts = new List<int>();
        for (Node a = n; !a.IsNull && a.IsElement; a = a.Parent)
        {
            int i = 0;
            for (Node s = a.PreviousElementSibling; !s.IsNull; s = s.PreviousElementSibling)
            {
                i++;
            }

            parts.Add(i);
        }

        parts.Reverse();
        return string.Join('/', parts);
    }

    [Fact]
    public void ForeignObjectBoxesFollowTheViewBoxAndTheTransformsAboveThem()
    {
        InteractivePage ip = Create(LayoutPage);
        var boxes = ip.Page.ElementBoxes().ToDictionary(b => b.Path);
        void Expect(string path, double x, double y, double w, double h)
        {
            ElementBox b = boxes[path];
            Assert.True(Math.Abs(b.X - x) < 0.5 && Math.Abs(b.Y - y) < 0.5 && Math.Abs(b.Width - w) < 0.5 && Math.Abs(b.Height - h) < 0.5, $"{path} {b.X},{b.Y} {b.Width}x{b.Height}, want {x},{y} {w}x{h}");
        }

        Expect("0/1/0", 0, 0, 240, 140);
        Expect("0/1/0/0", 30, 20, 120, 80);
        Expect("0/1/0/0/0", 30, 20, 200, 40);
        Expect("0/1/0/0/1", 30, 60, 120, 28);
        Expect("0/1/0/1", 150, 20, 80, 80);
        Expect("0/1/0/1/0", 150, 20, 80, 80);
    }

    [Fact]
    public void PointsOverForeignObjectContentHitItsElements()
    {
        InteractivePage ip = Create(HitPage);
        string At(double x, double y) => PathOf(ip.ElementFromPoint(x, y));
        Assert.Equal("0/1/0", At(20, 12)); // the svg's own background, outside the first object
        Assert.Equal("0/1/0/0/0/0", At(40, 35)); // the red div
        Assert.Equal("0/1/0/1/0", At(200, 40)); // the green div of the second object
        Assert.Equal("0/1/0", At(155, 15)); // above it: the svg's own background
        Assert.Equal("0/1/0/3", At(150, 115));
        Assert.Equal("0/1/0/2/0", At(30, 110));
    }

    private static int Differing(RgbaImage ours, string chromeFile)
    {
        OneImage.Image chrome = OneImage.Image.Load(Path.Combine(AppContext.BaseDirectory, "testdata", "raster", chromeFile));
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

    internal static RgbaImage Render(string html, int w, int h)
    {
        HtmlPage page = HtmlPage.Create(html, new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = w, ViewportHeight = h, Scrollbars = ScrollbarMode.Hidden });
        var list = new DisplayList();
        page.Paint(list, null);
        return DisplayListRasterizer.Render(list, w, h, new RasterOptions { Background = PaintColor.White });
    }

    [Fact]
    public void ForeignObjectContentIsPaintedLikeChrome()
    {
        string html = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "testdata", "raster", "kit-svg-foreign-object.html"));
        RgbaImage img = Render(html, 240, 140);
        int n = Differing(img, "kit-svg-foreign-object.png");
        Assert.True(n < 80, $"{n} pixels differ from Chrome");
    }

    [Fact]
    public void AButtonAndAnInputInsideAForeignObjectTakeClicksFocusAndTyping()
    {
        InteractivePage ip = Create("<!doctype html><body style='margin:0'><svg id=s width=300 height=200 viewBox='0 0 150 100' style='display:block'>" +
            "<g transform='translate(10 10)'><foreignObject id=fo x='5' y='5' width='120' height='70'>" +
            "<button id=b style='width:50px;height:20px'>Go</button><input id=t style='width:80px;height:18px;display:block'></foreignObject></g></svg>");
        var log = new List<string>();
        Ix.Record(ip, log, EventTarget.Of(Ix.Id(ip, "b")), "b", false, "click");
        Rect b = ip.Layout.GetBoundingClientRect(Ix.Id(ip, "b"));
        // Scale 2, then translate(10,10) and (5,5): the button's own 50x20 becomes 100x40 at (30,30).
        Assert.True(Math.Abs(b.X - 30) < 0.5 && Math.Abs(b.Y - 30) < 0.5 && Math.Abs(b.Width - 100) < 0.5 && Math.Abs(b.Height - 40) < 0.5, $"button at {b.X},{b.Y} {b.Width}x{b.Height}");
        Assert.Equal("b", Ix.At(ip, b.X + (b.Width / 2), b.Y + (b.Height / 2)));
        ip.HandlePointer(Ix.Down(b.X + 10, b.Y + 10, 1));
        ip.HandlePointer(Ix.Up(b.X + 10, b.Y + 10, 2));
        Assert.Equal(["click@b*"], log);

        Rect t = ip.Layout.GetBoundingClientRect(Ix.Id(ip, "t"));
        // The same page in Chrome 156 reports the input at 30,70 176x48, the object at 30,30 240x140, and hits the button at (80,50) and the input at (80,76).
        Assert.True(Math.Abs(t.X - 30) < 0.5 && Math.Abs(t.Y - 70) < 0.5 && Math.Abs(t.Width - 176) < 0.5 && Math.Abs(t.Height - 48) < 0.5, $"input at {t.X},{t.Y} {t.Width}x{t.Height}");
        Rect fo = ip.Layout.GetBoundingClientRect(Ix.Id(ip, "fo"));
        Assert.True(Math.Abs(fo.X - 30) < 0.5 && Math.Abs(fo.Y - 30) < 0.5 && Math.Abs(fo.Width - 240) < 0.5 && Math.Abs(fo.Height - 140) < 0.5, $"object at {fo.X},{fo.Y} {fo.Width}x{fo.Height}");
        Assert.Equal("b", Ix.At(ip, 80, 50));
        Assert.Equal("t", Ix.At(ip, 80, 76));
        ip.HandlePointer(Ix.Down(t.X + 10, t.Y + 10, 10));
        ip.HandlePointer(Ix.Up(t.X + 10, t.Y + 10, 11));
        Assert.Equal("t", Ix.IdOf(ip.FocusedElement));
        foreach (string k in new[] { "h", "i" })
        {
            ip.HandleKey(Ix.Key(k));
            ip.HandleKey(Ix.Key(k, false));
        }

        Assert.Equal("hi", ip.GetValue(Ix.Id(ip, "t")));
    }

    [Fact]
    public void EditsInsideAForeignObjectLayOutAgainUnderTheSameTransform()
    {
        InteractivePage ip = Create("<!doctype html><body style='margin:0'><svg width=200 height=100 viewBox='0 0 100 50' style='display:block'>" +
            "<foreignObject x=10 y=5 width=60 height=30><div id=d style='width:40px;height:10px;background:#c00'></div></foreignObject></svg>", 300, 200);
        Node d = Ix.Id(ip, "d");
        Rect r = ip.Layout.GetBoundingClientRect(d);
        Assert.True(Math.Abs(r.X - 20) < 0.5 && Math.Abs(r.Y - 10) < 0.5 && Math.Abs(r.Width - 80) < 0.5 && Math.Abs(r.Height - 20) < 0.5, $"{r.X},{r.Y} {r.Width}x{r.Height}");
        ip.SetAttribute(d, "style", "width:40px;height:30px;background:#c00");
        r = ip.Layout.GetBoundingClientRect(d);
        Assert.True(Math.Abs(r.X - 20) < 0.5 && Math.Abs(r.Y - 10) < 0.5 && Math.Abs(r.Width - 80) < 0.5 && Math.Abs(r.Height - 60) < 0.5, $"after the edit: {r.X},{r.Y} {r.Width}x{r.Height}");
        Assert.Equal("d", Ix.At(ip, 40, 40));
    }

    [Fact]
    public void ForeignObjectsAreClippedToTheirViewportAndScrollWithTheirContainer()
    {
        InteractivePage ip = Create("<!doctype html><body style='margin:0'><div id=sc style='width:150px;height:60px;overflow:auto'>" +
            "<div style='height:40px'></div><svg width=100 height=100 style='display:block'>" +
            "<foreignObject x=10 y=10 width=30 height=30><div id=d style='width:100px;height:100px;background:#c00'></div></foreignObject></svg></div></body>", 300, 200);
        Node d = Ix.Id(ip, "d");
        Rect r = ip.Layout.GetBoundingClientRect(d);
        Assert.True(Math.Abs(r.X - 10) < 0.5 && Math.Abs(r.Y - 50) < 0.5, $"{r.X},{r.Y}");
        Assert.Equal("d", Ix.At(ip, 20, 55));
        Assert.NotEqual("d", Ix.At(ip, 60, 55)); // outside the 30x30 viewport the content is cut off
        ip.HandleWheel(new WheelInput { X = 20, Y = 20, DeltaY = 20, Time = 1 });
        Rect moved = ip.Layout.GetBoundingClientRect(d);
        Assert.True(moved.Y < r.Y, $"the object did not scroll: {moved.Y}");
    }

    private static (byte R, byte G, byte B) Pixel(RgbaImage img, int w, int x, int y) => (img.Pixels[((y * w) + x) * 4], img.Pixels[(((y * w) + x) * 4) + 1], img.Pixels[(((y * w) + x) * 4) + 2]);

    [Fact]
    public void AnObjectIsPaintedInTheDocumentOrderOfTheShapesAroundIt()
    {
        // Shapes before an object are covered by it and shapes after it cover it (SVG 2 §13.5), as in Chrome.
        string page = "<!doctype html><body style='margin:0'><svg width=100 height=60 style='display:block'>" +
            "<rect x=0 y=0 width=40 height=20 fill='#00f'/>" +
            "<foreignObject x=0 y=0 width=60 height=60><div style='width:60px;height:60px;background:#0a0'></div></foreignObject>" +
            "<rect x=30 y=30 width=40 height=20 fill='#f00'/></svg></body>";
        RgbaImage img = Render(page, 100, 60);
        Assert.Equal(((byte)0, (byte)0xaa, (byte)0), Pixel(img, 100, 10, 10)); // the object over the earlier rect
        Assert.Equal(((byte)0xff, (byte)0, (byte)0), Pixel(img, 100, 50, 40)); // the later rect over the object
        Assert.Equal(((byte)0, (byte)0xaa, (byte)0), Pixel(img, 100, 10, 40)); // the object alone
    }

    private const string TextPage = "<!doctype html><body style='margin:0'><svg width=400 height=200 viewBox='0 0 200 100' style='display:block'>" +
        "<g transform='translate(10 10)'><foreignObject x=5 y=5 width=150 height=60>" +
        "<p id=p style='margin:0;font:16px Liberation Sans'>Hello world</p>" +
        "<div id=e contenteditable style='font:16px Liberation Sans;height:20px'>abcdef</div></foreignObject></g></svg></body>";

    [Fact]
    public void TextInsideAForeignObjectIsFoundAndSelectedThroughTheTransform()
    {
        InteractivePage ip = Create(TextPage, 400, 200);
        Rect p = ip.Layout.GetBoundingClientRect(Ix.Id(ip, "p"));
        double y = p.Y + (p.Height / 2);
        Assert.True(ip.CaretPositionFromPoint(p.X + 1, y, out Node start, out int so), "no caret at the start of the text");
        Assert.True(ip.CaretPositionFromPoint(p.X + 36, y, out Node mid, out int mo), "no caret inside the text");
        Assert.Equal("Hello world", start.Data);
        Assert.Equal(0, so);
        // The text is drawn at 2x: 36 px in is between "e" and "l" of a 32 px face (about 3 characters at 1x).
        Assert.Equal(2, mo);
        Assert.True(ip.SetBaseAndExtent(start, so, mid, mo));
        Assert.Equal("Hello world"[..mo], ip.GetDocumentSelectionText());
    }

    [Fact]
    public void DraggingInAnEditableBoxInsideAForeignObjectSelectsItsText()
    {
        InteractivePage ip = Create(TextPage, 400, 200);
        Rect e = ip.Layout.GetBoundingClientRect(Ix.Id(ip, "e"));
        double y = e.Y + (e.Height / 2);
        ip.HandlePointer(Ix.Down(e.X + 1, y, 1));
        ip.HandlePointer(Ix.Move(e.X + 60, y, 2, MouseButtons.Primary));
        ip.HandlePointer(Ix.Up(e.X + 60, y, 3));
        string sel = ip.GetDocumentSelectionText();
        Assert.True(sel.Length >= 2 && "abcdef".StartsWith(sel, StringComparison.Ordinal), $"selected '{sel}'");
    }

    [Fact]
    public void FactsReportForeignObjectContentWhereTheDrawingShowsIt()
    {
        RenderedPage r = AccessibilityFacts.Render(LayoutPage.Replace("<div style=\"width:100px", "<div id=\"d\" style=\"width:100px", StringComparison.Ordinal).Replace("<p style", "<p id=p style", StringComparison.Ordinal), new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 1280, ViewportHeight = 720, Scrollbars = ScrollbarMode.Hidden });
        Node div = r.Document.GetElementById("d");
        Node p = r.Document.GetElementById("p");
        void Expect(Node n, double x, double y, double w, double h)
        {
            LayoutRect b = r.Facts[n].Layout.BorderBox;
            Assert.True(Math.Abs(b.X - x) < 0.5 && Math.Abs(b.Y - y) < 0.5 && Math.Abs(b.Width - w) < 0.5 && Math.Abs(b.Height - h) < 0.5, $"{n.LocalName} {b.X},{b.Y} {b.Width}x{b.Height}, want {x},{y} {w}x{h}");
        }

        Expect(div, 30, 20, 200, 40);
        Expect(p, 30, 60, 120, 28);
        // The text is laid out at the 2x scale too.
        LayoutRect text = r.Facts[p.FirstChild].Layout.BorderBox;
        Assert.True(text.X >= 29.5 && text.Y >= 59.5 && text.Height > 20, $"text {text.X},{text.Y} {text.Width}x{text.Height}");
    }

    [Fact]
    public void AShapeDrawnAfterAForeignObjectTakesThePointerOverIt()
    {
        InteractivePage ip = Create("<!doctype html><body style='margin:0'><svg width=100 height=60 style='display:block'>" +
            "<rect id=before x=0 y=0 width=40 height=20 fill='#00f'/>" +
            "<foreignObject x=0 y=0 width=60 height=60><div id=d style='width:60px;height:60px'></div></foreignObject>" +
            "<g><rect id=after x=30 y=30 width=40 height=20 fill='#f00'/></g></svg></body>", 300, 200);
        Assert.Equal("d", Ix.At(ip, 10, 10)); // the object covers the rect drawn before it
        Assert.Equal("after", Ix.At(ip, 50, 40)); // the later rect covers the object
        Assert.Equal("d", Ix.At(ip, 10, 40));
        Assert.Equal("d", Ix.At(ip, 50, 10)); // no shape under the point: the object's content
    }
}
