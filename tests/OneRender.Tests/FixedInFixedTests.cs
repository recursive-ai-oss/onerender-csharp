using OneRender.Layout;
using RecursiveAI.OneHtml;
using OneRender.Image;
using OneRender.Interaction;
using OneRender.Painting;
using OneRender.Tree;
using Xunit;

namespace OneRender.Tests;

/// <summary>
/// A fixed box inside a fixed box stays where the viewport puts it when the page scrolls: the scroll is undone once, whether the list is
/// painted anew or patched, and painting, hit testing and layout answers agree.
/// </summary>
public class FixedInFixedTests
{
    private const int W = 400, H = 300;

    private static HtmlPageOptions Options(IFrameHost? host = null) =>
        new(FontProviders.CreateDefault()) { ViewportWidth = W, ViewportHeight = H, Scrollbars = ScrollbarMode.Hidden, FrameHost = host };

    private static byte[] Pixels(DisplayList list) => DisplayListRasterizer.Render(list, W, H, new RasterOptions { Background = PaintColor.White }).Pixels;

    private static (byte R, byte G, byte B) At(byte[] pixels, int x, int y)
    {
        int i = ((y * W) + x) * 4;
        return (pixels[i], pixels[i + 1], pixels[i + 2]);
    }

    private static DisplayList Fresh(InteractivePage p)
    {
        var list = new DisplayList();
        new Painter().Paint(p.Page.Fragments, list, new PaintOptions(W, H) { Scroll = p.Page.Scroll });
        return list;
    }

    // Scrolls a painted page by 300 px: the patched list, a fresh paint and a redrawn region must all show what was there before.
    private static byte[] ScrollAndCompare(InteractivePage p)
    {
        var painter = new Painter();
        var retained = new RetainedDisplayList();
        p.Repaint(painter, retained, new PaintOptions(W, H) { Scroll = p.Page.Scroll });
        byte[] before = Pixels(retained.Current);
        p.ScrollViewportTo(0, 300);
        painter.PatchScroll(retained);
        byte[] patched = Pixels(retained.Current);
        Assert.Equal(before, patched);
        p.Repaint(painter, retained, new PaintOptions(W, H) { Scroll = p.Page.Scroll });
        Assert.Equal(before, Pixels(retained.Current));
        Assert.Equal(before, Pixels(Fresh(p)));
        var region = DisplayListRasterizer.Render(retained.Current, W, H, new RasterOptions { Background = PaintColor.White });
        DisplayListRasterizer.RenderRegion(retained.Current, region, new RectI(0, 0, W, 150), new RasterOptions { Background = PaintColor.White });
        Assert.Equal(before, region.Pixels);
        return before;
    }

    private static string Level(int bits, int level) =>
        ((bits >> (2 * level)) & 1) != 0 ? (((bits >> (2 * level)) & 2) != 0 ? "z-index:2;overflow:auto" : "z-index:2") : (((bits >> (2 * level)) & 2) != 0 ? "overflow:auto" : "");

    [Fact]
    public void ThreeLevelsStayPutWithAndWithoutZIndexAndOverflow()
    {
        for (int bits = 0; bits < 64; bits++)
        {
            InteractivePage p = InteractivePage.Create(
                "<!DOCTYPE html><style>body{margin:0;height:3000px}div{position:fixed;top:56px;left:0}" +
                "#o{width:100%;height:100px;background:#333}#n{width:100%;height:32px;background:#555}#m{width:40px;height:32px;background:red}</style>" +
                $"<div id=o style='{Level(bits, 0)}'><div id=n style='{Level(bits, 1)}'><div id=m style='{Level(bits, 2)}'></div></div></div>",
                Options());
            byte[] pixels = ScrollAndCompare(p);
            Assert.Equal(((byte)255, (byte)0, (byte)0), At(pixels, 10, 70));
            Assert.Equal("m", p.ElementFromPoint(10, 70).GetAttribute("id"));
        }
    }

    [Fact]
    public void UnderATransformedBoxTheFixedBoxBelongsToIt()
    {
        InteractivePage p = InteractivePage.Create(
            "<!DOCTYPE html><style>body{margin:0;height:3000px}div{position:fixed;top:56px;left:0;width:40px;height:32px}" +
            "#o{width:100%;height:200px;transform:translateX(0)}#m{background:red}</style><div id=o><div id=n><div id=m></div></div></div>",
            Options());
        byte[] pixels = ScrollAndCompare(p);
        // #n is 56px down in #o, and #m 56px down in #o as well: #n is not transformed, so #o is the containing block of both.
        Assert.Equal(((byte)255, (byte)0, (byte)0), At(pixels, 10, 120));
        Assert.Equal("m", p.ElementFromPoint(10, 120).GetAttribute("id"));
    }

    [Fact]
    public void AStickyBoxAndAFixedBackgroundInsideAFixedBoxStayPut()
    {
        InteractivePage p = InteractivePage.Create(
            "<!DOCTYPE html><style>body{margin:0;height:3000px}#o{position:fixed;top:20px;left:0;width:200px;height:100px}" +
            "#s{position:sticky;top:0;height:20px;background:red}#b{height:40px;background:linear-gradient(lime,blue) fixed}" +
            "#n{position:fixed;top:150px;left:0;width:200px;height:60px}#t{position:sticky;top:0;height:20px;background:red}" +
            "#c{height:30px;background:linear-gradient(blue,lime) fixed}</style>" +
            "<div id=o><div style='height:10px'></div><div id=s></div><div id=b></div><div id=n><div id=t></div><div id=c></div></div></div>",
            Options());
        byte[] pixels = ScrollAndCompare(p);
        Assert.Equal(((byte)255, (byte)0, (byte)0), At(pixels, 10, 40));
        Assert.Equal(((byte)255, (byte)0, (byte)0), At(pixels, 10, 160));
        Assert.Equal("s", p.ElementFromPoint(10, 40).GetAttribute("id"));
        Assert.Equal("t", p.ElementFromPoint(10, 160).GetAttribute("id"));
    }

    [Fact]
    public void AnAnchoredFixedBoxInsideAFixedBoxFollowsItsAnchor()
    {
        InteractivePage p = InteractivePage.Create(
            "<!DOCTYPE html><style>body{margin:0;height:3000px}#a{position:absolute;top:400px;left:0;width:40px;height:20px;anchor-name:--a}" +
            "#o{position:fixed;top:0;right:0;width:100px;height:40px;z-index:1}" +
            "#m{position:fixed;position-anchor:--a;top:anchor(bottom);left:anchor(left);width:40px;height:20px;background:red}</style>" +
            "<div id=a></div><div id=o><div id=m></div></div>",
            Options());
        var painter = new Painter();
        var retained = new RetainedDisplayList();
        p.Repaint(painter, retained, new PaintOptions(W, H) { Scroll = p.Page.Scroll });
        p.ScrollViewportTo(0, 300);
        painter.PatchScroll(retained);
        byte[] pixels = Pixels(retained.Current);
        Assert.Equal(pixels, Pixels(Fresh(p)));
        // The anchor ends at 420 in the document, 120 in the viewport.
        Assert.Equal(((byte)255, (byte)0, (byte)0), At(pixels, 10, 130));
        Assert.Equal("m", p.ElementFromPoint(10, 130).GetAttribute("id"));
    }

    [Fact]
    public void InAHostedFrameTheFramesOwnScrollIsUndoneOnce()
    {
        var host = new Host
        {
            Frame = InteractivePage.Create(
                "<!DOCTYPE html><style>body{margin:0;height:900px}div{position:fixed;top:10px;left:0;width:40px;height:20px}#m{background:red}</style>" +
                "<div style='overflow:auto'><div id=m></div></div>",
                Options()),
        };
        InteractivePage p = InteractivePage.Create("<!DOCTYPE html><style>body{margin:0}iframe{display:block;border:0;width:200px;height:100px}</style><iframe></iframe>", Options(host));
        var painter = new Painter();
        var retained = new RetainedDisplayList();
        p.Repaint(painter, retained, new PaintOptions(W, H) { Scroll = p.Page.Scroll });
        byte[] before = Pixels(retained.Current);
        Assert.Equal(((byte)255, (byte)0, (byte)0), At(before, 10, 20));
        host.Frame.ScrollViewportTo(0, 300);
        p.Repaint(painter, retained, new PaintOptions(W, H) { Scroll = p.Page.Scroll });
        Assert.Equal(before, Pixels(retained.Current));
    }

    private sealed class Host : IFrameHost
    {
        public InteractivePage? Frame;

        public bool TryGetFrame(Node element, double width, double height, out InteractivePage page)
        {
            page = Frame!;
            page.Resize(width, height);
            return true;
        }
    }
}
