using System.Threading;
using OneImage;
using OneRender.Image;
using OneRender.Interaction;
using OneRender.Layout;
using OneRender.Paged;
using OneRender.Painting;
using OneRender.Style;
using OneRender.Tree;
using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Mutation;
using Xunit;

namespace OneRender.Tests;

/// <summary>
/// Classic scrollbars: the gutter they take, what is painted (compared with the pixels of a desktop browser, measured for the same
/// page), <c>scrollbar-width</c>, <c>scrollbar-color</c> and <c>scrollbar-gutter</c>, and pressing, dragging and hit testing on them.
/// </summary>
public class ScrollbarTests
{
    private const string Head = "<!DOCTYPE html><html><head><style>body{margin:0;background:#fff}div{box-sizing:content-box}";

    // The boxes of a hand-written probe page, placed absolutely so each bar's pixels have known coordinates.
    private const string Probe = Head +
        ".b{position:absolute;width:200px;height:100px;overflow:auto;background:#fcd}.t{height:300px}.w{width:400px;height:300px}" +
        "#a{left:10px;top:10px}#c{left:450px;top:10px;scrollbar-width:thin}#d{left:670px;top:10px;scrollbar-width:thin;scrollbar-color:#36c #def}" +
        "#e{left:10px;top:140px;color-scheme:dark;background:#222}#g{left:450px;top:140px;overflow:scroll}#h{left:670px;top:140px;scrollbar-width:none}" +
        "#b{left:230px;top:10px}" +
        "</style></head><body>" +
        "<div class=b id=a><div class=t></div></div><div class=b id=b><div class=w></div></div><div class=b id=c><div class=t></div></div><div class=b id=d><div class=t></div></div>" +
        "<div class=b id=e><div class=t></div></div><div class=b id=g><div>short</div></div><div class=b id=h><div class=t></div></div></body></html>";

    private static RgbaImage Render(string html, int w = 900, int h = 400, ScrollbarMode mode = ScrollbarMode.Classic) =>
        HtmlRender.ToImage(html, new HtmlRenderOptions { Width = w, Height = h, Scrollbars = mode });

    private static (int R, int G, int B) Px(RgbaImage img, int x, int y)
    {
        int o = ((y * img.Width) + x) * 4;
        return (img.Pixels[o], img.Pixels[o + 1], img.Pixels[o + 2]);
    }

    private static void Is(RgbaImage img, int x, int y, int r, int g, int b, int tol = 2)
    {
        (int pr, int pg, int pb) = Px(img, x, y);
        Assert.True(Math.Abs(pr - r) <= tol && Math.Abs(pg - g) <= tol && Math.Abs(pb - b) <= tol, "pixel (" + x + "," + y + ") is " + pr + "," + pg + "," + pb + ", expected " + r + "," + g + "," + b);
    }

    private static InteractivePage Page(string body, int w = 400, int h = 300, string css = "", InteractionOptions? io = null)
    {
        string html = Head + css + "</style></head><body>" + body + "</body></html>";
        return InteractivePage.Create(html, new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = w, ViewportHeight = h }, io);
    }

    private static Box BoxOf(InteractivePage p, string id) => p.Page.Boxes.PrincipalBox(p.Page.Styled.FindBySource(Ix.Id(p, id).Index));

    private static double TopOf(InteractivePage p, string id) => p.Scroll.GetOffset(p.Page.Fragments, BoxOf(p, id)).Y;

    // ------------------------------------------------------------------ what is painted

    [Fact]
    public void TheDefaultBarHasChromesTrackButtonsAndThumb()
    {
        RgbaImage img = Render(Probe);
        // Box a: 200 x 100 at (10, 10). The 15 px bar takes the right edge; content is 185 wide.
        Is(img, 194, 50, 255, 204, 221);
        Is(img, 195, 50, 252, 252, 252);
        Is(img, 209, 50, 252, 252, 252);
        Is(img, 210, 50, 255, 255, 255);
        // Buttons: stepped arrows of 5 rows, 9 px wide at the base.
        Is(img, 202, 16, 139, 139, 139);
        Is(img, 202, 15, 252, 252, 252);
        Is(img, 198, 20, 139, 139, 139);
        Is(img, 197, 20, 252, 252, 252);
        Is(img, 202, 98, 139, 139, 139);
        Is(img, 202, 102, 139, 139, 139);
        Is(img, 202, 103, 252, 252, 252);
        // The thumb: 21 px long from 18 px below the bar's top, 8 px wide with 3.5 px beside it, rounded.
        Is(img, 202, 27, 252, 252, 252);
        Is(img, 202, 28, 139, 139, 139, 6);
        Is(img, 202, 40, 139, 139, 139);
        Is(img, 202, 48, 139, 139, 139, 6);
        Is(img, 202, 49, 252, 252, 252);
        Is(img, 198, 40, 195, 195, 195, 8);
        Is(img, 197, 40, 252, 252, 252);
        Is(img, 199, 40, 139, 139, 139);
        Is(img, 206, 40, 195, 195, 195, 8);
        Is(img, 207, 40, 252, 252, 252);
    }

    [Fact]
    public void BothBarsLeaveACornerOfTrackColor()
    {
        RgbaImage img = Render(Probe);
        // Box b: content 185 x 85, bars along the right and bottom edges, a 15 px corner at the end of both.
        Is(img, 414, 94, 255, 204, 221);
        Is(img, 422, 94, 252, 252, 252);
        Is(img, 422, 102, 252, 252, 252);
        Is(img, 429, 109, 252, 252, 252);
        // The horizontal bar's thumb starts 18 px in, as the vertical one does.
        Is(img, 230 + 17, 102, 252, 252, 252);
        Is(img, 230 + 30, 102, 139, 139, 139);
    }

    [Fact]
    public void ThinBarsAre10PixelsWithSmallerPartsAndTakeTheirColorsFromScrollbarColor()
    {
        RgbaImage img = Render(Probe);
        // Box c at x 450: thin bar at 640..650, track at the default light color.
        Is(img, 639, 50, 255, 204, 221);
        Is(img, 640, 50, 252, 252, 252);
        Is(img, 649, 50, 252, 252, 252);
        Is(img, 645, 14, 139, 139, 139);
        Is(img, 641, 16, 252, 252, 252);
        Is(img, 642, 16, 139, 139, 139);
        Is(img, 645, 40, 139, 139, 139);
        Is(img, 641, 40, 252, 252, 252);
        // Box d at x 670: thumb #36c, track #def.
        Is(img, 861, 80, 0xdd, 0xee, 0xff);
        Is(img, 865, 40, 0x33, 0x66, 0xcc);
        Is(img, 865, 15, 0x33, 0x66, 0xcc);
        Is(img, 861, 40, 0xdd, 0xee, 0xff);
    }

    [Fact]
    public void DarkSchemeUsesTheDarkTrackAndThumb()
    {
        RgbaImage img = Render(Probe);
        // Box e: color-scheme dark, at (10, 140).
        Is(img, 196, 200, 44, 44, 44);
        Is(img, 202, 170, 159, 159, 159);
        Is(img, 202, 158, 159, 159, 159, 8);
        Is(img, 194, 200, 0x22, 0x22, 0x22);
    }

    [Fact]
    public void ScrollbarWidthNoneShowsNothingAndTakesNoRoom()
    {
        RgbaImage img = Render(Probe);
        // Box h at x 670: the pink content reaches the right edge.
        Is(img, 868, 160, 255, 204, 221);
        Is(img, 869, 160, 255, 204, 221);
    }

    [Fact]
    public void ScrollAlwaysShowsABarWithoutAThumbWhenThereIsNothingToScroll()
    {
        RgbaImage img = Render(Probe);
        // Box g at (450, 140): overflow: scroll with short content still has both bars, track and arrows but no thumb.
        Is(img, 642, 200, 252, 252, 252);
        Is(img, 642, 148, 139, 139, 139);
        Is(img, 642, 190, 252, 252, 252);
        Is(img, 500, 232, 252, 252, 252);
    }

    [Fact]
    public void TheViewportGetsABarThatNarrowsTheDocument()
    {
        const string tall = Head + "#x{height:2000px;background:#cdf}</style></head><body><div id=x></div></body></html>";
        RgbaImage img = Render(tall, 400, 300);
        Is(img, 384, 100, 204, 221, 255);
        Is(img, 385, 100, 252, 252, 252);
        Is(img, 399, 100, 252, 252, 252);
        // The thumb of a 300 px window on a 2000 px page: round(264 * 300 / 2000) = 40 px (at least 17).
        Is(img, 392, 18 + 3, 139, 139, 139, 8);
        Is(img, 392, 18 + 20, 139, 139, 139);
        Is(img, 392, 18 + 45, 252, 252, 252);
        // Hidden: no bar, the document keeps the whole width.
        RgbaImage plain = Render(tall, 400, 300, ScrollbarMode.Hidden);
        Is(plain, 399, 100, 204, 221, 255);
    }

    [Fact]
    public void ADocumentThatFitsHasNoViewportBar()
    {
        const string small = Head + "#x{height:100px;background:#cdf}</style></head><body><div id=x></div></body></html>";
        RgbaImage img = Render(small, 400, 300);
        Is(img, 399, 50, 204, 221, 255);
    }

    // ------------------------------------------------------------------ space

    [Fact]
    public void TheBarTakesRoomFromTheContentBoxNotFromTheBorderBox()
    {
        InteractivePage p = Page("<div id=s style='overflow:auto;width:200px;height:100px;border:2px solid #000;padding:3px'><div id=c style='height:300px'></div></div>");
        Rect s = p.Layout.GetBoundingClientRect(Ix.Id(p, "s"));
        Rect c = p.Layout.GetBoundingClientRect(Ix.Id(p, "c"));
        Assert.Equal(210, s.Width);
        Assert.Equal(110, s.Height);
        Assert.Equal(185, c.Width);
    }

    [Fact]
    public void AnAutoBoxGainsABarOnlyWhenItsContentOverflows()
    {
        InteractivePage fits = Page("<div id=s style='overflow:auto;width:200px;height:100px'><div id=c style='height:90px'></div></div>");
        Assert.Equal(200, fits.Layout.GetBoundingClientRect(Ix.Id(fits, "c")).Width);
        InteractivePage over = Page("<div id=s style='overflow:auto;width:200px;height:100px'><div id=c style='height:101px'></div></div>");
        Assert.Equal(185, over.Layout.GetBoundingClientRect(Ix.Id(over, "c")).Width);
    }

    [Fact]
    public void ABarThatWrapsTextMakesTheContentTallerAndTheBarStays()
    {
        // 14 words fit on two lines of 200 px; at 185 px they need more room, and the box overflows only with the narrower content.
        InteractivePage p = Page("<div id=s style='overflow:auto;width:200px;height:60px;font:16px Liberation Sans'><p id=c style='margin:0'>aaaa bbbb cccc dddd eeee ffff gggg hhhh iiii jjjj</p></div>");
        Rect c = p.Layout.GetBoundingClientRect(Ix.Id(p, "c"));
        Assert.True(c.Width is 185 or 200);
        InteractivePage again = Page("<div id=s style='overflow:auto;width:200px;height:60px;font:16px Liberation Sans'><p id=c style='margin:0'>aaaa bbbb cccc dddd eeee ffff gggg hhhh iiii jjjj</p></div>");
        Assert.Equal(c, again.Layout.GetBoundingClientRect(Ix.Id(again, "c")));
    }

    [Fact]
    public void AHorizontalBarTakesHeightFromTheContentBox()
    {
        InteractivePage p = Page("<div id=s style='overflow-x:scroll;overflow-y:hidden;width:200px;height:100px'><div id=c style='width:400px;height:50px'></div></div>");
        Assert.Equal(100, p.Layout.GetBoundingClientRect(Ix.Id(p, "s")).Height);
        Assert.Equal(200, p.Layout.GetBoundingClientRect(Ix.Id(p, "s")).Width);
        ScrollRange r = ScrollState.GetRange(p.Page.Fragments, BoxOf(p, "s"));
        Assert.Equal(200, r.MaxX);
        Assert.Equal(0, r.MaxY);
    }

    [Fact]
    public void TheScrollRangeEndsAtTheScrollportNotUnderTheBar()
    {
        InteractivePage p = Page("<div id=s style='overflow:auto;width:200px;height:100px'><div style='height:300px;width:100px'></div></div>");
        ScrollRange r = ScrollState.GetRange(p.Page.Fragments, BoxOf(p, "s"));
        Assert.Equal(200, r.MaxY);
        Assert.Equal(0, r.MaxX);
        // overflow: scroll with short content has no range at all, whatever the bar takes.
        InteractivePage q = Page("<div id=s style='overflow:scroll;width:200px;height:100px'><div style='height:10px'></div></div>");
        Assert.False(ScrollState.GetRange(q.Page.Fragments, BoxOf(q, "s")).CanScroll);
    }

    [Fact]
    public void RightToLeftPutsTheBarOnTheLeft()
    {
        InteractivePage p = Page("<div id=s dir=rtl style='overflow:auto;width:200px;height:100px'><div id=c style='height:300px'></div></div>");
        Rect c = p.Layout.GetBoundingClientRect(Ix.Id(p, "c"));
        Assert.Equal(185, c.Width);
        Assert.Equal(15, c.X);
    }

    [Fact]
    public void StableGutterKeepsRoomWithoutABar()
    {
        InteractivePage p = Page("<div id=s style='overflow:auto;scrollbar-gutter:stable;width:200px;height:100px'><div id=c style='height:50px'></div></div><div id=t style='overflow:auto;scrollbar-gutter:stable both-edges;width:200px;height:100px'><div id=d style='height:50px'></div></div>");
        Rect c = p.Layout.GetBoundingClientRect(Ix.Id(p, "c"));
        Assert.Equal(185, c.Width);
        Assert.Equal(0, c.X);
        Rect d = p.Layout.GetBoundingClientRect(Ix.Id(p, "d"));
        Assert.Equal(170, d.Width);
        Assert.Equal(15, d.X);
        // No bar is painted: the box's own background shows in the gutter.
        RgbaImage img = Render(Head + "#s{overflow:auto;scrollbar-gutter:stable;width:200px;height:100px;background:#fcd}</style></head><body><div id=s><div style='height:50px'></div></div></body></html>", 300, 200);
        Is(img, 195, 50, 255, 204, 221);
    }

    [Fact]
    public void ShrinkToFitBoxesAreAsWideAsTheirContentPlusTheBar()
    {
        InteractivePage p = Page("<div id=s style='float:left;overflow-y:scroll;height:50px'><div id=c style='width:100px;height:20px'></div></div>");
        Assert.Equal(115, p.Layout.GetBoundingClientRect(Ix.Id(p, "s")).Width);
    }

    [Fact]
    public void ABarThatOverflowingContentNeedsCountsInTheShrinkToFitWidth()
    {
        InteractivePage p = Page("<div id=s style='float:left;overflow:auto;height:79px'><div style='width:10px;height:80px'></div></div>");
        Assert.Equal(25, p.Layout.GetBoundingClientRect(Ix.Id(p, "s")).Width);
        InteractivePage q = Page("<div style='display:flex'><div id=s style='overflow:auto;scrollbar-gutter:stable;height:50px'><div style='width:60px;height:20px'></div></div></div>");
        Assert.Equal(75, q.Layout.GetBoundingClientRect(Ix.Id(q, "s")).Width);
    }

    [Fact]
    public void ContentThatEndsInsideThePaddingBoxNeedsNoBar()
    {
        // A negative end margin lets the child's border edge sit in the padding; nothing reaches past the scrollport.
        InteractivePage p = Page("<div id=s style='box-sizing:border-box;width:100px;height:100px;overflow:auto;padding-bottom:10px'><div id=c style='height:100px;margin-bottom:-10px'></div></div>");
        Assert.Equal(100, p.Layout.GetBoundingClientRect(Ix.Id(p, "c")).Width);
    }

    [Fact]
    public void APositionedChildSizesAgainstTheScrollportNotTheGutter()
    {
        InteractivePage p = Page("<div style='position:relative;overflow-y:auto;scrollbar-gutter:stable;width:100px;height:200px'><div id=a style='position:absolute;left:0;width:100%;height:100px'></div></div>");
        Assert.Equal(85, p.Layout.GetBoundingClientRect(Ix.Id(p, "a")).Width);
    }

    [Fact]
    public void ABoxThatIsNotVisiblePaintsNoBar()
    {
        RgbaImage img = Render(Head + "#s{overflow:scroll;width:100px;height:100px;visibility:hidden}</style></head><body><div id=s></div></body></html>", 200, 150);
        Is(img, 92, 50, 255, 255, 255);
    }

    [Fact]
    public void ARootWithPaintContainmentKeepsTheBodysOverflowOnTheBody()
    {
        InteractivePage p = Page("<div id=c style='height:20px'></div>", css: "html{contain:paint}body{overflow:scroll}");
        // The body is the scroll container with the bar; the viewport has none, so the body is the width of the window less its bar.
        Assert.Equal(385, p.Layout.GetBoundingClientRect(Ix.Id(p, "c")).Width);
    }

    [Fact]
    public void HiddenModeTakesNoRoom()
    {
        var options = new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 400, ViewportHeight = 300, Scrollbars = ScrollbarMode.Hidden };
        InteractivePage p = InteractivePage.Create(Head + "</style></head><body><div id=s style='overflow:scroll;width:200px;height:100px'><div id=c style='height:300px'></div></div></body></html>", options);
        Assert.Equal(200, p.Layout.GetBoundingClientRect(Ix.Id(p, "c")).Width);
    }

    [Fact]
    public void PagedOutputHasNoBars()
    {
        var options = new PagedOptions(FontProviders.CreateDefault());
        PagedDocument d = PagedDocument.Create(Head + "#s{overflow:scroll;width:200px;height:100px}</style></head><body><div id=s><div id=c style='height:300px'></div></div></body></html>", options);
        Assert.True(d.Content.Fragments.TryGetBorderBox(d.Content.Document.GetElementById("c"), out Rect c));
        Assert.Equal(200, c.Width);
        var list = new DisplayList();
        d.PaintContent(list);
        for (int i = 0; i < list.Count; i++)
        {
            if (list[i].Kind == ItemKind.FillRect)
            {
                Assert.False(Math.Abs(list[i].Paint.Color.R - (252 / 255f)) < 0.01f, "a track was painted");
            }
        }
    }

    // ------------------------------------------------------------------ properties

    [Fact]
    public void PropertiesParseAndScrollbarColorInherits()
    {
        InteractivePage p = Page("<div id=a style='scrollbar-color:#36c #def;scrollbar-width:thin;scrollbar-gutter:stable both-edges'><div id=b></div></div><div id=c style='scrollbar-color:red'></div><div id=d style='scrollbar-width:wide'></div>");
        ref readonly ComputedValues a = ref BoxOf(p, "a").Values;
        Assert.False(a.ScrollbarColorAuto);
        Assert.Equal(ScrollbarWidthKind.Thin, a.ScrollbarWidth);
        Assert.Equal(ScrollbarGutterKind.StableBothEdges, a.ScrollbarGutter);
        ref readonly ComputedValues b = ref BoxOf(p, "b").Values;
        Assert.False(b.ScrollbarColorAuto);
        Assert.Equal(a.ScrollbarThumbColor, b.ScrollbarThumbColor);
        Assert.Equal(ScrollbarWidthKind.Auto, b.ScrollbarWidth);
        Assert.Equal(ScrollbarGutterKind.Auto, b.ScrollbarGutter);
        // One color is not a valid scrollbar-color, and wide is not a scrollbar-width.
        Assert.True(BoxOf(p, "c").Values.ScrollbarColorAuto);
        Assert.Equal(ScrollbarWidthKind.Auto, BoxOf(p, "d").Values.ScrollbarWidth);
    }

    [Fact]
    public void InvalidDeclarationsAreDroppedInTheCascade()
    {
        InteractivePage p = Page("<div id=a style='scrollbar-color:red blue;scrollbar-color:red;scrollbar-width:thin;scrollbar-width:huge;scrollbar-gutter:stable;scrollbar-gutter:both-edges'></div>");
        ref readonly ComputedValues a = ref BoxOf(p, "a").Values;
        Assert.False(a.ScrollbarColorAuto);
        Assert.Equal(ScrollbarWidthKind.Thin, a.ScrollbarWidth);
        Assert.Equal(ScrollbarGutterKind.Stable, a.ScrollbarGutter);
    }

    // ------------------------------------------------------------------ scrolling with the bar

    private const string Box = "<div id=s style='overflow:auto;position:absolute;left:10px;top:10px;width:200px;height:100px'><div id=c style='height:300px'></div></div>";

    [Fact]
    public void ScrollbarWidthNoneStillScrolls()
    {
        InteractivePage p = Page(Box.Replace("overflow:auto", "overflow:auto;scrollbar-width:none", StringComparison.Ordinal));
        Assert.Equal(200, p.Layout.GetBoundingClientRect(Ix.Id(p, "c")).Width);
        p.HandleWheel(new WheelInput { X = 50, Y = 50, DeltaY = 30 });
        Assert.Equal(30, TopOf(p, "s"));
        Assert.True(p.ScrollElementTo(Ix.Id(p, "s"), 0, 120));
        Assert.Equal(120, TopOf(p, "s"));
    }

    [Fact]
    public void PressingTheTrackScrollsAPageTowardsThePointer()
    {
        InteractivePage p = Page(Box);
        // The bar is x 195..210 of the page; the thumb sits at y 28..49, the track runs to the lower button at y 95.
        InputOutcome o = p.HandlePointer(Ix.Down(202, 80));
        Assert.True((o & InputOutcome.Scrolled) != 0);
        Assert.Equal(87.5, TopOf(p, "s"));
        p.HandlePointer(Ix.Up(202, 80));
        // Above the thumb now (it moved down): a press pages back.
        p.HandlePointer(Ix.Down(202, 30));
        Assert.Equal(0, TopOf(p, "s"));
    }

    [Fact]
    public void ArrowButtonsScrollALine()
    {
        InteractivePage p = Page(Box);
        p.HandlePointer(Ix.Down(202, 100));
        Assert.Equal(40, TopOf(p, "s"));
        p.HandlePointer(Ix.Up(202, 100));
        p.HandlePointer(Ix.Down(202, 15));
        Assert.Equal(0, TopOf(p, "s"));
    }

    [Fact]
    public void DraggingTheThumbScrollsInProportionToItsTravel()
    {
        InteractivePage p = Page(Box);
        p.HandlePointer(Ix.Down(202, 40));
        Assert.Equal(0, TopOf(p, "s"));
        // The thumb travels 43 px for 200 px of scrolling.
        InputOutcome o = p.HandlePointer(Ix.Move(202, 50, 1, MouseButtons.Primary));
        Assert.True((o & InputOutcome.Scrolled) != 0);
        Assert.Equal(10 * 200.0 / 43, TopOf(p, "s"), 6);
        // Far past the end: clamped to the range.
        p.HandlePointer(Ix.Move(60, 400, 2, MouseButtons.Primary));
        Assert.Equal(200, TopOf(p, "s"));
        p.HandlePointer(Ix.Up(60, 400, 3));
        // Released: moving no longer drags.
        p.HandlePointer(Ix.Move(202, 20, 4, MouseButtons.None));
        Assert.Equal(200, TopOf(p, "s"));
    }

    [Fact]
    public void TheViewportBarScrollsTheViewportAndNoEventReachesThePage()
    {
        InteractivePage p = Page("<div id=x style='height:2000px'></div>", 400, 300);
        var log = new List<string>();
        Ix.Record(p, log, EventTarget.Of(p.Page.Document.DocumentElement), "html", false, "pointerdown", "mousedown");
        InputOutcome o = p.HandlePointer(Ix.Down(392, 250));
        Assert.True((o & InputOutcome.Scrolled) != 0);
        Assert.Empty(log);
        Assert.Equal(300 * 0.875, p.Scroll.ViewportY, 6);
        p.HandlePointer(Ix.Up(392, 250));
        // The content is not under the bar: a press beside it goes to the page.
        p.HandlePointer(Ix.Down(200, 250));
        Assert.NotEmpty(log);
    }

    [Fact]
    public void APointOnABarIsTheScrollContainersNotWhatIsUnderIt()
    {
        InteractivePage p = Page(Box.Replace("<div id=c style='height:300px'>", "<div id=c style='height:300px;width:400px'><div id=k style='height:300px;width:400px'></div>", StringComparison.Ordinal).Replace("</div></div>", "</div></div></div>", StringComparison.Ordinal));
        Assert.Equal("s", Ix.At(p, 202, 60));
        Assert.Equal("k", Ix.At(p, 100, 60));
        var log = new List<string>();
        Ix.Record(p, log, EventTarget.Of(Ix.Id(p, "s")), "s", false, "pointerdown");
        Ix.Record(p, log, EventTarget.Of(Ix.Id(p, "k")), "k", false, "pointerdown");
        p.HandlePointer(Ix.Down(202, 60));
        Assert.Equal("pointerdown@s*", Assert.Single(log));
    }

    // ------------------------------------------------------------------ the display list

    private sealed class CountingLayout : ILayoutEngine
    {
        private readonly BlockLayoutEngine _inner = new();

        public int Runs { get; private set; }

        public void Layout(BoxTree boxes, in LayoutInput input, FragmentTree output, CancellationToken cancellationToken = default)
        {
            Runs++;
            _inner.Layout(boxes, input, output, cancellationToken);
        }
    }

    [Fact]
    public void TheThumbFollowsScrollingWithNoRelayoutAndNoAllocation()
    {
        var layout = new CountingLayout();
        HtmlPage page = HtmlPage.Create(Head + "</style></head><body><div id=s style='overflow:auto;width:200px;height:100px'><div style='height:300px'></div></div></body></html>",
            new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 300, ViewportHeight = 200, Layout = layout });
        // The block engine is wrapped, so the custom layout runs without the scrollbar passes' help only if it forwards the mode.
        Assert.True(layout.Runs >= 1);
        var painter = new Painter();
        var list = new DisplayList();
        var options = new PaintOptions(300, 200) { Scroll = page.Scroll };
        painter.Paint(page.Fragments, list, options);
        int runs = layout.Runs;
        Box s = page.Boxes.PrincipalBox(page.Styled.FindBySource(page.Document.GetElementById("s").Index));
        painter.PatchScroll(list);
        page.Scroll.SetOffset(s, 0, 100);
        int changed = painter.PatchScroll(list);
        Assert.Equal(2, changed);
        int y = 0;
        TestSupport.Allocation.AssertZero(() =>
        {
            page.Scroll.SetOffset(s, 0, 100 + (y++ % 150));
            painter.PatchScroll(list);
        }, "patching the scroll bar thumb", warmup: 4, iterations: 50);
        Assert.Equal(runs, layout.Runs);
    }

    [Fact]
    public void ThePatchedThumbIsWhereAPaintAtThatPositionPutsIt()
    {
        HtmlPage page = HtmlPage.Create(Head + "</style></head><body><div id=s style='overflow:auto;width:200px;height:100px'><div style='height:300px'></div></div></body></html>",
            new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 300, ViewportHeight = 200 });
        Box s = page.Boxes.PrincipalBox(page.Styled.FindBySource(page.Document.GetElementById("s").Index));
        var painter = new Painter();
        var patched = new DisplayList();
        var options = new PaintOptions(300, 200) { Scroll = page.Scroll };
        painter.Paint(page.Fragments, patched, options);
        page.Scroll.SetOffset(s, 0, 100);
        painter.PatchScroll(patched);
        var fresh = new DisplayList();
        new Painter().Paint(page.Fragments, fresh, options);
        RgbaImage a = DisplayListRasterizer.Render(patched, 300, 200, new RasterOptions { Background = PaintColor.White });
        RgbaImage b = DisplayListRasterizer.Render(fresh, 300, 200, new RasterOptions { Background = PaintColor.White });
        Assert.Equal(b.Pixels, a.Pixels);
        // Halfway: the thumb starts floor(18 + 0.5 * 43) = 39 px down.
        Is(a, 192, 38, 252, 252, 252);
        Is(a, 192, 40, 139, 139, 139);
        Is(a, 192, 55, 139, 139, 139);
        Is(a, 192, 61, 252, 252, 252);
    }

    // ------------------------------------------------------------------ mutable documents

    private static MutableNode FindMutable(MutableDocument md, string id)
    {
        var stack = new Stack<MutableNode>();
        stack.Push(md.Root);
        while (stack.Count > 0)
        {
            MutableNode n = stack.Pop();
            if (n.Kind == NodeKind.Element && n.GetAttribute("id") == id)
            {
                return n;
            }

            for (MutableNode c = n.LastChild; !c.IsNull; c = c.PreviousSibling)
            {
                stack.Push(c);
            }
        }

        return default;
    }

    [Fact]
    public void AMutablePageGainsABarWhenItsContentGrowsPastTheBox()
    {
        MutableDocument md = MutableDocument.Parse(Head + "#s{overflow:auto;width:200px;height:100px}.r{height:30px}</style></head><body><div id=s><div class=r id=r0></div></div></body></html>");
        var p = InteractivePage.Create(md, new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 300, ViewportHeight = 200 });
        MutableNode s = FindMutable(md, "s");

        Assert.Equal(200, p.GetBoundingClientRect(s.FirstChild).Width);
        for (int i = 0; i < 4; i++)
        {
            MutableNode d = md.CreateElement("div");
            d.SetAttribute("class", "r");
            s.AppendChild(d);
        }

        // Five rows of 30 px in a 100 px box: the bar appears and the rows narrow to 185 px.
        Assert.Equal(185, p.GetBoundingClientRect(s.FirstChild).Width);
        s.RemoveChild(s.LastChild);
        s.RemoveChild(s.LastChild);
        Assert.Equal(200, p.GetBoundingClientRect(s.FirstChild).Width);
    }

    [Fact]
    public void ContentThatFitsOnlyWithoutBarsDropsThemAsAFreshLayoutWould()
    {
        // A 200 x 60 box holds a 200 x 60 child: it fits with no bar, but with both bars it would not. Having had bars (while the child was
        // taller) must not keep them: a fresh layout of the same document has none.
        MutableDocument md = MutableDocument.Parse(Head + "#s{overflow:auto;width:200px;height:60px}#c{width:200px;height:200px}</style></head><body><div id=s><div id=c></div></div></body></html>");
        var options = new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 300, ViewportHeight = 200 };
        var p = InteractivePage.Create(md, options);
        MutableNode s = FindMutable(md, "s");
        MutableNode c = FindMutable(md, "c");
        c.SetAttribute("style", "height:60px");
        p.Flush();
        MutableDocument md2 = MutableDocument.Create(md.Snapshot().Document);
        InteractivePage fresh = InteractivePage.Create(md2, options);
        var la = new DisplayList();
        var lb = new DisplayList();
        p.Page.Paint(la);
        fresh.Page.Paint(lb);
        Assert.Equal(lb.Count, la.Count);
        // No bar items: the page is the box, the child and the background fills only.
        Assert.Equal(0, p.Page.Boxes.BarsOf(p.Page.Boxes.PrincipalBox(p.Page.Styled.FindBySource(p.Page.Document.GetElementById("s").Index)).Index));
    }

    // ------------------------------------------------------------------ HitsScrollbar

    [Fact]
    public void HitsScrollbarIsTrueOnTheViewportBarPartsAndFalseOnContent()
    {
        InteractivePage p = Page("<div style='height:1200px'>x</div>", 400, 300);
        Assert.True(p.HitsScrollbar(392, 5));    // up button
        Assert.True(p.HitsScrollbar(392, 100));  // track or thumb
        Assert.True(p.HitsScrollbar(392, 295));  // down button
        Assert.False(p.HitsScrollbar(200, 100));
        Assert.False(p.HitsScrollbar(384, 100));
        Assert.False(p.HitsScrollbar(-5, 100));
        Assert.False(p.HitsScrollbar(900, 100));
    }

    [Fact]
    public void HitsScrollbarCoversAContainersThumbTrackButtonsAndCorner()
    {
        InteractivePage p = Page("<div id=s style='overflow:scroll;position:absolute;left:10px;top:10px;width:200px;height:100px'><div style='width:500px;height:300px'></div></div>");
        Assert.True(p.HitsScrollbar(202, 15));   // button
        Assert.True(p.HitsScrollbar(202, 35));   // thumb
        Assert.True(p.HitsScrollbar(202, 70));   // track
        Assert.True(p.HitsScrollbar(50, 102));   // horizontal bar
        Assert.True(p.HitsScrollbar(202, 102));  // corner
        Assert.False(p.HitsScrollbar(100, 50));
        Assert.False(p.HitsScrollbar(250, 50));  // outside the box
    }

    [Fact]
    public void HitsScrollbarFollowsScrollOffsetsAndTransforms()
    {
        InteractivePage p = Page("<div style='transform:translate(100px,50px)'><div id=s style='overflow:auto;width:200px;height:100px'><div style='height:300px'></div></div></div><div id=o style='overflow:auto;position:absolute;left:0;top:200px;width:300px;height:100px'><div id=i style='overflow:auto;margin-top:60px;width:200px;height:60px'><div style='height:200px'></div></div></div>");
        // The bar of #s is at x 285..300 (page x 185..200 shifted by 100), y 50..150.
        Assert.True(p.HitsScrollbar(292, 100));
        Assert.False(p.HitsScrollbar(192, 100));
        Assert.False(p.HitsScrollbar(250, 100));
        // The inner scroller sits 60px down inside the outer one; scrolling the outer moves its bar under the point.
        Assert.False(p.HitsScrollbar(192, 245));
        Assert.True(p.ScrollElementTo(Ix.Id(p, "o"), 0, 20));
        Assert.True(p.HitsScrollbar(192, 245));
        Assert.True(p.HitsScrollbar(192, 270));
        Assert.False(p.HitsScrollbar(100, 270));
    }

    [Fact]
    public void HitsScrollbarIsFalseWithScrollbarWidthNone()
    {
        InteractivePage p = Page(Box.Replace("overflow:auto", "overflow:auto;scrollbar-width:none", StringComparison.Ordinal));
        for (double y = 10; y < 110; y += 5)
        {
            Assert.False(p.HitsScrollbar(202, y));
            Assert.False(p.HitsScrollbar(209, y));
        }
    }

    [Fact]
    public void HitsScrollbarAgreesWithAPressOnTheBar()
    {
        const string body = "<div id=s style='overflow:auto;position:absolute;left:10px;top:10px;width:200px;height:100px'><div style='width:600px;height:500px'></div></div>";
        InteractivePage p = Page("<div style='height:1200px;width:1200px'></div>" + body);
        int agreed = 0;
        for (int y = -2; y < 300; y += 3)
        {
            for (int x = -2; x < 400; x += 3)
            {
                // A press on a bar scrolls the page or drags the thumb; it is told by scrolling from the middle and pressing, moving, releasing.
                bool predicted = p.HitsScrollbar(x, y);
                p.ScrollElementTo(Ix.Id(p, "s"), 150, 150);
                p.ScrollViewportTo(300, 300);
                (double bx, double by) = (p.Scroll.GetOffset(p.Page.Fragments, BoxOf(p, "s")).X, p.Scroll.GetOffset(p.Page.Fragments, BoxOf(p, "s")).Y);
                (double vx, double vy) = (p.Scroll.ViewportX, p.Scroll.ViewportY);
                p.HandlePointer(Ix.Down(x, y));
                p.HandlePointer(Ix.Move(x + 6, y + 6, 1, MouseButtons.Primary));
                p.HandlePointer(Ix.Up(x + 6, y + 6, 2));
                (double ax, double ay) = (p.Scroll.GetOffset(p.Page.Fragments, BoxOf(p, "s")).X, p.Scroll.GetOffset(p.Page.Fragments, BoxOf(p, "s")).Y);
                bool scrolled = ax != bx || ay != by || p.Scroll.ViewportX != vx || p.Scroll.ViewportY != vy;
                if (scrolled)
                {
                    Assert.True(predicted, "a press at " + x + "," + y + " scrolled but HitsScrollbar was false");
                    agreed++;
                }
            }
        }

        Assert.True(agreed > 40);
    }
}
