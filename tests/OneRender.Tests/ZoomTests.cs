using System.Threading.Tasks;
using System.Threading;
using OneImage;
using OneRender.Image;
using OneRender.Interaction;
using OneRender.Layout;
using RecursiveAI.OneHtml;
using Xunit;

namespace OneRender.Tests;

/// <summary>
/// The <c>zoom</c> property (CSS Viewport 1 §4): the used value of every length is multiplied by the effective zoom, layout, paint and hit
/// testing see the scaled values, <c>getComputedStyle</c> and the offset, client and scroll sizes report unscaled ones, and
/// <c>getBoundingClientRect</c> reports scaled ones (§4.1).
/// </summary>
public class ZoomTests
{
    private const string Head = "<!DOCTYPE html><html><head><style>html,body{margin:0}body{font:10px/1 Liberation Mono}</style></head><body>";

    private static InteractivePage Open(string body, string css = "", int w = 600, int h = 400) =>
        InteractivePage.Create(Head.Replace("</style>", css + "</style>", StringComparison.Ordinal) + body + "</body></html>",
            new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = w, ViewportHeight = h, Scrollbars = ScrollbarMode.Hidden });

    private static Node Id(InteractivePage p, string id) => p.Page.Document.GetElementById(id);

    private static Rect Box(InteractivePage p, string id) => p.Layout.GetBoundingClientRect(Id(p, id));

    // ------------------------------------------------------------------ effective zoom

    [Fact]
    public void NestedZoomsMultiply()
    {
        // CSS Viewport 1 §4: "Nested values of zoom multiply".
        InteractivePage p = Open("<div style='zoom:2'><div style='zoom:2'><div id=a style='width:10px;height:5px'></div></div></div>");
        Rect r = Box(p, "a");
        Assert.Equal(40, r.Width);
        Assert.Equal(20, r.Height);
    }

    [Fact]
    public void ZoomDoesNotInheritButItsEffectDoes()
    {
        InteractivePage p = Open("<div style='zoom:3'><div id=a style='width:10px'></div></div>");
        Assert.Equal(30, Box(p, "a").Width);
        Assert.Equal("1", p.GetResolvedValue(Id(p, "a"), "zoom"));
        Assert.Equal("10px", p.GetResolvedValue(Id(p, "a"), "width"));
    }

    [Theory]
    [InlineData("normal", 10)]
    [InlineData("0", 10)]
    [InlineData("0%", 10)]
    [InlineData("150%", 15)]
    [InlineData("1.5", 15)]
    [InlineData("calc(1 - 0.5)", 5)]
    public void ZoomValues(string value, double expected)
    {
        InteractivePage p = Open("<div id=a style='zoom:" + value + ";width:10px'></div>");
        Assert.Equal(expected, Box(p, "a").Width);
    }

    [Theory]
    [InlineData("-1")]
    [InlineData("reset")]
    [InlineData("auto")]
    public void InvalidZoomIsDropped(string value)
    {
        InteractivePage p = Open("<div id=a style='zoom:" + value + ";width:10px'></div>");
        Assert.Equal(10, Box(p, "a").Width);
    }

    [Fact]
    public void EveryLengthIsScaled()
    {
        // Margins, paddings, borders, min and max sizes, insets and gaps all scale by the zoom.
        InteractivePage p = Open(
            "<div style='zoom:2;position:relative;width:200px'>" +
            "<div id=a style='margin:3px;padding:2px;border:1px solid;width:10px;height:6px;box-sizing:content-box'></div>" +
            "<div id=b style='min-width:20px;max-width:30px;height:1px'></div>" +
            "<div id=c style='position:absolute;left:4px;top:5px;width:1px;height:1px'></div>" +
            "<div id=d style='display:flex;column-gap:7px'><i id=e1 style='width:1px;height:1px'></i><i id=e2 style='width:1px;height:1px'></i></div></div>");
        Rect a = Box(p, "a");
        Assert.Equal((10 + 4 + 2) * 2, a.Width);
        Assert.Equal((6 + 4 + 2) * 2, a.Height);
        Assert.Equal(6, a.X);
        Assert.Equal(60, Box(p, "b").Width);
        Rect c = Box(p, "c");
        Assert.Equal(8, c.X);
        Assert.Equal(16, c.Y); // the container sits 6 px down: the first child's margin collapses through it
        Assert.Equal(14, Box(p, "e2").X - Box(p, "e1").Right);
    }

    [Fact]
    public void FontSizeAndEmUnitsScaleOnce()
    {
        // 1em is the unzoomed font size, and the used length is then scaled once: 2em of 10px at zoom 2 is 40px, not 80px.
        InteractivePage p = Open("<div id=a style='zoom:2;font-size:10px;width:2em;height:1em'></div>");
        Rect r = Box(p, "a");
        Assert.Equal(40, r.Width);
        Assert.Equal(20, r.Height);
    }

    [Fact]
    public void RelativeUnitsOfAParentUseTheParentFontAndTheOwnZoom()
    {
        // A zoomed child's em refers to the parent's unzoomed font size (10px here) and takes the child's own zoom.
        InteractivePage p = Open("<div style='font-size:10px'><div id=a style='zoom:2;width:3em'></div></div>");
        Assert.Equal(60, Box(p, "a").Width);
    }

    [Fact]
    public void RootEmAndViewportUnitsAreZoomed()
    {
        InteractivePage p = Open("<div id=a style='zoom:2;width:10rem;height:10vh'></div>", "html{font-size:5px}", w: 600, h: 400);
        Rect r = Box(p, "a");
        Assert.Equal(100, r.Width);
        Assert.Equal(80, r.Height);
    }

    [Fact]
    public void InheritedFontSizeIsRescaledByTheOwnZoom()
    {
        // The child inherits the parent's computed 10px, which its own zoom of 2 turns into 20px of text: three 10px-wide glyphs of the
        // monospace face take 3 * 10 * 2... the box shrink-wraps the text.
        InteractivePage p = Open("<div style='font-size:10px'><span id=a style='display:inline-block;zoom:2'>abc</span><span id=b style='display:inline-block'>abc</span></div>");
        Assert.Equal(Box(p, "b").Width * 2, Box(p, "a").Width, 3);
    }

    [Fact]
    public void ExplicitlyInheritedLengthKeepsItsUnscaledValue()
    {
        // The parent's computed width is 50px; the child asks for it and its own zoom of 2 makes it 100px (CSS Viewport 1 §4).
        InteractivePage p = Open("<div style='width:50px'><div id=a style='zoom:2;width:inherit;height:1px'></div></div>");
        Assert.Equal(100, Box(p, "a").Width);
    }

    [Fact]
    public void PercentagesAreNotScaledButCalculationsScaleTheirLengths()
    {
        InteractivePage p = Open("<div style='width:200px'><div id=a style='zoom:2;width:50%;height:1px'></div><div id=b style='zoom:2;width:calc(50% + 10px);height:1px'></div></div>");
        Assert.Equal(100, Box(p, "a").Width);
        Assert.Equal(120, Box(p, "b").Width);
    }

    [Fact]
    public void BorderKeywordsAndWidthsScale()
    {
        InteractivePage p = Open("<div id=a style='zoom:2;border:medium solid;width:10px;height:10px;box-sizing:content-box'></div>");
        Assert.Equal(20 + 12, Box(p, "a").Width);
        Assert.Equal("3px", p.GetResolvedValue(Id(p, "a"), "border-top-width"));
    }

    [Fact]
    public void AZoomChangeRestylesDescendantsAsAFullRecomputeDoes()
    {
        // Hovering the wrapper raises its zoom: the in-place restyle must give the tree a fresh build gives.
        const string css = "#z{width:100px}#z:hover{zoom:3}#a{width:10px;font-size:12px;margin:2px;border:1px solid}";
        const string body = "<div id=z><div id=a>text</div></div>";
        InteractivePage fast = Open(body, css);
        InteractivePage slow = Open(body, css);
        slow.DisableInPlaceRestyle = true;
        Assert.Equal(12, Box(fast, "a").Width);
        fast.HandlePointer(Ix.Move(5, 5, 10));
        slow.HandlePointer(Ix.Move(5, 5, 10));
        Assert.Equal(36, Box(fast, "a").Width);
        Assert.Equal(slow.Page.Fragments.Dump(), fast.Page.Fragments.Dump());
        fast.HandlePointer(Ix.Move(500, 300, 20));
        slow.HandlePointer(Ix.Move(500, 300, 20));
        Assert.Equal(12, Box(fast, "a").Width);
        Assert.Equal(slow.Page.Fragments.Dump(), fast.Page.Fragments.Dump());
    }

    // ------------------------------------------------------------------ script views

    [Fact]
    public void ComputedStyleAndOffsetSizesAreUnscaledAndRectsAreScaled()
    {
        // CSS Viewport 1 §4.1: getComputedStyle and offset/client sizes are unscaled; getBoundingClientRect is scaled.
        InteractivePage p = Open("<div id=a style='zoom:4;width:64px;height:32px;padding:1px;border:2px solid'></div>");
        Node a = Id(p, "a");
        Assert.Equal("64px", p.GetResolvedValue(a, "width"));
        Assert.Equal("32px", p.GetResolvedValue(a, "height"));
        Assert.Equal("1px", p.GetResolvedValue(a, "padding-left"));
        Assert.Equal("4", p.GetResolvedValue(a, "zoom"));
        Assert.Equal((64 + 2 + 4) * 4, Box(p, "a").Width);
        Assert.Equal(70, p.Layout.OffsetWidth(a));
        Assert.Equal(38, p.Layout.OffsetHeight(a));
        Assert.Equal(66, p.Layout.ClientWidth(a));
        Assert.Equal(2, p.Layout.ClientLeft(a));
    }

    [Fact]
    public void OffsetPositionIsUnscaledByTheElementsZoom()
    {
        InteractivePage p = Open("<div id=o style='position:relative;margin:10px'><div id=a style='zoom:2;margin:1px;width:10px;height:10px'></div></div>");
        Assert.Equal(1, p.Layout.OffsetLeft(Id(p, "a")));
        Assert.Equal(2, Box(p, "a").X - Box(p, "o").X);
    }

    [Fact]
    public void ScrollSizesAndOffsetsAreUnscaled()
    {
        InteractivePage p = Open("<div id=s style='zoom:2;width:100px;height:50px;overflow:scroll'><div style='width:250px;height:250px'></div></div>");
        Node s = Id(p, "s");
        Assert.Equal(250, p.Layout.ScrollWidth(s));
        Assert.Equal(250, p.Layout.ScrollHeight(s));
        p.ScrollTo(s, new ScrollToOptions { Left = 10, Top = 30 });
        Assert.Equal(10, p.Layout.ScrollLeft(s));
        Assert.Equal(30, p.Layout.ScrollTop(s));
    }

    // ------------------------------------------------------------------ paint and hit testing

    [Fact]
    public void PaintFollowsTheZoom()
    {
        RgbaImage img = HtmlRender.ToImage("<!DOCTYPE html><html><body style='margin:0'><div style='zoom:2;width:10px;height:10px;background:#f00'></div>", new HtmlRenderOptions { Width = 64, Height = 64 });
        // The box covers 0..20 on both axes: (15, 15) is red, (25, 25) is white.
        int inside = ((15 * img.Width) + 15) * 4, outside = ((25 * img.Width) + 25) * 4;
        Assert.Equal(255, img.Pixels[inside]);
        Assert.Equal(0, img.Pixels[inside + 1]);
        Assert.Equal(255, img.Pixels[outside + 1]);
    }

    [Fact]
    public void HitTestingUsesScaledGeometry()
    {
        InteractivePage p = Open("<div id=a style='zoom:3;width:10px;height:10px'></div><div id=b style='width:10px;height:10px'></div>");
        Assert.Equal("a", Ix.IdOf(p.ElementFromPoint(25, 25)));
        Assert.Equal("b", Ix.IdOf(p.ElementFromPoint(5, 35)));
    }

    [Fact]
    public void TextIsLaidOutAtTheZoomedSize()
    {
        InteractivePage p = Open("<div id=a style='display:inline-block;zoom:2;font-size:10px;line-height:1'>abcd</div>");
        Rect r = Box(p, "a");
        // Four glyphs of 0.6 em in a 20 px font, one 20 px line.
        Assert.Equal(48, r.Width, 0.1);
        Assert.Equal(20, r.Height);
    }

    [Fact]
    public void SerializingPagesOfDifferentZoomOnManyThreadsDoesNotCrossTalk()
    {
        // The unscaling of computed values is per thread: two pages read at once each report their own unscaled lengths.
        InteractivePage[] pages = [Open("<div id=a style='zoom:2;width:10px'></div>"), Open("<div id=a style='zoom:4;width:10px'></div>"), Open("<div id=a style='width:10px'></div>")];
        Node[] nodes = [Id(pages[0], "a"), Id(pages[1], "a"), Id(pages[2], "a")];
        _ = Box(pages[0], "a");
        _ = Box(pages[1], "a");
        _ = Box(pages[2], "a");
        int bad = 0;
        Parallel.For(0, 3, k =>
        {
            for (int i = 0; i < 3000; i++)
            {
                if (pages[k].GetResolvedValue(nodes[k], "width") != "10px")
                {
                    Interlocked.Increment(ref bad);
                }
            }
        });
        Assert.Equal(0, bad);
    }
}
